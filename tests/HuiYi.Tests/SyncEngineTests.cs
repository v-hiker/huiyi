using System.Net;
using System.Text;
using HuiYi.Sync;

namespace HuiYi.Tests;

public sealed class SyncEngineTests
{
    private sealed class InMemorySyncTransport : ISyncTransport
    {
        private readonly object gate = new();
        private readonly Dictionary<string, (byte[] Data, string ETag)> files = new(StringComparer.Ordinal);
        public int GetCount { get; private set; }
        public int PutCount { get; private set; }
        public int DeleteCount { get; private set; }
        public int InjectPreconditionFailuresOnManifestPut { get; set; }
        public Action? BeforeNextManifestPut { get; set; }
        public Func<Task>? BeforeNextGlossaryGet { get; set; }

        public byte[]? RawFile(string path)
        {
            lock (gate) return files.TryGetValue(path, out var v) ? v.Data.ToArray() : null;
        }

        public IReadOnlyCollection<string> Paths
        {
            get { lock (gate) return files.Keys.ToList(); }
        }

        public Task<SyncTestResult> TestConnectionAsync(CancellationToken ct = default) =>
            Task.FromResult(new SyncTestResult(true));

        public Task EnsureDirectoryAsync(string relativeDir, CancellationToken ct = default) =>
            Task.CompletedTask;

        public async Task<SyncBlobResult> GetAsync(string relativePath, string? ifNoneMatch = null, CancellationToken ct = default)
        {
            if (relativePath == "meta/glossary.dat" && BeforeNextGlossaryGet is { } hook)
            {
                BeforeNextGlossaryGet = null;
                await hook().WaitAsync(ct);
            }
            lock (gate)
            {
                GetCount++;
                if (!files.TryGetValue(relativePath, out var entry))
                    return new SyncBlobResult(SyncBlobStatus.NotFound);
                if (!string.IsNullOrEmpty(ifNoneMatch) && string.Equals(ifNoneMatch, entry.ETag, StringComparison.Ordinal))
                    return new SyncBlobResult(SyncBlobStatus.NotModified, ETag: entry.ETag);
                return new SyncBlobResult(SyncBlobStatus.Ok, entry.Data.ToArray(), entry.ETag);
            }
        }

        public Task<SyncPutResult> PutAsync(string relativePath, byte[] data, string contentType = "application/octet-stream", string? ifMatch = null, CancellationToken ct = default)
        {
            if (relativePath == "manifest.dat" && BeforeNextManifestPut is { } hook)
            {
                BeforeNextManifestPut = null;
                hook();
            }

            lock (gate)
            {
                PutCount++;
                if (relativePath == "manifest.dat" && InjectPreconditionFailuresOnManifestPut > 0)
                {
                    InjectPreconditionFailuresOnManifestPut--;
                    return Task.FromResult(new SyncPutResult(SyncPutStatus.PreconditionFailed));
                }
                if (!string.IsNullOrEmpty(ifMatch) && files.TryGetValue(relativePath, out var existing)
                    && !string.Equals(ifMatch, existing.ETag, StringComparison.Ordinal))
                {
                    return Task.FromResult(new SyncPutResult(SyncPutStatus.PreconditionFailed));
                }
                // Simulate Nutstore's unquoted ETag format.
                var etag = Guid.NewGuid().ToString("N")[..22];
                files[relativePath] = (data.ToArray(), etag);
                return Task.FromResult(new SyncPutResult(SyncPutStatus.Ok, etag));
            }
        }

        public Task DeleteAsync(string relativePath, CancellationToken ct = default)
        {
            lock (gate)
            {
                DeleteCount++;
                files.Remove(relativePath);
                return Task.CompletedTask;
            }
        }

        public void Dispose() { }
    }

    private sealed class DeviceFixture : IDisposable
    {
        public string Root { get; }
        public SessionStore Store { get; }
        public Glossary Glossary { get; }
        public List<NoteTemplate> Templates { get; set; } = [];
        public SyncSettings Settings { get; }
        public string? Password { get; set; } = "app-pass-123";
        public string? Passphrase { get; set; }
        public SyncEngine Engine { get; }

