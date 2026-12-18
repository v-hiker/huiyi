using System.Globalization;
using System.Text;
using System.Text.Json;

namespace HuiYi.Sync;

/// Coordinates bidirectional incremental cloud sync for completed sessions, organization, glossary, and templates.
/// UI-free and thread-safe; raises <see cref="Changed"/> on worker threads so AppModel can hop to the UI thread.
public sealed class SyncEngine : IDisposable
{
    private const string ManifestPath = "manifest.dat";
    private const string E2eeHeaderPath = "meta/e2ee.json";
    private const string GlossaryPath = "meta/glossary.dat";
    private const string TemplatesPath = "meta/templates.dat";
    private const string OrgPath = "meta/organization.dat";
    private const string VoicesPath = "meta/voices.dat";
    private const int MaxConflictRetries = 3;
    private static readonly TimeSpan TombstoneRetention = TimeSpan.FromDays(90);

    private readonly Func<SyncSettings> getSettings;
    private readonly SessionStore store;
    private readonly Glossary glossary;
    private readonly Func<List<NoteTemplate>> getTemplates;
    private readonly Action<List<NoteTemplate>> applyTemplates;
    private readonly VoiceLibrary? voices;
    private readonly Func<SyncSettings, ISyncTransport> transportFactory;
    private readonly Func<string?> readPassword;
    private readonly Func<string?> readPassphrase;
    private readonly string statePath;

    private readonly SemaphoreSlim syncGate = new(1, 1);
    private readonly object statusGate = new();
    private SyncStatus status = new(SyncState.Idle);
    private Timer? debounceTimer;
    private bool disposed;

    public event Action? Changed;

    public SyncStatus Status
    {
        get { lock (statusGate) return status; }
    }

    public SyncEngine(
        Func<SyncSettings> getSettings,
        SessionStore store,
        Glossary glossary,
        Func<List<NoteTemplate>> getTemplates,
        Action<List<NoteTemplate>> applyTemplates,
        Func<SyncSettings, ISyncTransport>? transportFactory = null,
        Func<string?>? readPassword = null,
        Func<string?>? readPassphrase = null,
        string? stateFilePath = null,
        VoiceLibrary? voices = null)
    {
        this.getSettings = getSettings;
        this.store = store;
        this.glossary = glossary;
        this.getTemplates = getTemplates;
        this.applyTemplates = applyTemplates;
        this.voices = voices;
        this.readPassword = readPassword ?? SyncSecrets.ReadPassword;
        this.readPassphrase = readPassphrase ?? SyncSecrets.ReadPassphrase;
        this.transportFactory = transportFactory ?? CreateWebDavTransport;
        statePath = stateFilePath ?? Path.Combine(Paths.Roaming, "sync-state.json");

        var initial = LoadState();
        if (initial.LastSyncAt is { } last)
            status = new(SyncState.Idle, LastSyncAt: last);
    }

    private ISyncTransport CreateDefaultTransport(SyncSettings cfg, string secret) =>
        cfg.BackendKind == SyncBackendKind.S3
            ? new S3Transport(
                cfg.NormalizedServerUrl(),
                cfg.Bucket.Trim(),
                cfg.EffectiveRegion(),
                cfg.NormalizedFolder(),
                cfg.Username.Trim(),
                secret,
                cfg.PathStyle)
            : new WebDavTransport(
                cfg.NormalizedServerUrl(),
                cfg.NormalizedFolder(),
                cfg.Username.Trim(),
                secret);

    private ISyncTransport CreateWebDavTransport(SyncSettings cfg) =>
        CreateDefaultTransport(cfg, readPassword() ?? "");

    /// Schedules a debounced background sync if cloud sync and auto-sync are enabled.
    public void RequestAutoSync(int delayMs = 3000)
    {
        if (disposed || Status.State == SyncState.Syncing) return;
        var cfg = getSettings();
        if (!cfg.Enabled || !cfg.AutoSync) return;
        if (!cfg.Validate(readPassword(), readPassphrase()).Ok) return;

        lock (statusGate)
        {
            if (disposed) return;
            debounceTimer ??= new Timer(_ => _ = SyncNowAsync(), null, Timeout.Infinite, Timeout.Infinite);
            debounceTimer.Change(Math.Max(200, delayMs), Timeout.Infinite);
        }
    }

    public async Task<SyncTestResult> TestConnectionAsync(SyncSettings cfg, string? password, string? passphrase, CancellationToken ct = default)
    {
        var validation = cfg.Validate(password, passphrase);
        if (!validation.Ok)
            return new(false, SyncFailure.NotConfigured, validation.Error.ToString());

        using var transport = transportFactory == CreateWebDavTransport
            ? CreateDefaultTransport(cfg, password!)
            : transportFactory(cfg);

        var conn = await transport.TestConnectionAsync(ct).ConfigureAwait(false);
        if (!conn.Ok) return conn;

        // Also validate E2EE compatibility against any existing remote header.
        try
        {
            var e2eeBlob = await transport.GetAsync(E2eeHeaderPath, null, ct).ConfigureAwait(false);
            if (e2eeBlob.Status == SyncBlobStatus.Ok && e2eeBlob.Data is { Length: > 0 })
            {
                var header = JsonSerializer.Deserialize<SyncE2eeHeader>(e2eeBlob.Data, Json.Options);
                if (header != null && !string.IsNullOrEmpty(header.Salt) && !string.IsNullOrEmpty(header.Check))
                {
                    if (!cfg.EncryptEnabled || string.IsNullOrWhiteSpace(passphrase))
                        return new(false, SyncFailure.PassphraseRequired);
                    var key = SyncCodec.DeriveKey(passphrase, Convert.FromBase64String(header.Salt));
                    if (!SyncCodec.VerifyKeyCheck(header.Check, key))
                        return new(false, SyncFailure.WrongPassphrase);
                }
            }
        }
        catch (SyncTransportException ex)
        {
            return new(false, ex.Failure, ex.Message);
        }
        catch (Exception ex) when (ex is JsonException or FormatException)
        {
            return new(false, SyncFailure.CorruptData, ex.GetType().Name);
        }

        return new(true);
    }

    public async Task<SyncResult> SyncNowAsync(CancellationToken ct = default)
    {
        var cfg = getSettings();
        if (!cfg.Enabled)
            return new(false, SyncFailure.NotConfigured);

        var password = readPassword();
        var passphrase = readPassphrase();
        var validation = cfg.Validate(password, passphrase);
        if (!validation.Ok)
        {
            var fail = new SyncResult(false, SyncFailure.NotConfigured, validation.Error.ToString());
            SetStatus(new(SyncState.Failed, Status.LastSyncAt, Status.LastSummary, fail.Failure, fail.Detail));
            return fail;
        }

        if (!await syncGate.WaitAsync(0, ct).ConfigureAwait(false))
        {
            // Another sync is already running; wait for it to finish and return its status.
            await syncGate.WaitAsync(ct).ConfigureAwait(false);
            syncGate.Release();
            var cur = Status;
            return new(cur.State == SyncState.Succeeded, cur.LastFailure, cur.LastDetail, cur.LastSummary);
        }

        try
        {
            SetStatus(new(SyncState.Syncing, Status.LastSyncAt, Status.LastSummary));
            store.Flush();

            using var transport = transportFactory(cfg);
            var result = await RunSyncCoreAsync(cfg, passphrase, transport, ct).ConfigureAwait(false);
            if (result.Ok)
            {
                SetStatus(new(SyncState.Succeeded, DateTime.UtcNow, result.Summary, SyncFailure.None, null));
                Log.Debug($"sync: ok (up={result.Summary?.UploadedSessions}, down={result.Summary?.DownloadedSessions}, del={result.Summary?.DeletedSessions}, meta={result.Summary?.UpdatedMetadata}, 304={result.Summary?.SkippedNotModified})");
            }
            else
            {
                SetStatus(new(SyncState.Failed, Status.LastSyncAt, Status.LastSummary, result.Failure, result.Detail));
                Log.Debug($"sync: failed ({result.Failure})");
            }
            return result;
        }
        catch (SyncTransportException ex)
        {
            SetStatus(new(SyncState.Failed, Status.LastSyncAt, Status.LastSummary, ex.Failure, ex.Message));
            Log.Debug($"sync: transport error ({ex.Failure})");
            return new(false, ex.Failure, ex.Message);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            SetStatus(new(SyncState.Idle, Status.LastSyncAt, Status.LastSummary));
            throw;
        }
        catch (Exception ex)
        {
            SetStatus(new(SyncState.Failed, Status.LastSyncAt, Status.LastSummary, SyncFailure.ServerError, ex.GetType().Name));
            Log.Debug($"sync: unexpected error ({ex.GetType().Name})");
            return new(false, SyncFailure.ServerError, ex.GetType().Name);
        }
        finally
        {
            syncGate.Release();
        }
    }

