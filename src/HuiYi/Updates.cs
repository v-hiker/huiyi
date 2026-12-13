using HuiYi.Localization;
using System.Net.Http;
using System.Text.Json;
using Velopack;
using Velopack.Logging;
using Velopack.Sources;

namespace HuiYi.App;

/// New versions come from the GitHub repository's releases. Checked a little after start and every
/// six hours; nothing is downloaded until the user says 立即更新 in the 发现新版本 box. Only an
/// installed copy (Setup.exe or the portable zip on Windows, the app from the dmg on a Mac) updates
/// itself: a dev build just says so. Shared by the Windows and Mac apps.
public sealed class Updates
{
    public const string Repo = "https://github.com/v-hiker/huiyi";
    private const string RepoSlug = "v-hiker/huiyi";

    private readonly UpdateManager? manager;
    private UpdateInfo? available;
    private UpdateInfo? ready;
    private bool checking;

    public event Action? Changed;

    public Updates()
    {
        // HUIYI_UPDATE_FEED=<folder> (developers): a local folder of packed releases instead of GitHub,
        // to try an update end to end before publishing.
        try
        {
            IUpdateSource source = Environment.GetEnvironmentVariable("HUIYI_UPDATE_FEED") is { Length: > 0 } feed
                ? new SimpleFileSource(new System.IO.DirectoryInfo(feed))
                : new FallbackUpdateSource(Repo);
            manager = new UpdateManager(source);
        }
        catch (Exception e) { Log.Debug($"updates: unavailable {e.Message}"); }
    }

    private sealed class FallbackUpdateSource(string repoUrl) : IUpdateSource
    {
        private readonly string baseRepo = repoUrl.TrimEnd('/');
        private readonly SimpleWebSource latestWeb = new($"{repoUrl.TrimEnd('/')}/releases/latest/download/");
        private readonly GithubSource github = new(repoUrl, null, false);

        public async Task<VelopackAssetFeed> GetReleaseFeed(
            IVelopackLogger logger,
            string? appId,
            string channel,
            Guid? stagingId = null,
            VelopackAsset? latestLocalRelease = null)
        {
            try
            {
                return await latestWeb.GetReleaseFeed(logger, appId, channel, stagingId, latestLocalRelease).ConfigureAwait(false);
            }
            catch (Exception e)
            {
                Log.Debug($"updates: direct feed fallback ({e.Message})");
                return await github.GetReleaseFeed(logger, appId, channel, stagingId, latestLocalRelease).ConfigureAwait(false);
            }
        }

        public async Task DownloadReleaseEntry(
            IVelopackLogger logger,
            VelopackAsset releaseEntry,
            string localFile,
            Action<int> progress,
            CancellationToken cancelToken)
        {
            var tagSource = new SimpleWebSource($"{baseRepo}/releases/download/{releaseEntry.Version}/");
            try
            {
                await tagSource.DownloadReleaseEntry(logger, releaseEntry, localFile, progress, cancelToken).ConfigureAwait(false);
                return;
            }
            catch (Exception e) when (!cancelToken.IsCancellationRequested)
            {
                Log.Debug($"updates: tag download fallback ({e.Message})");
            }

            try
            {
                await latestWeb.DownloadReleaseEntry(logger, releaseEntry, localFile, progress, cancelToken).ConfigureAwait(false);
            }
            catch (Exception e) when (!cancelToken.IsCancellationRequested)
            {
                Log.Debug($"updates: latest download fallback ({e.Message})");
                await github.DownloadReleaseEntry(logger, releaseEntry, localFile, progress, cancelToken).ConfigureAwait(false);
            }
        }
    }

    public bool Installed => manager?.IsInstalled == true;

    public string Version => manager?.CurrentVersion?.ToString()
                             ?? typeof(Updates).Assembly.GetName().Version?.ToString(3) ?? "?";

    /// A newer version on GitHub, found by the last check (not downloaded yet, perhaps).
    public string? AvailableVersion => available?.TargetFullRelease.Version.ToString();

    /// Downloaded and waiting to be applied.
    public string? ReadyVersion => ready?.TargetFullRelease.Version.ToString();

    internal VelopackAsset? ReadyAsset => ready?.TargetFullRelease;

    private Func<string> status = () => "";
    public string Status => status();
    private void SetStatus(Func<string> message) => status = L.Capture(message);