        public DeviceFixture(InMemorySyncTransport sharedRemote, bool encrypt = false, string? passphrase = null)
        {
            Root = Path.Combine(Path.GetTempPath(), "huiyi-sync-test-" + Guid.NewGuid().ToString("N")[..10]);
            Directory.CreateDirectory(Root);
            Store = new SessionStore(Path.Combine(Root, "Sessions"));
            Glossary = new Glossary(Path.Combine(Root, "glossary.json"), Store.HasGroup);
            Passphrase = passphrase;
            Settings = new SyncSettings
            {
                Enabled = true,
                ServerUrl = "https://dav.jianguoyun.com/dav/",
                RemoteFolder = "HuiYiSync",
                Username = "user@example.com",
                EncryptEnabled = encrypt,
            };
            Engine = new SyncEngine(
                () => Settings,
                Store,
                Glossary,
                () => Templates,
                next => Templates = next.ToList(),
                _ => sharedRemote,
                () => Password,
                () => Passphrase,
                Path.Combine(Root, "sync-state.json"));
        }

        public Session AddCompletedMeeting(string title, string lineText, string? translated = null)
        {
            var s = Store.Begin();
            Store.Mutate(s.Id, x =>
            {
                x.Lines.Add(new TranscriptLine { Id = "l1", T = 1.5, Speaker = "them", Src = lineText, Dst = translated, Voice = 1 });
                x.Title = title;
                x.Renamed = true;
            });
            Store.End(s.StartedAt.AddMinutes(5));
            return Store.Snapshot(s.Id)!;
        }

        public void Dispose()
        {
            Engine.Dispose();
            try { Directory.Delete(Root, true); } catch { }
        }
    }

    [Fact]
    public void SyncSettings_Validate_EnforcesRequiredFields()
    {
        var cfg = new SyncSettings { ServerUrl = "not-a-url", Username = "a@b.com" };
        Assert.Equal(SyncValidationError.InvalidServerUrl, cfg.Validate("pwd", null).Error);

        cfg.ServerUrl = "https://dav.jianguoyun.com/dav/";
        cfg.Username = "";
        Assert.Equal(SyncValidationError.MissingUsername, cfg.Validate("pwd", null).Error);

        cfg.Username = "a@b.com";
        Assert.Equal(SyncValidationError.MissingPassword, cfg.Validate("", null).Error);

        cfg.EncryptEnabled = true;
        Assert.Equal(SyncValidationError.MissingPassphrase, cfg.Validate("pwd", "").Error);

        Assert.True(cfg.Validate("pwd", "my-secret").Ok);
    }

    [Fact]
    public async Task MovingBackToGlobalSurvivesTheOriginalIdsDeletionAcrossSyncs()
    {
        var remote = new InMemorySyncTransport();
        using var first = new DeviceFixture(remote);
        using var second = new DeviceFixture(remote);
        var project = first.Store.CreateGroup("Synthetic round trip");
        var original = new GlossaryTerm { Text = "Round trip", Misheard = ["roundtrip"], Note = "Original note" };
        Assert.Equal(GlossaryWriteResult.Saved, first.Glossary.SaveIn(null, original));
        Assert.True((await first.Engine.SyncNowAsync()).Ok);
        Assert.True((await second.Engine.SyncNowAsync()).Ok);
        Assert.Equal(original.Id, Assert.Single(second.Glossary.Terms).Id);

        Assert.Equal((GlossaryWriteResult.Saved, original.Id), first.Glossary.MoveTerm(original.Id, null, project.Id));
        Assert.True((await first.Engine.SyncNowAsync()).Ok);
        Assert.True((await second.Engine.SyncNowAsync()).Ok);
        Assert.Empty(first.Glossary.Terms);
        Assert.Empty(second.Glossary.Terms);
        var projectTerm = Assert.Single(first.Glossary.TermsIn(project.Id));
        Assert.Equal(original.Id, projectTerm.Id);

        var (result, targetId) = first.Glossary.MoveTerm(projectTerm.Id, project.Id, null);
        Assert.Equal(GlossaryWriteResult.Saved, result);
        for (var i = 0; i < 2; i++)
        {
            Assert.True((await first.Engine.SyncNowAsync()).Ok);
            Assert.True((await second.Engine.SyncNowAsync()).Ok);
        }
        var restored = Assert.Single(first.Glossary.Terms);
        Assert.NotEqual(original.Id, restored.Id);
        Assert.Equal(targetId, restored.Id);
        Assert.Equal((restored.Id, original.Text, original.Note),
            Assert.Single(second.Glossary.Terms.Select(t => (t.Id, t.Text, t.Note))));
        Assert.Equal(original.Misheard, Assert.Single(second.Glossary.Terms).Misheard);
        Assert.Empty(first.Glossary.TermsIn(project.Id));
        var payload = System.Text.Json.JsonSerializer.Deserialize<SyncGlossaryPayload>(
            SyncCodec.Decode(remote.RawFile("meta/glossary.dat")!, null), Json.Options)!;
        Assert.Contains(original.Id, payload.DeletedIds.Keys);
        Assert.Equal(restored.Id, Assert.Single(payload.Terms).Id);
    }