    private async Task<SyncResult> RunSyncCoreAsync(SyncSettings cfg, string? passphrase, ISyncTransport transport, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var state = LoadState();
        var fingerprint = $"{cfg.Preset}|{cfg.NormalizedServerUrl()}|{cfg.Bucket.Trim()}|{cfg.EffectiveRegion()}|{cfg.NormalizedFolder()}|{cfg.Username.Trim()}|{cfg.EncryptEnabled}";
        if (!string.Equals(state.RemoteFingerprint, fingerprint, StringComparison.Ordinal))
        {
            // Switched remote target or encryption mode: reset ETag/known tracking without deleting any local data.
            state = new LocalSyncState { RemoteFingerprint = fingerprint };
        }

        // 1. Resolve optional E2EE key and check remote encryption header.
        var key = await ResolveEncryptionKeyAsync(cfg, passphrase, transport, ct).ConfigureAwait(false);

        var observedGlossaryIds = new HashSet<string>(StringComparer.Ordinal);
        for (var attempt = 0; attempt < MaxConflictRetries; attempt++)
        {
            var local = CaptureLocalSnapshot(state, now, observedGlossaryIds);
            observedGlossaryIds.UnionWith(local.GlossaryIds);
            var hasLocalDiff = HasLocalChanges(local, state);

            // 2. Fetch remote manifest with conditional If-None-Match on first attempt.
            var etagToCheck = attempt == 0 ? state.LastManifestETag : null;
            var manifestBlob = await transport.GetAsync(ManifestPath, etagToCheck, ct).ConfigureAwait(false);

            if (manifestBlob.Status == SyncBlobStatus.NotModified && !hasLocalDiff && glossary.TryApplySynced(local.GlossaryRevision, null))
            {
                state.LastSyncAt = now;
                SaveState(state);
                return new(true, Summary: new(0, 0, 0, false, true));
            }

            SyncManifest remoteManifest;
            string? remoteManifestETag = null;
            bool forceReencrypt = false;

            if (manifestBlob.Status == SyncBlobStatus.NotModified)
            {
                // Local has edits while remote is unchanged; pull full manifest so we can merge cleanly.
                manifestBlob = await transport.GetAsync(ManifestPath, null, ct).ConfigureAwait(false);
            }

            if (manifestBlob.Status == SyncBlobStatus.NotFound)
            {
                remoteManifest = new SyncManifest { Encrypted = key != null, UpdatedAt = now };
            }
            else if (manifestBlob.Status == SyncBlobStatus.Ok && manifestBlob.Data is { Length: > 0 })
            {
                var plainManifest = SyncCodec.Decode(manifestBlob.Data, key);
                remoteManifest = Deserialize<SyncManifest>(plainManifest);
                remoteManifestETag = manifestBlob.ETag;
                if (key != null && !remoteManifest.Encrypted)
                    forceReencrypt = true;
            }
            else
            {
                remoteManifest = new SyncManifest { Encrypted = key != null, UpdatedAt = now };
            }

            var nextManifest = new SyncManifest
            {
                Version = 1,
                UpdatedAt = now,
                Encrypted = key != null,
                Sessions = new(remoteManifest.Sessions, StringComparer.Ordinal),
                Glossary = remoteManifest.Glossary,
                Templates = remoteManifest.Templates,
                Organization = remoteManifest.Organization,
                Voices = remoteManifest.Voices,
            };

            var uploadedSessions = 0;
            var downloadedSessions = 0;
            var deletedSessions = 0;
            var manifestChanged = forceReencrypt || manifestBlob.Status == SyncBlobStatus.NotFound;
            var stagedUploads = new List<string>();
            var supersededPaths = new List<string>();

            // 3. Reconcile completed sessions.
            var allSessionIds = local.Sessions.Keys
                .Concat(local.DeletedSessions.Keys)
                .Concat(remoteManifest.Sessions.Keys)
                .Distinct(StringComparer.Ordinal)
                .ToList();

            foreach (var id in allSessionIds)
            {
                if (id == store.LiveId) continue;

                local.Sessions.TryGetValue(id, out var locItem);
                local.DeletedSessions.TryGetValue(id, out var locDeletedAt);
                var isLocallyDeleted = local.DeletedSessions.ContainsKey(id) && locItem == null;
                remoteManifest.Sessions.TryGetValue(id, out var remEntry);
                state.KnownSessions.TryGetValue(id, out var known);

                var localModified = locItem != null && (known == null || !string.Equals(locItem.Sha256, known.Sha256, StringComparison.Ordinal));
                var remoteExists = remEntry != null && !remEntry.Deleted;
                var remoteDeleted = remEntry != null && remEntry.Deleted;
                var remoteModified = remoteExists && (known == null || !string.Equals(remEntry!.Sha256, known.Sha256, StringComparison.Ordinal));

                if (isLocallyDeleted)
                {
                    if (remoteExists && remEntry!.UpdatedAt <= locDeletedAt.AddSeconds(2))
                    {
                        if (!string.IsNullOrEmpty(remEntry.Path)) supersededPaths.Add(remEntry.Path);
                        nextManifest.Sessions[id] = new SyncSessionEntry
                        {
                            Id = id,
                            Path = remEntry.Path,
                            UpdatedAt = locDeletedAt,
                            Sha256 = "",
                            Deleted = true,
                        };
                        manifestChanged = true;
                        deletedSessions++;
                    }
                    else if (remoteExists && remEntry!.UpdatedAt > locDeletedAt.AddSeconds(2))
                    {
                        // Remote was modified more recently than local delete: restore remote version.
                        var pulled = await DownloadSessionAsync(transport, remEntry.Path, key, remEntry.Sha256, ct).ConfigureAwait(false);
                        if (pulled != null && store.UpsertSynced(pulled))
                        {
                            local.DeletedSessions.Remove(id);
                            local.Sessions[id] = SerializeSession(pulled, remEntry.UpdatedAt);
                            downloadedSessions++;
                        }
                    }
                    else if (remEntry == null)
                    {
                        nextManifest.Sessions[id] = new SyncSessionEntry
                        {
                            Id = id,
                            Path = "",
                            UpdatedAt = locDeletedAt,
                            Sha256 = "",
                            Deleted = true,
                        };
                        manifestChanged = true;
                    }
                    continue;
                }

                if (remoteDeleted)
                {
                    if (locItem != null)
                    {
                        if (localModified && locItem.UpdatedAt > remEntry!.UpdatedAt.AddSeconds(2))
                        {
                            // Local was edited after remote delete: re-upload.
                            var path = SessionRemotePath(locItem.Session, locItem.Sha256);
                            await UploadBytesAsync(transport, path, locItem.Bytes, key, ct).ConfigureAwait(false);
                            stagedUploads.Add(path);
                            nextManifest.Sessions[id] = new SyncSessionEntry
                            {
                                Id = id,
                                Path = path,
                                UpdatedAt = locItem.UpdatedAt,
                                Sha256 = locItem.Sha256,
                                Deleted = false,
                            };
                            manifestChanged = true;
                            uploadedSessions++;
                        }
                        else
                        {
                            if (store.DeleteSynced(id))
                            {
                                local.Sessions.Remove(id);
                                local.DeletedSessions[id] = remEntry!.UpdatedAt;
                                deletedSessions++;
                            }
                        }
                    }
                    continue;
                }

                if (locItem != null && !remoteExists)
                {
                    // New local session -> upload.
                    var path = SessionRemotePath(locItem.Session, locItem.Sha256);
                    await UploadBytesAsync(transport, path, locItem.Bytes, key, ct).ConfigureAwait(false);
                    stagedUploads.Add(path);
                    nextManifest.Sessions[id] = new SyncSessionEntry
                    {
                        Id = id,
                        Path = path,
                        UpdatedAt = locItem.UpdatedAt,
                        Sha256 = locItem.Sha256,
                        Deleted = false,
                    };
                    manifestChanged = true;
                    uploadedSessions++;
                }
                else if (locItem == null && remoteExists)
                {
                    // New remote session -> download.
                    var pulled = await DownloadSessionAsync(transport, remEntry!.Path, key, remEntry.Sha256, ct).ConfigureAwait(false);
                    if (pulled != null && store.UpsertSynced(pulled))
                    {
                        local.Sessions[id] = SerializeSession(pulled, remEntry.UpdatedAt);
                        downloadedSessions++;
                    }
                }
                else if (locItem != null && remoteExists)
                {
                    if (string.Equals(locItem.Sha256, remEntry!.Sha256, StringComparison.Ordinal))
                    {
                        if (forceReencrypt)
                        {
                            var path = SessionRemotePath(locItem.Session, locItem.Sha256);
                            await UploadBytesAsync(transport, path, locItem.Bytes, key, ct).ConfigureAwait(false);
                            if (!string.Equals(path, remEntry.Path, StringComparison.Ordinal))
                            {
                                stagedUploads.Add(path);
                                if (!string.IsNullOrEmpty(remEntry.Path)) supersededPaths.Add(remEntry.Path);
                            }
                            nextManifest.Sessions[id] = new SyncSessionEntry
                            {
                                Id = id,
                                Path = path,
                                UpdatedAt = now,
                                Sha256 = locItem.Sha256,
                                Deleted = false,
                            };
                            manifestChanged = true;
                        }
                        continue;
                    }

                    if (localModified && !remoteModified)
                    {
                        // Upload to a new content-addressed path so concurrent syncs never overwrite another device's blob before manifest commit.
                        var path = SessionRemotePath(locItem.Session, locItem.Sha256);
                        await UploadBytesAsync(transport, path, locItem.Bytes, key, ct).ConfigureAwait(false);
                        if (!string.Equals(path, remEntry.Path, StringComparison.Ordinal))
                        {
                            stagedUploads.Add(path);
                            if (!string.IsNullOrEmpty(remEntry.Path)) supersededPaths.Add(remEntry.Path);
                        }
                        nextManifest.Sessions[id] = new SyncSessionEntry
                        {
                            Id = id,
                            Path = path,
                            UpdatedAt = now,
                            Sha256 = locItem.Sha256,
                            Deleted = false,
                        };
                        manifestChanged = true;
                        uploadedSessions++;
                    }
                    else if (!localModified && remoteModified)
                    {
                        var pulled = await DownloadSessionAsync(transport, remEntry.Path, key, remEntry.Sha256, ct).ConfigureAwait(false);
                        if (pulled != null && store.UpsertSynced(pulled))
                        {
                            local.Sessions[id] = SerializeSession(pulled, remEntry.UpdatedAt);
                            downloadedSessions++;
                        }
                    }
                    else
                    {
                        // Both sides modified the same completed session -> merge fields so nothing is lost.
                        var pulled = await DownloadSessionAsync(transport, remEntry.Path, key, remEntry.Sha256, ct).ConfigureAwait(false);
                        if (pulled != null)
                        {
                            var merged = MergeSessions(locItem.Session, pulled, locItem.UpdatedAt >= remEntry.UpdatedAt);
                            store.UpsertSynced(merged);
                            var mergedItem = SerializeSession(merged, now);
                            local.Sessions[id] = mergedItem;
                            var path = SessionRemotePath(merged, mergedItem.Sha256);
                            await UploadBytesAsync(transport, path, mergedItem.Bytes, key, ct).ConfigureAwait(false);
                            if (!string.Equals(path, remEntry.Path, StringComparison.Ordinal))
                            {
                                stagedUploads.Add(path);
                                if (!string.IsNullOrEmpty(remEntry.Path)) supersededPaths.Add(remEntry.Path);
                            }
                            nextManifest.Sessions[id] = new SyncSessionEntry
                            {
                                Id = id,
                                Path = path,
                                UpdatedAt = now,
                                Sha256 = mergedItem.Sha256,
                                Deleted = false,
                            };
                            manifestChanged = true;
                            uploadedSessions++;
                        }
                    }
                }
            }

            // Prune expired tombstones (>90 days).
            foreach (var stale in nextManifest.Sessions.Values.Where(v => v.Deleted && now - v.UpdatedAt > TombstoneRetention).Select(v => v.Id).ToList())
            {
                nextManifest.Sessions.Remove(stale);
                manifestChanged = true;
            }

            // 4. Reconcile glossary, custom templates, and session organization.
            var metaUpdated = false;
            var (glChanged, glRef, glHash, glIds, glDeleted) = await SyncGlossaryAsync(transport, key, local, remoteManifest.Glossary, state, observedGlossaryIds, now, forceReencrypt, ct).ConfigureAwait(false);
            if (glChanged) { nextManifest.Glossary = glRef; manifestChanged = true; metaUpdated = true; }
            else if (glRef != null) nextManifest.Glossary = glRef;

            var (tplChanged, tplRef, tplHash, tplIds, tplDeleted) = await SyncTemplatesAsync(transport, key, local, remoteManifest.Templates, state, now, forceReencrypt, ct).ConfigureAwait(false);
            if (tplChanged) { nextManifest.Templates = tplRef; manifestChanged = true; metaUpdated = true; }
            else if (tplRef != null) nextManifest.Templates = tplRef;

            var (orgChanged, orgRef, orgHash, orgGroupIds, orgDeletedGroups) = await SyncOrganizationAsync(transport, key, local, remoteManifest.Organization, state, now, forceReencrypt, ct).ConfigureAwait(false);
            if (orgChanged) { nextManifest.Organization = orgRef; manifestChanged = true; metaUpdated = true; }
            else if (orgRef != null) nextManifest.Organization = orgRef;

            var (voicesChanged, voicesRef, voicesHash, voiceIds, deletedVoiceIds) = voices != null
                ? await SyncVoicesAsync(transport, key, local, remoteManifest.Voices, state, now, forceReencrypt, ct).ConfigureAwait(false)
                : (false, remoteManifest.Voices, state.KnownVoicesHash ?? "", state.KnownVoiceIds, state.DeletedVoiceIds);
            if (voicesChanged) { nextManifest.Voices = voicesRef; manifestChanged = true; metaUpdated = true; }
            else if (voicesRef != null) nextManifest.Voices = voicesRef;

            // 5. Commit updated manifest with optimistic lock (If-Match).
            string? finalETag = remoteManifestETag;
            if (manifestChanged)
            {
                var encodedManifest = SyncCodec.Encode(JsonSerializer.SerializeToUtf8Bytes(nextManifest, Json.Options), key);
                var put = await transport.PutAsync(ManifestPath, encodedManifest, "application/octet-stream", remoteManifestETag, ct).ConfigureAwait(false);
                if (put.Status == SyncPutStatus.PreconditionFailed)
                {
                    foreach (var staged in stagedUploads)
                    {
                        try { await transport.DeleteAsync(staged, ct).ConfigureAwait(false); } catch { }
                    }
                    Log.Debug($"sync: manifest 412 conflict, retrying ({attempt + 1}/{MaxConflictRetries})");
                    continue;
                }
                finalETag = put.ETag;
                if (string.IsNullOrEmpty(finalETag))
                {
                    // Nutstore PUT does not return ETag header; read fresh ETag on next sync or leave null.
                    var check = await transport.GetAsync(ManifestPath, null, ct).ConfigureAwait(false);
                    finalETag = check.ETag;
                }
                foreach (var oldPath in supersededPaths)
                {
                    try { await transport.DeleteAsync(oldPath, ct).ConfigureAwait(false); } catch { }
                }
            }

            // 6. Persist updated local sync state.
            state.RemoteFingerprint = fingerprint;
            state.LastManifestETag = finalETag;
            state.LastSyncAt = now;
            state.KnownSessions = local.Sessions.ToDictionary(
                kv => kv.Key,
                kv => new LocalSyncItem { Sha256 = kv.Value.Sha256, UpdatedAt = kv.Value.UpdatedAt },
                StringComparer.Ordinal);
            state.DeletedSessions = PruneTombstones(local.DeletedSessions, now);

            state.KnownGlossaryHash = glHash;
            state.KnownGlossaryIds = glIds;
            state.DeletedGlossaryIds = PruneTombstones(glDeleted, now);

            state.KnownTemplatesHash = tplHash;
            state.KnownTemplateIds = tplIds;
            state.DeletedTemplateIds = PruneTombstones(tplDeleted, now);

            state.KnownOrgHash = orgHash;
            state.KnownGroupIds = orgGroupIds;
            state.DeletedGroupIds = PruneTombstones(orgDeletedGroups, now);

            if (voices != null)
            {
                state.KnownVoicesHash = voicesHash;
                state.KnownVoiceIds = voiceIds;
                state.DeletedVoiceIds = PruneTombstones(deletedVoiceIds, now);
            }

            SaveState(state);
            return new(true, Summary: new(uploadedSessions, downloadedSessions, deletedSessions, metaUpdated, false));
        }

        return new(false, SyncFailure.ConflictRetryExhausted, "Manifest conflict persisted after retries.");
    }