    /// Asks GitHub whether there is a newer version. Downloads nothing. True when there is one.
    public async Task<bool> Check()
    {
        if (manager == null || !Installed)
        {
            SetStatus(() => L.T("当前不是安装版（开发版），不能自动更新"));
            Changed?.Invoke();
            return false;
        }
        if (checking) return available != null;
        checking = true;
        SetStatus(() => L.T("正在检查更新…"));
        Changed?.Invoke();
        try
        {
            var info = await manager.CheckForUpdatesAsync();
            available = info ?? available;
            SetStatus(() => info != null ? L.F("发现新版本 {0}", AvailableVersion) : available != null ? L.F("发现新版本 {0}", AvailableVersion) : L.T("已是最新版本"));
            if (info != null) Log.Debug($"updates: {AvailableVersion} available");
            return available != null;
        }
        catch (Exception e)
        {
            Log.Debug($"updates: check failed {e.Message}");
            SetStatus(() => L.T("检查更新失败，请检查网络后再试"));
            return false;
        }
        finally
        {
            checking = false;
            Changed?.Invoke();
        }
    }

    /// Downloads the available version, reporting 0–100. True when it's ready to apply.
    public async Task<bool> Download(Action<int> progress)
    {
        if (manager == null || available == null) return false;
        if (ready?.TargetFullRelease.Version == available.TargetFullRelease.Version) return true;
        try
        {
            var shown = -1;
            await manager.DownloadUpdatesAsync(available, percent =>
            {
                // Velopack reports often; pass on only whole-percent moves.
                if (percent == shown) return;
                shown = percent;
                progress(percent);
            });
            ready = available;
            SetStatus(() => L.F("新版本 {0} 已下载", ReadyVersion));
            Log.Debug($"updates: {ReadyVersion} downloaded");
            return true;
        }
        catch (Exception e)
        {
            Log.Debug($"updates: download failed ({e.GetType().Name}) {e.Message}");
            SetStatus(() => e is UnauthorizedAccessException
                ? L.T("下载失败：当前目录没有写入权限")
                : L.T("下载失败，请检查网络后再试"));
            return false;
        }
        finally
        {
            Changed?.Invoke();
        }
    }

    /// What's new in the available version, as short lines: from the package's notes (written by the
    /// release workflow), else from the GitHub release page.
    public async Task<List<string>> Notes()
    {
        if (available == null) return [];
        var lines = Bullets(available.TargetFullRelease.NotesMarkdown);
        if (lines.Count > 0) return lines;
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("HuiYi-Updater");
            string? json = null;
            foreach (var tag in new[] { $"{AvailableVersion}", $"v{AvailableVersion}" })
            {
                try
                {
                    json = await http.GetStringAsync($"https://api.github.com/repos/{RepoSlug}/releases/tags/{tag}");
                    break;
                }
                catch { }
            }
            if (string.IsNullOrWhiteSpace(json)) return [];
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.TryGetProperty("body", out var body) ? Bullets(body.GetString()) : [];
        }
        catch (Exception e)
        {
            Log.Debug($"updates: notes unavailable {e.Message}");
            return [];
        }
    }

    /// The "- …" lines of the notes, leaving out the download section and what follows "---" (the
    /// release page's full commit list); the links at a line's end go, other links keep their text.
    internal static List<string> Bullets(string? markdown)
    {
        var outp = new List<string>();
        if (string.IsNullOrWhiteSpace(markdown)) return outp;
        var section = "";
        foreach (var raw in markdown.Split('\n'))
        {
            var line = raw.Trim();
            if (line == "---") break;
            if (line.StartsWith("#")) section = line.TrimStart('#').Trim();
            else if (line.StartsWith("- ") && section != "下载")
            {
                var text = System.Text.RegularExpressions.Regex.Replace(line[2..],
                    @"\s*\[[^\]]+\]\([^)]+\)(\s*·\s*\[[^\]]+\]\([^)]+\))*\s*$", "");
                text = System.Text.RegularExpressions.Regex.Replace(text, @"\[([^\]]+)\]\([^)]+\)", "$1");
                outp.Add(text.Replace("**", ""));
            }
        }
        return outp;
    }

    /// Applies the downloaded version and starts it. The caller has already stopped the meeting.
    public void ApplyAndRestart()
    {
        if (manager == null || ready == null) return;
        manager.ApplyUpdatesAndRestart(ready.TargetFullRelease);
    }

    /// On quit: apply a version the user already downloaded, once we have exited.
    public void ApplyOnExit()
    {
        if (manager == null || ready == null) return;
        try { manager.WaitExitThenApplyUpdates(ready.TargetFullRelease, silent: true, restart: false); }
        catch (Exception e) { Log.Debug($"updates: apply on exit failed {e.Message}"); }
    }
}