    [Fact]
    public async Task MoveToProjectDuringRemoteReadDoesNotRestoreOrUploadProjectTerms()
    {
        var remote = new InMemorySyncTransport();
        using var first = new DeviceFixture(remote);
        using var second = new DeviceFixture(remote);
        var project = first.Store.CreateGroup("Synthetic project");
        var term = new GlossaryTerm { Text = "Moving term" };
        var projectTerm = new GlossaryTerm { Text = term.Text, Note = "Project-only note" };
        Assert.Equal(GlossaryWriteResult.Saved, first.Glossary.SaveIn(null, term));
        Assert.Equal(GlossaryWriteResult.Saved, first.Glossary.SaveIn(project.Id, projectTerm));
        Assert.True((await first.Engine.SyncNowAsync()).Ok);
        Assert.True((await second.Engine.SyncNowAsync()).Ok);
        Assert.Equal(term.Id, Assert.Single(second.Glossary.Terms).Id);
        second.Glossary.Save(new() { Text = "Remote addition" });
        Assert.True((await second.Engine.SyncNowAsync()).Ok);

        var waiting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        remote.BeforeNextGlossaryGet = () => { waiting.SetResult(); return resume.Task; };
        var syncing = first.Engine.SyncNowAsync();
        try
        {
            await waiting.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal((GlossaryWriteResult.Saved, projectTerm.Id), first.Glossary.MoveTerm(term.Id, null, project.Id, confirmedTarget: projectTerm));
        }
        finally { resume.TrySetResult(); }
        Assert.True((await syncing).Ok);
        Assert.True((await second.Engine.SyncNowAsync()).Ok);
        Assert.True((await first.Engine.SyncNowAsync()).Ok);
        Assert.All(new[] { first, second }, device => Assert.Equal("Remote addition", Assert.Single(device.Glossary.Terms).Text));
        Assert.Equal(projectTerm.Id, Assert.Single(first.Glossary.TermsIn(project.Id)).Id);
        Assert.Empty(second.Glossary.TermsIn(project.Id));
        var payload = System.Text.Json.JsonSerializer.Deserialize<SyncGlossaryPayload>(
            SyncCodec.Decode(remote.RawFile("meta/glossary.dat")!, null), Json.Options)!;
        Assert.Contains(term.Id, payload.DeletedIds.Keys);
        Assert.Equal("Remote addition", Assert.Single(payload.Terms).Text);
    }