    private async Task<byte[]?> ResolveEncryptionKeyAsync(SyncSettings cfg, string? passphrase, ISyncTransport transport, CancellationToken ct)
    {
        var headerBlob = await transport.GetAsync(E2eeHeaderPath, null, ct).ConfigureAwait(false);
        if (headerBlob.Status == SyncBlobStatus.Ok && headerBlob.Data is { Length: > 0 })
        {
            var header = Deserialize<SyncE2eeHeader>(headerBlob.Data);
            if (!cfg.EncryptEnabled || string.IsNullOrWhiteSpace(passphrase))
                throw new SyncTransportException(SyncFailure.PassphraseRequired, "Remote sync folder is encrypted.");
            var salt = Convert.FromBase64String(header.Salt);
            var key = SyncCodec.DeriveKey(passphrase, salt);
            if (!SyncCodec.VerifyKeyCheck(header.Check, key))
                throw new SyncTransportException(SyncFailure.WrongPassphrase, "Wrong E2EE passphrase.");
            return key;
        }

        if (!cfg.EncryptEnabled) return null;
        if (string.IsNullOrWhiteSpace(passphrase))
            throw new SyncTransportException(SyncFailure.PassphraseRequired, "E2EE passphrase is empty.");

        var newSalt = SyncCodec.GenerateSalt();
        var newKey = SyncCodec.DeriveKey(passphrase, newSalt);
        var newHeader = new SyncE2eeHeader
        {
            Version = 1,
            Salt = Convert.ToBase64String(newSalt),
            Check = SyncCodec.CreateKeyCheck(newKey),
        };
        var headerBytes = JsonSerializer.SerializeToUtf8Bytes(newHeader, Json.Options);
        await transport.PutAsync(E2eeHeaderPath, headerBytes, "application/json", null, ct).ConfigureAwait(false);
        return newKey;
    }

    private async Task<(bool Changed, SyncBlobRef? Ref, string Hash, HashSet<string> Ids, Dictionary<string, DateTime> Deleted)> SyncGlossaryAsync(
        ISyncTransport transport,
        byte[]? key,
        LocalSnapshot local,
        SyncBlobRef? remoteRef,
        LocalSyncState state,
        HashSet<string> observedGlossaryIds,
        DateTime now,
        bool forceReencrypt,
        CancellationToken ct)
    {
        var localModified = !string.Equals(local.GlossaryHash, state.KnownGlossaryHash, StringComparison.Ordinal);
        var remoteExists = remoteRef != null && !string.IsNullOrEmpty(remoteRef.Path);
        var remoteModified = remoteExists && !string.Equals(remoteRef!.Sha256, state.KnownGlossaryHash, StringComparison.Ordinal);

        if (!localModified && !remoteModified && remoteExists && !forceReencrypt && glossary.TryApplySynced(local.GlossaryRevision, null))
            return (false, remoteRef, local.GlossaryHash, local.GlossaryIds, local.DeletedGlossaryIds);

        SyncGlossaryPayload? remotePayload = null;
        if (remoteExists)
        {
            var blob = await transport.GetAsync(remoteRef!.Path, null, ct).ConfigureAwait(false);
            if (blob.Status == SyncBlobStatus.Ok && blob.Data is { Length: > 0 })
                remotePayload = Deserialize<SyncGlossaryPayload>(SyncCodec.Decode(blob.Data, key));
        }

        var current = (Payload: local.Glossary, Hash: local.GlossaryHash, Ids: local.GlossaryIds, Revision: local.GlossaryRevision);
        SyncGlossaryPayload merged;
        byte[] mergedBytes;
        string mergedHash;
        while (true)
        {
            localModified = !string.Equals(current.Hash, state.KnownGlossaryHash, StringComparison.Ordinal);
            merged = MergeGlossary(current.Payload, remotePayload, localModified, remoteModified);
            mergedBytes = JsonSerializer.SerializeToUtf8Bytes(merged, Json.Options);
            mergedHash = SyncCodec.Sha256Hex(mergedBytes);
            var replacement = remotePayload != null && mergedHash != current.Hash ? merged : null;
            if (glossary.TryApplySynced(current.Revision, replacement)) break;

            // Rebase after the network wait. Removed IDs from the old snapshot become tombstones,
            // including a global term moved into a project. No project terms enter this payload.
            ct.ThrowIfCancellationRequested();
            current = CaptureGlossary(state, now, observedGlossaryIds);
            observedGlossaryIds.UnionWith(current.Ids);
        }

        var needsUpload = forceReencrypt || !remoteExists || !string.Equals(mergedHash, remoteRef!.Sha256, StringComparison.Ordinal);
        SyncBlobRef? finalRef = remoteRef;
        if (needsUpload)
        {
            await UploadBytesAsync(transport, GlossaryPath, mergedBytes, key, ct).ConfigureAwait(false);
            finalRef = new SyncBlobRef { Path = GlossaryPath, UpdatedAt = now, Sha256 = mergedHash };
        }

        var finalIds = merged.Terms.Select(t => t.Id).ToHashSet(StringComparer.Ordinal);
        observedGlossaryIds.UnionWith(finalIds);
        return (needsUpload || remoteModified, finalRef, mergedHash, finalIds, merged.DeletedIds);
    }

    private static SyncGlossaryPayload MergeGlossary(
        SyncGlossaryPayload local,
        SyncGlossaryPayload? remote,
        bool localModified,
        bool remoteModified)
    {
        if (remote == null) return local;

        var deleted = new Dictionary<string, DateTime>(local.DeletedIds, StringComparer.Ordinal);
        foreach (var (id, at) in remote.DeletedIds)
            if (!deleted.TryGetValue(id, out var existing) || at > existing) deleted[id] = at;

        var byId = new Dictionary<string, GlossaryTerm>(StringComparer.Ordinal);
        var localMap = local.Terms.ToDictionary(t => t.Id, StringComparer.Ordinal);
        var remoteMap = remote.Terms.ToDictionary(t => t.Id, StringComparer.Ordinal);

        foreach (var id in localMap.Keys.Concat(remoteMap.Keys).Distinct(StringComparer.Ordinal))
        {
            if (deleted.ContainsKey(id)) continue;
            var hasL = localMap.TryGetValue(id, out var l);
            var hasR = remoteMap.TryGetValue(id, out var r);
            if (hasL && !hasR) byId[id] = l!.Clone();
            else if (!hasL && hasR) byId[id] = r!.Clone();
            else if (hasL && hasR)
            {
                var winner = (localModified && !remoteModified ? l! : r!).Clone();
                var other = localModified && !remoteModified ? r! : l!;
                winner.Misheard = winner.Misheard.Concat(other.Misheard).Distinct(StringComparer.Ordinal).ToList();
                foreach (var (lang, tr) in other.Translations)
                    winner.Translations.TryAdd(lang, tr);
                if (string.IsNullOrEmpty(winner.Note)) winner.Note = other.Note;
                byId[id] = winner;
            }
        }

        // Deduplicate terms created independently on two devices with identical Text.
        var deduped = new List<GlossaryTerm>();
        var byText = new Dictionary<string, GlossaryTerm>(StringComparer.Ordinal);
        foreach (var term in byId.Values.OrderBy(t => t.Id, StringComparer.Ordinal))
        {
            if (byText.TryGetValue(term.Text, out var existing))
            {
                existing.Misheard = existing.Misheard.Concat(term.Misheard).Distinct(StringComparer.Ordinal).ToList();
                foreach (var (lang, tr) in term.Translations) existing.Translations.TryAdd(lang, tr);
                if (string.IsNullOrEmpty(existing.Note)) existing.Note = term.Note;
            }
            else
            {
                byText[term.Text] = term;
                deduped.Add(term);
            }
        }

        var mergedScopes = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var (g, list) in remote.Scopes) mergedScopes[g] = list.Distinct(StringComparer.Ordinal).ToList();
        foreach (var (g, list) in local.Scopes)
        {
            if (mergedScopes.TryGetValue(g, out var existing))
                mergedScopes[g] = existing.Concat(list).Distinct(StringComparer.Ordinal).ToList();
            else
                mergedScopes[g] = list.Distinct(StringComparer.Ordinal).ToList();
        }
        var activeGroups = deduped.Select(t => t.Group).ToHashSet(StringComparer.Ordinal);
        foreach (var g in mergedScopes.Keys.Where(g => !activeGroups.Contains(g)).ToList())
            mergedScopes.Remove(g);