    [Fact]
    public async Task TwoDevices_SyncMeetingsDeletionMetadataAndSkipLiveSession()
    {
        var remote = new InMemorySyncTransport();
        using var win = new DeviceFixture(remote);
        using var android = new DeviceFixture(remote);

        // Windows creates 2 completed meetings + 1 live meeting (must NOT sync while live).
        var m1 = win.AddCompletedMeeting("项目周会", "今天讨论同步方案", "Discussing sync design today");
        var m2 = win.AddCompletedMeeting("临时沟通", "确认发布时间");
        var live = win.Store.Begin();
        win.Store.Mutate(live.Id, s => s.Lines.Add(new TranscriptLine { Id = "live1", T = 1, Src = "正在录音中" }));

        win.Glossary.Save(new GlossaryTerm { Id = "t-win", Text = "会译", Misheard = ["会议"], Translations = new() { ["en"] = "HuiYi" } });
        win.Templates.Add(new NoteTemplate { Id = "tpl-win", Name = "研发评审", Focus = "关注风险" });
        var grpWin = win.Store.CreateGroup("核心项目", m1.Id);

        var r1 = await win.Engine.SyncNowAsync();
        Assert.True(r1.Ok);
        Assert.Equal(2, r1.Summary!.UploadedSessions);

        // Android syncs -> receives the 2 completed meetings (not live), glossary, template, and group.
        var r2 = await android.Engine.SyncNowAsync();
        Assert.True(r2.Ok);
        Assert.Equal(2, r2.Summary!.DownloadedSessions);
        Assert.NotNull(android.Store.Get(m1.Id));
        Assert.NotNull(android.Store.Get(m2.Id));
        Assert.Null(android.Store.Get(live.Id));
        Assert.Equal(grpWin.Id, android.Store.GroupOf(m1.Id));
        Assert.Contains(android.Glossary.Terms, t => t.Id == "t-win" && t.Text == "会译");
        Assert.Contains(android.Templates, t => t.Id == "tpl-win");

        // Second sync with no changes hits 304 fast path (0 PUTs).
        var putsBefore = remote.PutCount;
        var rIdle = await android.Engine.SyncNowAsync();
        Assert.True(rIdle.Ok);
        Assert.True(rIdle.Summary!.SkippedNotModified);
        Assert.Equal(putsBefore, remote.PutCount);

        // Android edits m1, deletes m2, adds its own glossary term & template; Windows also adds its own term.
        android.Store.SetVoiceName(m1.Id, 1, "陈毫");
        android.Store.Delete(m2.Id);
        android.Glossary.Save(new GlossaryTerm { Id = "t-and", Text = "坚果云", Misheard = ["建国云"] });
        android.Templates.Add(new NoteTemplate { Id = "tpl-and", Name = "手机速记", Focus = "精简要点" });
        win.Glossary.Save(new GlossaryTerm { Id = "t-win2", Text = "Whisper", Misheard = ["维斯帕"] });

        var r3 = await android.Engine.SyncNowAsync();
        Assert.True(r3.Ok);
        Assert.Equal(1, r3.Summary!.UploadedSessions);
        Assert.Equal(1, r3.Summary!.DeletedSessions);

        // Windows syncs -> m1 gets voice name, m2 is deleted, and BOTH devices' glossary terms & templates survive!
        var r4 = await win.Engine.SyncNowAsync();
        Assert.True(r4.Ok);
        Assert.Null(win.Store.Get(m2.Id));
        Assert.Equal("陈毫", win.Store.Get(m1.Id)!.VoiceNames!["1"]);
        Assert.Contains(win.Glossary.Terms, t => t.Text == "会译");
        Assert.Contains(win.Glossary.Terms, t => t.Text == "坚果云");
        Assert.Contains(win.Glossary.Terms, t => t.Text == "Whisper");
        Assert.Contains(win.Templates, t => t.Id == "tpl-win");
        Assert.Contains(win.Templates, t => t.Id == "tpl-and");
    }

    [Fact]
    public async Task ConcurrentSessionEdits_MergeFieldsWithoutLosingNotesOrVoiceNames()
    {
        var remote = new InMemorySyncTransport();
        using var a = new DeviceFixture(remote);
        using var b = new DeviceFixture(remote);

        var m = a.AddCompletedMeeting("会议 12月1日 09:00", "大家好，我是张三");
        Assert.True((await a.Engine.SyncNowAsync()).Ok);
        Assert.True((await b.Engine.SyncNowAsync()).Ok);

        // Device A writes AI notes; Device B renames meeting and labels speaker 1.
        a.Store.SetNotes(m.Id, new MeetingNotes { Title = "同步设计", Summary = "确定采用 WebDAV" });
        b.Store.Rename(m.Id, "最终架构评审");
        b.Store.SetVoiceName(m.Id, 1, "张三");

        Assert.True((await a.Engine.SyncNowAsync()).Ok);
        Assert.True((await b.Engine.SyncNowAsync()).Ok);
        Assert.True((await a.Engine.SyncNowAsync()).Ok);

        var finalA = a.Store.Get(m.Id)!;
        var finalB = b.Store.Get(m.Id)!;
        Assert.Equal("最终架构评审", finalA.Title);
        Assert.Equal("张三", finalA.VoiceNames!["1"]);
        Assert.Equal("确定采用 WebDAV", finalA.Notes!.Summary);
        Assert.Equal(finalA.Notes.Summary, finalB.Notes!.Summary);
    }