        return new SyncGlossaryPayload { Terms = deduped, Scopes = mergedScopes, DeletedIds = deleted };
    }

    private async Task<(bool Changed, SyncBlobRef? Ref, string Hash, HashSet<string> Ids, Dictionary<string, DateTime> Deleted)> SyncTemplatesAsync(
        ISyncTransport transport,
        byte[]? key,
        LocalSnapshot local,
        SyncBlobRef? remoteRef,
        LocalSyncState state,
        DateTime now,
        bool forceReencrypt,
        CancellationToken ct)
    {
        var localModified = !string.Equals(local.TemplatesHash, state.KnownTemplatesHash, StringComparison.Ordinal);
        var remoteExists = remoteRef != null && !string.IsNullOrEmpty(remoteRef.Path);
        var remoteModified = remoteExists && !string.Equals(remoteRef!.Sha256, state.KnownTemplatesHash, StringComparison.Ordinal);

        if (!localModified && !remoteModified && remoteExists && !forceReencrypt)
            return (false, remoteRef, local.TemplatesHash, local.TemplateIds, local.DeletedTemplateIds);

        SyncTemplatesPayload? remotePayload = null;
        if (remoteExists)
        {
            var blob = await transport.GetAsync(remoteRef!.Path, null, ct).ConfigureAwait(false);
            if (blob.Status == SyncBlobStatus.Ok && blob.Data is { Length: > 0 })
                remotePayload = Deserialize<SyncTemplatesPayload>(SyncCodec.Decode(blob.Data, key));
        }

        var merged = MergeTemplates(local.Templates, remotePayload, localModified, remoteModified);
        var mergedBytes = JsonSerializer.SerializeToUtf8Bytes(merged, Json.Options);
        var mergedHash = SyncCodec.Sha256Hex(mergedBytes);

        if (remotePayload != null && !string.Equals(mergedHash, local.TemplatesHash, StringComparison.Ordinal))
            applyTemplates(merged.Templates);

        var needsUpload = forceReencrypt || !remoteExists || !string.Equals(mergedHash, remoteRef!.Sha256, StringComparison.Ordinal);
        SyncBlobRef? finalRef = remoteRef;
        if (needsUpload)
        {
            await UploadBytesAsync(transport, TemplatesPath, mergedBytes, key, ct).ConfigureAwait(false);
            finalRef = new SyncBlobRef { Path = TemplatesPath, UpdatedAt = now, Sha256 = mergedHash };
        }

        var finalIds = merged.Templates.Select(t => t.Id).ToHashSet(StringComparer.Ordinal);
        return (needsUpload || remoteModified, finalRef, mergedHash, finalIds, merged.DeletedIds);
    }

    private static SyncTemplatesPayload MergeTemplates(
        SyncTemplatesPayload local,
        SyncTemplatesPayload? remote,
        bool localModified,
        bool remoteModified)
    {
        if (remote == null) return local;

        var deleted = new Dictionary<string, DateTime>(local.DeletedIds, StringComparer.Ordinal);
        foreach (var (id, at) in remote.DeletedIds)
            if (!deleted.TryGetValue(id, out var existing) || at > existing) deleted[id] = at;

        var localMap = local.Templates.Where(t => !t.BuiltIn).ToDictionary(t => t.Id, StringComparer.Ordinal);
        var remoteMap = remote.Templates.Where(t => !t.BuiltIn).ToDictionary(t => t.Id, StringComparer.Ordinal);
        var merged = new List<NoteTemplate>();

        foreach (var id in localMap.Keys.Concat(remoteMap.Keys).Distinct(StringComparer.Ordinal).OrderBy(x => x, StringComparer.Ordinal))
        {
            if (deleted.ContainsKey(id)) continue;
            var hasL = localMap.TryGetValue(id, out var l);
            var hasR = remoteMap.TryGetValue(id, out var r);
            if (hasL && !hasR) merged.Add(l!);
            else if (!hasL && hasR) merged.Add(r!);
            else if (hasL && hasR) merged.Add(localModified && !remoteModified ? l! : r!);
        }

        return new SyncTemplatesPayload { Templates = merged, DeletedIds = deleted };
    }

    private async Task<(bool Changed, SyncBlobRef? Ref, string Hash, HashSet<string> GroupIds, Dictionary<string, DateTime> DeletedGroups)> SyncOrganizationAsync(
        ISyncTransport transport,
        byte[]? key,
        LocalSnapshot local,
        SyncBlobRef? remoteRef,
        LocalSyncState state,
        DateTime now,
        bool forceReencrypt,
        CancellationToken ct)
    {
        var localModified = !string.Equals(local.OrgHash, state.KnownOrgHash, StringComparison.Ordinal);
        var remoteExists = remoteRef != null && !string.IsNullOrEmpty(remoteRef.Path);
        var remoteModified = remoteExists && !string.Equals(remoteRef!.Sha256, state.KnownOrgHash, StringComparison.Ordinal);

        if (!localModified && !remoteModified && remoteExists && !forceReencrypt)
            return (false, remoteRef, local.OrgHash, local.GroupIds, local.DeletedGroupIds);

        SyncOrganizationPayload? remotePayload = null;
        if (remoteExists)
        {
            var blob = await transport.GetAsync(remoteRef!.Path, null, ct).ConfigureAwait(false);
            if (blob.Status == SyncBlobStatus.Ok && blob.Data is { Length: > 0 })
                remotePayload = Deserialize<SyncOrganizationPayload>(SyncCodec.Decode(blob.Data, key));
        }

        var merged = MergeOrganization(local.Organization, remotePayload, localModified, remoteModified);
        var mergedBytes = JsonSerializer.SerializeToUtf8Bytes(merged, Json.Options);
        var mergedHash = SyncCodec.Sha256Hex(mergedBytes);

        if (remotePayload != null && !string.Equals(mergedHash, local.OrgHash, StringComparison.Ordinal))
        {
            var entries = merged.Sessions.ToDictionary(
                kv => kv.Key,
                kv => (kv.Value.GroupId, kv.Value.Archived),
                StringComparer.Ordinal);
            store.ApplyOrganizationSnapshot(merged.Groups, entries);
        }

        var needsUpload = forceReencrypt || !remoteExists || !string.Equals(mergedHash, remoteRef!.Sha256, StringComparison.Ordinal);
        SyncBlobRef? finalRef = remoteRef;
        if (needsUpload)
        {
            await UploadBytesAsync(transport, OrgPath, mergedBytes, key, ct).ConfigureAwait(false);
            finalRef = new SyncBlobRef { Path = OrgPath, UpdatedAt = now, Sha256 = mergedHash };
        }

        var finalGroupIds = merged.Groups.Select(g => g.Id).ToHashSet(StringComparer.Ordinal);
        return (needsUpload || remoteModified, finalRef, mergedHash, finalGroupIds, merged.DeletedGroupIds);
    }

    private static SyncOrganizationPayload MergeOrganization(
        SyncOrganizationPayload local,
        SyncOrganizationPayload? remote,
        bool localModified,
        bool remoteModified)
    {
        if (remote == null) return local;

        var deletedGroups = new Dictionary<string, DateTime>(local.DeletedGroupIds, StringComparer.Ordinal);
        foreach (var (id, at) in remote.DeletedGroupIds)
            if (!deletedGroups.TryGetValue(id, out var existing) || at > existing) deletedGroups[id] = at;

        var groups = new List<SessionGroup>();
        var idToCanonicalId = new Dictionary<string, string>(StringComparer.Ordinal);
        var nameToId = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        var orderedSources = localModified && !remoteModified
            ? local.Groups.Concat(remote.Groups)
            : remote.Groups.Concat(local.Groups);

        foreach (var g in orderedSources)
        {
            if (deletedGroups.ContainsKey(g.Id)) continue;
            if (idToCanonicalId.ContainsKey(g.Id)) continue;
            if (nameToId.TryGetValue(g.Name, out var existingId))
            {
                idToCanonicalId[g.Id] = existingId;
                continue;
            }
            idToCanonicalId[g.Id] = g.Id;
            nameToId[g.Name] = g.Id;
            groups.Add(g);
        }

        var validGroupIds = groups.Select(g => g.Id).ToHashSet(StringComparer.Ordinal);
        var sessions = new Dictionary<string, SyncOrganizationEntry>(StringComparer.Ordinal);
        var first = localModified && !remoteModified ? remote.Sessions : local.Sessions;
        var second = localModified && !remoteModified ? local.Sessions : remote.Sessions;

        foreach (var src in new[] { first, second })
        {
            foreach (var (sid, entry) in src)
            {
                var mappedGroup = entry.GroupId != null && idToCanonicalId.TryGetValue(entry.GroupId, out var cid) && validGroupIds.Contains(cid)
                    ? cid
                    : null;
                if (mappedGroup == null && !entry.Archived)
                {
                    sessions.Remove(sid);
                    continue;
                }
                sessions[sid] = new SyncOrganizationEntry { GroupId = mappedGroup, Archived = entry.Archived };
            }
        }

        return new SyncOrganizationPayload
        {
            Groups = groups,
            Sessions = sessions,
            DeletedGroupIds = deletedGroups,
        };
    }

    private async Task<(bool Changed, SyncBlobRef? Ref, string Hash, HashSet<string> Ids, Dictionary<string, DateTime> Deleted)> SyncVoicesAsync(
        ISyncTransport transport,
        byte[]? key,
        LocalSnapshot local,
        SyncBlobRef? remoteRef,
        LocalSyncState state,
        DateTime now,
        bool forceReencrypt,
        CancellationToken ct)
    {
        var localModified = !string.Equals(local.VoicesHash, state.KnownVoicesHash, StringComparison.Ordinal);
        var remoteExists = remoteRef != null && !string.IsNullOrEmpty(remoteRef.Path);
        var remoteModified = remoteExists && !string.Equals(remoteRef!.Sha256, state.KnownVoicesHash, StringComparison.Ordinal);

        if (!localModified && !remoteModified && remoteExists && !forceReencrypt)
            return (false, remoteRef, local.VoicesHash, local.VoiceIds, local.DeletedVoiceIds);

        SyncVoicesPayload? remotePayload = null;
        if (remoteExists)
        {
            var blob = await transport.GetAsync(remoteRef!.Path, null, ct).ConfigureAwait(false);
            if (blob.Status == SyncBlobStatus.Ok && blob.Data is { Length: > 0 })
                remotePayload = Deserialize<SyncVoicesPayload>(SyncCodec.Decode(blob.Data, key));
        }

        var merged = MergeVoices(local.Voices, remotePayload, localModified, remoteModified);
        var mergedBytes = JsonSerializer.SerializeToUtf8Bytes(merged, Json.Options);
        var mergedHash = SyncCodec.Sha256Hex(mergedBytes);

        if (remotePayload != null && !string.Equals(mergedHash, local.VoicesHash, StringComparison.Ordinal))
            voices!.ApplySynced(merged.Profiles);

        var needsUpload = forceReencrypt || !remoteExists || !string.Equals(mergedHash, remoteRef!.Sha256, StringComparison.Ordinal);
        SyncBlobRef? finalRef = remoteRef;
        if (needsUpload)
        {
            await UploadBytesAsync(transport, VoicesPath, mergedBytes, key, ct).ConfigureAwait(false);
            finalRef = new SyncBlobRef { Path = VoicesPath, UpdatedAt = now, Sha256 = mergedHash };
        }

        var finalIds = merged.Profiles.Select(p => p.Id).ToHashSet(StringComparer.Ordinal);
        return (needsUpload || remoteModified, finalRef, mergedHash, finalIds, merged.DeletedIds);
    }

    internal static SyncVoicesPayload MergeVoices(
        SyncVoicesPayload local,
        SyncVoicesPayload? remote,
        bool localModified,
        bool remoteModified)
    {
        if (remote == null) return local;

        var deleted = new Dictionary<string, DateTime>(local.DeletedIds, StringComparer.Ordinal);
        foreach (var (id, at) in remote.DeletedIds)
            if (!deleted.TryGetValue(id, out var existing) || at > existing) deleted[id] = at;

        var localMap = local.Profiles.ToDictionary(p => p.Id, StringComparer.Ordinal);
        var remoteMap = remote.Profiles.ToDictionary(p => p.Id, StringComparer.Ordinal);
        var byId = new List<VoiceProfile>();

        foreach (var id in localMap.Keys.Concat(remoteMap.Keys).Distinct(StringComparer.Ordinal).OrderBy(x => x, StringComparer.Ordinal))
        {
            if (deleted.ContainsKey(id)) continue;
            var hasL = localMap.TryGetValue(id, out var l);
            var hasR = remoteMap.TryGetValue(id, out var r);
            if (hasL && !hasR) byId.Add(l!);
            else if (!hasL && hasR) byId.Add(r!);
            else if (hasL && hasR)
            {
                if (l!.UpdatedAt > r!.UpdatedAt) byId.Add(l);
                else if (r.UpdatedAt > l.UpdatedAt) byId.Add(r);
                else byId.Add(localModified && !remoteModified ? l : r);
            }
        }

        // Deduplicate profiles sharing the same name across devices, keeping the newer / more-sampled one.
        var deduped = new Dictionary<string, VoiceProfile>(StringComparer.CurrentCultureIgnoreCase);
        foreach (var p in byId)
        {
            var key = p.Name.Trim();
            if (!deduped.TryGetValue(key, out var existing)
                || p.UpdatedAt > existing.UpdatedAt
                || (p.UpdatedAt == existing.UpdatedAt && p.Samples > existing.Samples))
            {
                deduped[key] = p;
            }
        }

        return new SyncVoicesPayload
        {
            Profiles = deduped.Values.OrderBy(p => p.Id, StringComparer.Ordinal).ToList(),
            DeletedIds = deleted,
        };
    }

    internal static Session MergeSessions(Session local, Session remote, bool preferLocal)
    {
        var primary = preferLocal ? local : remote;
        var secondary = preferLocal ? remote : local;
        var copy = JsonSerializer.Deserialize<Session>(JsonSerializer.Serialize(primary, Json.Options), Json.Options)!;

        // Keep the fuller transcript if one side has more lines.
        if (secondary.Lines.Count > copy.Lines.Count)
            copy.Lines = JsonSerializer.Deserialize<List<TranscriptLine>>(JsonSerializer.Serialize(secondary.Lines, Json.Options), Json.Options)!;

        MeetingNotes? otherNotesForTodoMerge = secondary.Notes;
        if (copy.Notes is null or { IsEmpty: true } && secondary.Notes is { IsEmpty: false })
        {
            copy.Notes = JsonSerializer.Deserialize<MeetingNotes>(JsonSerializer.Serialize(secondary.Notes, Json.Options), Json.Options);
            otherNotesForTodoMerge = primary.Notes;
        }
        else if (copy.Notes != null && secondary.Notes is { IsEmpty: false } && secondary.Notes.UpdatedAt > copy.Notes.UpdatedAt)
        {
            // Keep the newer notes generation while still carrying forward any post-regeneration todo toggles.
            otherNotesForTodoMerge = copy.Notes;
            copy.Notes = JsonSerializer.Deserialize<MeetingNotes>(JsonSerializer.Serialize(secondary.Notes, Json.Options), Json.Options);
        }

        // Field-level LWW for explicit meeting renames so a todo toggle on the other device never reverts a newer title.
        if (secondary.TitleUpdatedAt is { } secTitleAt
            && (copy.TitleUpdatedAt == null || secTitleAt > copy.TitleUpdatedAt.Value))
        {
            copy.Title = secondary.Title;
            copy.Renamed = secondary.Renamed ?? true;
            copy.TitleUpdatedAt = secTitleAt;
        }
        else if (copy.TitleUpdatedAt == null && secondary.TitleUpdatedAt == null
            && copy.Renamed != true && secondary.Renamed == true)
        {
            copy.Title = secondary.Title;
            copy.Renamed = true;
        }

        // 整理稿: the newer one wins.
        if (secondary.Cleaned is { } otherClean && (copy.Cleaned == null || otherClean.UpdatedAt > copy.Cleaned.UpdatedAt))
            copy.Cleaned = JsonSerializer.Deserialize<CleanTranscript>(JsonSerializer.Serialize(otherClean, Json.Options), Json.Options);

        copy.TemplateId ??= secondary.TemplateId;
        copy.SpeakerDisplay ??= secondary.SpeakerDisplay;
        if (string.IsNullOrWhiteSpace(copy.UserNotes) && !string.IsNullOrWhiteSpace(secondary.UserNotes))
            copy.UserNotes = secondary.UserNotes;
        // Preserve starred highlights from either side.
        var secondaryStarred = secondary.Lines.Where(l => l.Starred == true).Select(l => l.Id).ToHashSet(StringComparer.Ordinal);
        if (secondaryStarred.Count > 0)
        {
            foreach (var l in copy.Lines)
                if (secondaryStarred.Contains(l.Id)) l.Starred = true;
        }
        // Field-level LWW for todo checkmarks (check & uncheck), matched by stable Id first then content key.
        if (copy.Notes != null && otherNotesForTodoMerge != null)
            MergeTodoStates(copy.Notes, otherNotesForTodoMerge);

        if (secondary.VoiceNames != null)
        {
            copy.VoiceNames ??= new();
            foreach (var (k, v) in secondary.VoiceNames)
                copy.VoiceNames.TryAdd(k, v);
        }
        if (secondary.VoiceGuesses != null)
        {
            copy.VoiceGuesses ??= new();
            foreach (var (k, v) in secondary.VoiceGuesses)
                copy.VoiceGuesses.TryAdd(k, v);
        }
        if (secondary.VoiceVectors != null)
        {
            copy.VoiceVectors ??= new();
            foreach (var (k, v) in secondary.VoiceVectors)
                copy.VoiceVectors.TryAdd(k, (float[])v.Clone());
        }
        return copy;
    }

    private static void MergeTodoStates(MeetingNotes target, MeetingNotes other)
    {
        static IEnumerable<NoteItem> AllTodos(MeetingNotes notes)
        {
            foreach (var t in notes.Todos) yield return t;
            if (notes.Sections != null)
                foreach (var sec in notes.Sections.Where(TodoCenter.IsTodoSection))
                    foreach (var t in sec.Items)
                        yield return t;
        }

        static bool IsNewerState(NoteItem candidate, NoteItem existing)
        {
            if (candidate.DoneAt is { } cAt)
                return existing.DoneAt == null || cAt > existing.DoneAt.Value;
            return existing.DoneAt == null && candidate.Done == true && existing.Done != true;
        }

        var byId = new Dictionary<string, NoteItem>(StringComparer.Ordinal);
        var byKey = new Dictionary<string, NoteItem>(StringComparer.Ordinal);
        foreach (var item in AllTodos(other))
        {
            if (!string.IsNullOrWhiteSpace(item.Id))
            {
                if (!byId.TryGetValue(item.Id, out var cur) || IsNewerState(item, cur))
                    byId[item.Id] = item;
            }
            var key = TodoCenter.ItemKey(item.Text, item.Owner, item.Due);
            if (!byKey.TryGetValue(key, out var curKey) || IsNewerState(item, curKey))
                byKey[key] = item;
        }

        // If `target` was regenerated more recently than `other`, do not let pre-regeneration checkmarks bleed into fresh todos.
        var targetRegenerated = other.UpdatedAt != default && target.UpdatedAt > other.UpdatedAt;

        foreach (var t in AllTodos(target))
        {
            NoteItem? match = null;
            if (!string.IsNullOrWhiteSpace(t.Id))
                byId.TryGetValue(t.Id, out match);
            if (match == null)
            {
                var key = TodoCenter.ItemKey(t.Text, t.Owner, t.Due);
                if (byKey.TryGetValue(key, out var byK)
                    && (string.IsNullOrWhiteSpace(t.Id) || string.IsNullOrWhiteSpace(byK.Id) || string.Equals(t.Id, byK.Id, StringComparison.Ordinal)))
                {
                    match = byK;
                }
            }
            if (match == null) continue;

            if (string.IsNullOrWhiteSpace(t.Id) && !string.IsNullOrWhiteSpace(match.Id))
                t.Id = match.Id;

            if (match.DoneAt is { } matchAt)
            {
                if (targetRegenerated && matchAt <= target.UpdatedAt) continue;
                if (t.DoneAt == null || matchAt > t.DoneAt.Value)
                {
                    t.Done = match.Done == true ? true : null;
                    t.DoneAt = matchAt;
                }
            }
            else if (t.DoneAt == null && !targetRegenerated && match.Done == true)
            {
                t.Done = true;
            }
        }
    }

    private sealed record SerializedSession(Session Session, byte[] Bytes, string Sha256, DateTime UpdatedAt);

    private sealed class LocalSnapshot
    {
        public Dictionary<string, SerializedSession> Sessions { get; init; } = new(StringComparer.Ordinal);
        public Dictionary<string, DateTime> DeletedSessions { get; init; } = new(StringComparer.Ordinal);
        public SyncGlossaryPayload Glossary { get; init; } = new();
        public string GlossaryHash { get; init; } = "";
        public long GlossaryRevision { get; init; }
        public HashSet<string> GlossaryIds { get; init; } = new(StringComparer.Ordinal);
        public Dictionary<string, DateTime> DeletedGlossaryIds { get; init; } = new(StringComparer.Ordinal);
        public SyncTemplatesPayload Templates { get; init; } = new();
        public string TemplatesHash { get; init; } = "";
        public HashSet<string> TemplateIds { get; init; } = new(StringComparer.Ordinal);
        public Dictionary<string, DateTime> DeletedTemplateIds { get; init; } = new(StringComparer.Ordinal);
        public SyncOrganizationPayload Organization { get; init; } = new();
        public string OrgHash { get; init; } = "";
        public HashSet<string> GroupIds { get; init; } = new(StringComparer.Ordinal);
        public Dictionary<string, DateTime> DeletedGroupIds { get; init; } = new(StringComparer.Ordinal);
        public SyncVoicesPayload Voices { get; init; } = new();
        public string VoicesHash { get; init; } = "";
        public HashSet<string> VoiceIds { get; init; } = new(StringComparer.Ordinal);
        public Dictionary<string, DateTime> DeletedVoiceIds { get; init; } = new(StringComparer.Ordinal);
    }

    private LocalSnapshot CaptureLocalSnapshot(LocalSyncState state, DateTime now, HashSet<string> observedGlossaryIds)
    {
        var liveId = store.LiveId;
        var sessions = new Dictionary<string, SerializedSession>(StringComparer.Ordinal);
        foreach (var s in store.All)
        {
            if (s.Id == liveId || s.EndedAt == null || s.Lines.Count == 0) continue;
            var snap = store.Snapshot(s.Id);
            if (snap == null || snap.EndedAt == null || snap.Lines.Count == 0) continue;
            var item = SerializeSession(snap, now);
            if (state.KnownSessions.TryGetValue(s.Id, out var known) && string.Equals(known.Sha256, item.Sha256, StringComparison.Ordinal))
                item = item with { UpdatedAt = known.UpdatedAt };
            sessions[s.Id] = item;
        }

        var deletedSessions = new Dictionary<string, DateTime>(state.DeletedSessions, StringComparer.Ordinal);
        foreach (var knownId in state.KnownSessions.Keys)
        {
            if (knownId != liveId && !sessions.ContainsKey(knownId) && !deletedSessions.ContainsKey(knownId))
                deletedSessions[knownId] = now;
        }
        foreach (var activeId in sessions.Keys)
            deletedSessions.Remove(activeId);

        var (glPayload, glHash, glIds, glRevision) = CaptureGlossary(state, now, observedGlossaryIds);

        var customTemplates = getTemplates().Where(t => !t.BuiltIn).ToList();
        var tplIds = customTemplates.Select(t => t.Id).ToHashSet(StringComparer.Ordinal);
        var tplDeleted = new Dictionary<string, DateTime>(state.DeletedTemplateIds, StringComparer.Ordinal);
        foreach (var oldId in state.KnownTemplateIds)
            if (!tplIds.Contains(oldId) && !tplDeleted.ContainsKey(oldId)) tplDeleted[oldId] = now;
        foreach (var id in tplIds) tplDeleted.Remove(id);
        var tplPayload = new SyncTemplatesPayload { Templates = customTemplates, DeletedIds = tplDeleted };
        var tplHash = SyncCodec.Sha256Hex(JsonSerializer.SerializeToUtf8Bytes(tplPayload, Json.Options));

        var (groups, orgEntries) = store.ExportOrganizationSnapshot();
        var groupIds = groups.Select(g => g.Id).ToHashSet(StringComparer.Ordinal);
        var groupDeleted = new Dictionary<string, DateTime>(state.DeletedGroupIds, StringComparer.Ordinal);
        foreach (var oldId in state.KnownGroupIds)
            if (!groupIds.Contains(oldId) && !groupDeleted.ContainsKey(oldId)) groupDeleted[oldId] = now;
        foreach (var id in groupIds) groupDeleted.Remove(id);
        var orgPayload = new SyncOrganizationPayload
        {
            Groups = groups,
            Sessions = orgEntries.ToDictionary(kv => kv.Key, kv => new SyncOrganizationEntry { GroupId = kv.Value.GroupId, Archived = kv.Value.Archived }, StringComparer.Ordinal),
            DeletedGroupIds = groupDeleted,
        };
        var orgHash = SyncCodec.Sha256Hex(JsonSerializer.SerializeToUtf8Bytes(orgPayload, Json.Options));

        var voiceProfiles = voices?.ExportSnapshot() ?? [];
        var voiceIds = voiceProfiles.Select(p => p.Id).ToHashSet(StringComparer.Ordinal);
        var voiceDeleted = new Dictionary<string, DateTime>(state.DeletedVoiceIds, StringComparer.Ordinal);
        foreach (var oldId in state.KnownVoiceIds)
            if (!voiceIds.Contains(oldId) && !voiceDeleted.ContainsKey(oldId)) voiceDeleted[oldId] = now;
        foreach (var id in voiceIds) voiceDeleted.Remove(id);
        var voicesPayload = new SyncVoicesPayload
        {
            Profiles = voiceProfiles.OrderBy(p => p.Id, StringComparer.Ordinal).ToList(),
            DeletedIds = voiceDeleted,
        };
        var voicesHash = voices != null
            ? SyncCodec.Sha256Hex(JsonSerializer.SerializeToUtf8Bytes(voicesPayload, Json.Options))
            : (state.KnownVoicesHash ?? "");

        return new LocalSnapshot
        {
            Sessions = sessions,
            DeletedSessions = deletedSessions,
            Glossary = glPayload,
            GlossaryHash = glHash,
            GlossaryIds = glIds,
            DeletedGlossaryIds = glPayload.DeletedIds,
            GlossaryRevision = glRevision,
            Templates = tplPayload,
            TemplatesHash = tplHash,
            TemplateIds = tplIds,
            DeletedTemplateIds = tplDeleted,
            Organization = orgPayload,
            OrgHash = orgHash,
            GroupIds = groupIds,
            DeletedGroupIds = groupDeleted,
            Voices = voicesPayload,
            VoicesHash = voicesHash,
            VoiceIds = voiceIds,
            DeletedVoiceIds = voiceDeleted,
        };
    }

    private (SyncGlossaryPayload Payload, string Hash, HashSet<string> Ids, long Revision) CaptureGlossary(
        LocalSyncState state, DateTime now, IEnumerable<string> observedIds)
    {
        var (terms, scopes) = glossary.ExportSnapshot(out var revision);
        var glIds = terms.Select(t => t.Id).ToHashSet(StringComparer.Ordinal);
        var glDeleted = new Dictionary<string, DateTime>(state.DeletedGlossaryIds, StringComparer.Ordinal);
        foreach (var oldId in state.KnownGlossaryIds.Concat(observedIds))
            if (!glIds.Contains(oldId) && !glDeleted.ContainsKey(oldId)) glDeleted[oldId] = now;
        foreach (var id in glIds) glDeleted.Remove(id);
        var glPayload = new SyncGlossaryPayload { Terms = terms, Scopes = scopes, DeletedIds = glDeleted };
        var glHash = SyncCodec.Sha256Hex(JsonSerializer.SerializeToUtf8Bytes(glPayload, Json.Options));
        return (glPayload, glHash, glIds, revision);
    }

    private bool HasLocalChanges(LocalSnapshot local, LocalSyncState state)
    {
        if (local.Sessions.Count != state.KnownSessions.Count) return true;
        foreach (var (id, item) in local.Sessions)
            if (!state.KnownSessions.TryGetValue(id, out var known) || !string.Equals(known.Sha256, item.Sha256, StringComparison.Ordinal))
                return true;
        if (!string.Equals(local.GlossaryHash, state.KnownGlossaryHash, StringComparison.Ordinal)) return true;
        if (!string.Equals(local.TemplatesHash, state.KnownTemplatesHash, StringComparison.Ordinal)) return true;
        if (!string.Equals(local.OrgHash, state.KnownOrgHash, StringComparison.Ordinal)) return true;
        if (voices != null && !string.Equals(local.VoicesHash, state.KnownVoicesHash, StringComparison.Ordinal)) return true;
        return false;
    }

    private static SerializedSession SerializeSession(Session s, DateTime updatedAt)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(s, Json.Options);
        return new(s, bytes, SyncCodec.Sha256Hex(bytes), updatedAt);
    }

    private static string SessionRemotePath(Session s, string? sha256 = null)
    {
        var bucket = s.StartedAt.ToUniversalTime().ToString("yyyy-MM", CultureInfo.InvariantCulture);
        if (!string.IsNullOrEmpty(sha256) && sha256.Length >= 8)
            return $"sessions/{bucket}/{s.Id}-{sha256[..8]}.dat";
        return $"sessions/{bucket}/{s.Id}.dat";
    }

    private static async Task UploadBytesAsync(ISyncTransport transport, string path, byte[] plainBytes, byte[]? key, CancellationToken ct)
    {
        var encoded = SyncCodec.Encode(plainBytes, key);
        await transport.PutAsync(path, encoded, "application/octet-stream", null, ct).ConfigureAwait(false);
    }

    private static async Task<Session?> DownloadSessionAsync(ISyncTransport transport, string path, byte[]? key, string? expectedSha256, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        var blob = await transport.GetAsync(path, null, ct).ConfigureAwait(false);
        if (blob.Status != SyncBlobStatus.Ok || blob.Data is not { Length: > 0 }) return null;
        var plain = SyncCodec.Decode(blob.Data, key);
        if (!string.IsNullOrEmpty(expectedSha256)
            && !string.Equals(SyncCodec.Sha256Hex(plain), expectedSha256, StringComparison.OrdinalIgnoreCase))
        {
            Log.Debug("sync: session hash mismatch, isolating entry");
            return null;
        }
        var session = Deserialize<Session>(plain);
        return session.EndedAt == null || session.Lines.Count == 0 ? null : session;
    }

    private static T Deserialize<T>(byte[] utf8Json)
    {
        try
        {
            return JsonSerializer.Deserialize<T>(utf8Json, Json.Options)
                ?? throw new SyncTransportException(SyncFailure.CorruptData, $"Null payload for {typeof(T).Name}");
        }
        catch (JsonException ex)
        {
            throw new SyncTransportException(SyncFailure.CorruptData, $"Invalid JSON for {typeof(T).Name}", inner: ex);
        }
    }

    private static Dictionary<string, DateTime> PruneTombstones(Dictionary<string, DateTime> source, DateTime now) =>
        source.Where(kv => now - kv.Value <= TombstoneRetention).ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);

    private LocalSyncState LoadState()
    {
        try
        {
            if (File.Exists(statePath))
                return JsonSerializer.Deserialize<LocalSyncState>(File.ReadAllText(statePath, Encoding.UTF8), Json.Options) ?? new();
        }
        catch (Exception e)
        {
            Log.Debug($"sync: state unreadable ({e.GetType().Name}), starting fresh");
        }
        return new();
    }

    private void SaveState(LocalSyncState state)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(statePath)!);
            var tmp = statePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(state, Json.Options), Encoding.UTF8);
            File.Move(tmp, statePath, overwrite: true);
        }
        catch (Exception e)
        {
            Log.Debug($"sync: state save failed ({e.GetType().Name})");
        }
    }

    private void SetStatus(SyncStatus next)
    {
        lock (statusGate) status = next;
        Changed?.Invoke();
    }

    public void Dispose()
    {
        lock (statusGate)
        {
            disposed = true;
            debounceTimer?.Dispose();
            debounceTimer = null;
        }
        syncGate.Dispose();
    }
}