    [Fact]
    public async Task ManifestConflict412_AutomaticallyRetriesAndSucceeds()
    {
        var remote = new InMemorySyncTransport { InjectPreconditionFailuresOnManifestPut = 1 };
        using var dev = new DeviceFixture(remote);
        dev.AddCompletedMeeting("冲突重试测试", "测试 412 重试");

        var res = await dev.Engine.SyncNowAsync();
        Assert.True(res.Ok);
        Assert.Equal(0, remote.InjectPreconditionFailuresOnManifestPut);
        Assert.Single(remote.Paths.Where(p => p.StartsWith("sessions/")));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TodoUncheckAndTitleRename_PreservedInBothSyncOrders(bool uncheckSyncsFirst)
    {
        var remote = new InMemorySyncTransport();
        using var a = new DeviceFixture(remote);
        using var b = new DeviceFixture(remote);

        var m = a.AddCompletedMeeting("初始标题", "请发言人1周五前提交方案");
        a.Store.SetNotes(m.Id, new MeetingNotes
        {
            Summary = "初始纪要",
            UpdatedAt = DateTime.UtcNow.AddMinutes(-10),
            Todos = [new NoteItem { Text = "提交方案", Owner = "发言人1", Due = "周五" }],
        });
        a.Store.SetTodoDone(m.Id, "提交方案", "发言人1", "周五", true);
        Assert.True((await a.Engine.SyncNowAsync()).Ok);
        Assert.True((await b.Engine.SyncNowAsync()).Ok);

        // Device A unchecks the todo; Device B renames the meeting without touching the todo.
        Assert.True(a.Store.SetTodoDone(m.Id, "提交方案", "发言人1", "周五", false));
        b.Store.Rename(m.Id, "更新后的正式标题");
        b.Store.SaveNow(m.Id);

        if (uncheckSyncsFirst)
        {
            Assert.True((await a.Engine.SyncNowAsync()).Ok);
            Assert.True((await b.Engine.SyncNowAsync()).Ok);
            Assert.True((await a.Engine.SyncNowAsync()).Ok);
        }
        else
        {
            Assert.True((await b.Engine.SyncNowAsync()).Ok);
            Assert.True((await a.Engine.SyncNowAsync()).Ok);
            Assert.True((await b.Engine.SyncNowAsync()).Ok);
        }

        foreach (var store in new[] { a.Store, b.Store })
        {
            var final = store.Get(m.Id)!;
            Assert.Equal("更新后的正式标题", final.Title);
            Assert.False(final.Notes!.Todos[0].Done == true);
        }
    }

    [Fact]
    public async Task TodoUncheck_SurvivesSpeakerMergeOnOtherDevice()
    {
        var remote = new InMemorySyncTransport();
        using var a = new DeviceFixture(remote);
        using var b = new DeviceFixture(remote);

        var m = a.AddCompletedMeeting("合并发言人测试", "这是发言人一的第一句完整发言内容");
        a.Store.Mutate(m.Id, s =>
        {
            s.Lines[0].Voice = 1;
            s.Lines.Add(new TranscriptLine { Id = "l1b", Speaker = "them", Voice = 1, Src = "这是发言人一的第二句完整发言内容", T = 2 });
            s.Lines.Add(new TranscriptLine { Id = "l2a", Speaker = "them", Voice = 2, Src = "这是发言人二的第一句完整发言内容", T = 3 });
            s.Lines.Add(new TranscriptLine { Id = "l2b", Speaker = "them", Voice = 2, Src = "这是发言人二的第二句完整发言内容", T = 4 });
            s.Lines.Add(new TranscriptLine { Id = "l3a", Speaker = "them", Voice = 3, Src = "这是发言人三的第一句完整发言内容", T = 5 });
            s.Lines.Add(new TranscriptLine { Id = "l3b", Speaker = "them", Voice = 3, Src = "这是发言人三的第二句完整发言内容", T = 6 });
        });
        a.Store.SetNotes(m.Id, new MeetingNotes
        {
            Summary = "纪要",
            UpdatedAt = DateTime.UtcNow.AddMinutes(-10),
            Todos = [new NoteItem { Text = "发言人3跟进合同", Owner = "发言人3" }],
        });
        a.Store.SetTodoDone(m.Id, "发言人3跟进合同", "发言人3", null, true);
        Assert.True((await a.Engine.SyncNowAsync()).Ok);
        Assert.True((await b.Engine.SyncNowAsync()).Ok);

        // Device A unchecks the todo; Device B merges voice 2 into voice 1 (renumbering 发言人3 -> 发言人2 in notes).
        Assert.True(a.Store.SetTodoDone(m.Id, "发言人3跟进合同", "发言人3", null, false));
        b.Store.Mutate(m.Id, s => SpeakerLabels.MergeVoice(s, from: 2, into: 1));
        b.Store.SaveNow(m.Id);
        Assert.Equal("发言人2", b.Store.Get(m.Id)!.Notes!.Todos[0].Owner);

        Assert.True((await b.Engine.SyncNowAsync()).Ok);
        Assert.True((await a.Engine.SyncNowAsync()).Ok);
        Assert.True((await b.Engine.SyncNowAsync()).Ok);

        Assert.False(a.Store.Get(m.Id)!.Notes!.Todos[0].Done == true);
        Assert.False(b.Store.Get(m.Id)!.Notes!.Todos[0].Done == true);
    }

    [Fact]
    public async Task RegeneratedNotes_DoNotInheritStaleTodoCheckmarks()
    {
        var remote = new InMemorySyncTransport();
        using var a = new DeviceFixture(remote);
        using var b = new DeviceFixture(remote);

        var m = a.AddCompletedMeeting("重生成纪要测试", "原句");
        a.Store.SetNotes(m.Id, new MeetingNotes
        {
            Summary = "旧纪要",
            UpdatedAt = DateTime.UtcNow.AddMinutes(-20),
            Todos = [new NoteItem { Text = "发送会议纪要", Owner = "张三" }],
        });
        a.Store.SetTodoDone(m.Id, "发送会议纪要", "张三", null, true);
        Assert.True((await a.Engine.SyncNowAsync()).Ok);
        Assert.True((await b.Engine.SyncNowAsync()).Ok);

        // Device A regenerates notes (newer UpdatedAt, fresh todo IDs, unchecked); Device B renames title.
        a.Store.SetNotes(m.Id, new MeetingNotes
        {
            Summary = "全新纪要",
            UpdatedAt = DateTime.UtcNow.AddSeconds(5),
            Todos = [new NoteItem { Text = "发送会议纪要", Owner = "张三" }],
        });
        a.Store.SaveNow(m.Id);
        b.Store.Rename(m.Id, "新标题");
        b.Store.SaveNow(m.Id);

        Assert.True((await b.Engine.SyncNowAsync()).Ok);
        Assert.True((await a.Engine.SyncNowAsync()).Ok);
        Assert.True((await b.Engine.SyncNowAsync()).Ok);

        var final = a.Store.Get(m.Id)!;
        Assert.Equal("新标题", final.Title);
        Assert.Equal("全新纪要", final.Notes!.Summary);
        Assert.False(final.Notes.Todos[0].Done == true);
    }

    [Fact]
    public async Task EndToEndEncryption_HidesPlaintextAndRejectsMissingOrWrongPassphrase()
    {
        var remote = new InMemorySyncTransport();
        using var devA = new DeviceFixture(remote, encrypt: true, passphrase: "strong-passphrase-2026");
        var secretPhrase = "机密商业谈判内容XYZ987";
        var m = devA.AddCompletedMeeting("保密会议", secretPhrase);

        var push = await devA.Engine.SyncNowAsync();
        Assert.True(push.Ok);

        // Verify remote payload is encrypted (starts with HYE1 and contains no plaintext).
        var sessionPath = remote.Paths.Single(p => p.StartsWith("sessions/"));
        var rawBytes = remote.RawFile(sessionPath)!;
        Assert.True(SyncCodec.IsEncrypted(rawBytes));
        Assert.DoesNotContain(secretPhrase, Encoding.UTF8.GetString(rawBytes));

        // Device B without encryption enabled -> blocked with PassphraseRequired, remote intact.
        using var devNoPass = new DeviceFixture(remote, encrypt: false, passphrase: null);
        var failNoPass = await devNoPass.Engine.SyncNowAsync();
        Assert.False(failNoPass.Ok);
        Assert.Equal(SyncFailure.PassphraseRequired, failNoPass.Failure);

        // Device B with wrong passphrase -> blocked with WrongPassphrase.
        using var devWrong = new DeviceFixture(remote, encrypt: true, passphrase: "wrong-password");
        var failWrong = await devWrong.Engine.SyncNowAsync();
        Assert.False(failWrong.Ok);
        Assert.Equal(SyncFailure.WrongPassphrase, failWrong.Failure);

        // Device B with right passphrase -> decrypts cleanly.
        using var devOk = new DeviceFixture(remote, encrypt: true, passphrase: "strong-passphrase-2026");
        var pull = await devOk.Engine.SyncNowAsync();
        Assert.True(pull.Ok);
        var restored = devOk.Store.Get(m.Id);
        Assert.NotNull(restored);
        Assert.Equal(secretPhrase, restored!.Lines[0].Src);
    }

    private sealed class StubHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            return Task.FromResult(responder(request));
        }
    }

    [Fact]
    public async Task WebDavTransport_HandlesUnquotedNutstoreETagAnd304And412()
    {
        const string rawEtag = "_XGxTLkM6tfDYAVAUez-IQ";
        var handler = new StubHttpHandler(req =>
        {
            if (req.Method.Method == "MKCOL")
                return new HttpResponseMessage(HttpStatusCode.Created);

            if (req.Method == HttpMethod.Get)
            {
                if (req.Headers.TryGetValues("If-None-Match", out var inm) && inm.FirstOrDefault() == rawEtag)
                    return new HttpResponseMessage(HttpStatusCode.NotModified);

                var ok = new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent("hello"u8.ToArray()),
                };
                ok.Headers.TryAddWithoutValidation("ETag", rawEtag);
                return ok;
            }

            if (req.Method == HttpMethod.Put)
            {
                if (req.Headers.TryGetValues("If-Match", out var im) && im.FirstOrDefault() != rawEtag)
                    return new HttpResponseMessage(HttpStatusCode.PreconditionFailed);
                return new HttpResponseMessage(HttpStatusCode.Created);
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        using var dav = new WebDavTransport("https://dav.jianguoyun.com/dav/", "HuiYiSync", "u@test.com", "pw", handler);
        var first = await dav.GetAsync("manifest.dat");
        Assert.Equal(SyncBlobStatus.Ok, first.Status);
        Assert.Equal(rawEtag, first.ETag);

        var second = await dav.GetAsync("manifest.dat", first.ETag);
        Assert.Equal(SyncBlobStatus.NotModified, second.Status);

        var conflict = await dav.PutAsync("manifest.dat", "x"u8.ToArray(), "application/octet-stream", "wrong-etag");
        Assert.Equal(SyncPutStatus.PreconditionFailed, conflict.Status);

        var goodPut = await dav.PutAsync("manifest.dat", "x"u8.ToArray(), "application/octet-stream", rawEtag);
        Assert.Equal(SyncPutStatus.Ok, goodPut.Status);
    }

    [Fact]
    public void SyncPresets_InfersRegionForAliyunTencentR2AndAws()
    {
        Assert.Equal("cn-hangzhou", SyncPresets.InferRegion(SyncPresets.AliyunOssId, "https://oss-cn-hangzhou.aliyuncs.com"));
        Assert.Equal("ap-shanghai", SyncPresets.InferRegion(SyncPresets.TencentCosId, "https://cos.ap-shanghai.myqcloud.com"));
        Assert.Equal("auto", SyncPresets.InferRegion(SyncPresets.CloudflareR2Id, "https://abc123.r2.cloudflarestorage.com"));
        Assert.Equal("ap-northeast-1", SyncPresets.InferRegion(SyncPresets.GenericS3Id, "https://s3.ap-northeast-1.amazonaws.com"));

        var s3Cfg = new SyncSettings
        {
            Preset = SyncPresets.AliyunOssId,
            ServerUrl = "https://oss-cn-shanghai.aliyuncs.com",
            Username = "LTAI5tTest",
            Bucket = "",
        };
        Assert.Equal(SyncValidationError.MissingBucket, s3Cfg.Validate("secret", null).Error);
        s3Cfg.Bucket = "my-huiyi-bucket";
        Assert.True(s3Cfg.Validate("secret", null).Ok);
        Assert.Equal("cn-shanghai", s3Cfg.EffectiveRegion());
    }

    [Fact]
    public async Task S3Transport_VirtualHostedForAliyunAndTencent_AndPathStyleForR2AndMinio()
    {
        // 1. Aliyun OSS: virtual-hosted-style + SigV4 Authorization header
        var ossHandler = new StubHttpHandler(req =>
        {
            Assert.Equal("my-bucket.oss-cn-hangzhou.aliyuncs.com", req.RequestUri!.Host);
            Assert.True(req.Headers.TryGetValues("Authorization", out var auth));
            var authVal = auth.Single();
            Assert.StartsWith("AWS4-HMAC-SHA256 Credential=AK_OSS/20261201/cn-hangzhou/s3/aws4_request, SignedHeaders=host;x-amz-content-sha256;x-amz-date, Signature=", authVal);
            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        using var oss = new S3Transport("https://oss-cn-hangzhou.aliyuncs.com", "my-bucket", "cn-hangzhou", "HuiYiSync", "AK_OSS", "SK_OSS", pathStyle: false, handler: ossHandler);
        var fixedNow = new DateTime(2026, 12, 1, 7, 30, 0, DateTimeKind.Utc);
        using var signedReq = oss.CreateSignedRequest(HttpMethod.Get, "HuiYiSync/manifest.dat", null, null, null, fixedNow);
        Assert.Equal("https://my-bucket.oss-cn-hangzhou.aliyuncs.com/HuiYiSync/manifest.dat", signedReq.RequestUri!.ToString());
        Assert.Contains("Credential=AK_OSS/20261201/cn-hangzhou/s3/aws4_request", signedReq.Headers.GetValues("Authorization").Single());

        // Avoid double bucket prefix if user pasted bucket-prefixed endpoint
        using var ossPre = new S3Transport("https://my-bucket.oss-cn-hangzhou.aliyuncs.com", "my-bucket", "cn-hangzhou", "HuiYiSync", "AK_OSS", "SK_OSS", pathStyle: false);
        Assert.Equal("https://my-bucket.oss-cn-hangzhou.aliyuncs.com/HuiYiSync/manifest.dat", ossPre.BuildTarget("HuiYiSync/manifest.dat").RequestUri.ToString());

        // 2. Tencent COS: virtual-hosted-style with Bucket-APPID
        using var cos = new S3Transport("https://cos.ap-shanghai.myqcloud.com", "huiyi-1250000000", "ap-shanghai", "HuiYiSync", "AKID_COS", "SK_COS", pathStyle: false);
        Assert.Equal("https://huiyi-1250000000.cos.ap-shanghai.myqcloud.com/HuiYiSync/manifest.dat", cos.BuildTarget("HuiYiSync/manifest.dat").RequestUri.ToString());

        // 3. Cloudflare R2 & local MinIO IP: path-style + 304 / 412 / 404 handling
        const string s3Etag = "\"etag-r2-001\"";
        var r2Handler = new StubHttpHandler(req =>
        {
            if (req.Method == HttpMethod.Head)
            {
                Assert.Equal("/my-r2-bucket", req.RequestUri!.AbsolutePath);
                return new HttpResponseMessage(HttpStatusCode.OK);
            }
            if (req.Method == HttpMethod.Get)
            {
                Assert.Equal("/my-r2-bucket/HuiYiSync/manifest.dat", req.RequestUri!.AbsolutePath);
                if (req.Headers.TryGetValues("If-None-Match", out var inm) && inm.FirstOrDefault() == s3Etag)
                    return new HttpResponseMessage(HttpStatusCode.NotModified);
                var ok = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent("ok"u8.ToArray()) };
                ok.Headers.TryAddWithoutValidation("ETag", s3Etag);
                return ok;
            }
            if (req.Method == HttpMethod.Put)
            {
                if (req.Headers.TryGetValues("If-Match", out var im) && im.FirstOrDefault() != s3Etag)
                    return new HttpResponseMessage(HttpStatusCode.PreconditionFailed);
                var created = new HttpResponseMessage(HttpStatusCode.OK);
                created.Headers.TryAddWithoutValidation("ETag", s3Etag);
                return created;
            }
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        });
        using var r2 = new S3Transport("https://acc123.r2.cloudflarestorage.com", "my-r2-bucket", "auto", "HuiYiSync", "AK_R2", "SK_R2", pathStyle: true, handler: r2Handler);
        Assert.True((await r2.TestConnectionAsync()).Ok);
        var g1 = await r2.GetAsync("manifest.dat");
        Assert.Equal(SyncBlobStatus.Ok, g1.Status);
        Assert.Equal(s3Etag, g1.ETag);
        Assert.Equal(SyncBlobStatus.NotModified, (await r2.GetAsync("manifest.dat", s3Etag)).Status);
        Assert.Equal(SyncPutStatus.PreconditionFailed, (await r2.PutAsync("manifest.dat", "x"u8.ToArray(), "application/octet-stream", "\"wrong\"")).Status);
        Assert.Equal(SyncPutStatus.Ok, (await r2.PutAsync("manifest.dat", "x"u8.ToArray(), "application/octet-stream", s3Etag)).Status);
    }
}
