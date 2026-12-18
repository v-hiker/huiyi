using Avalonia.Threading;
using HuiYi.Cli;

namespace HuiYi.Mac;

/// What the `huiyi` command-line tool can ask of the running app: the model offers ICliApp and hosts the channel.
public sealed partial class MacAppModel : ICliApp
{
    Task<bool> ICliApp.StartListening(string? resumeSessionId) => StartListening(resumeSessionId);

    private CliServer? cliServer;

    /// Raised on the UI thread just before meetings are deleted, so windows can let go of their audio players.
    public event Action<IReadOnlyList<string>>? MeetingsDeleting;

    /// Raised on the UI thread after a delete, so windows can refresh their lists.
    public event Action? MeetingsDeleted;

    /// Starts accepting the tool's connections (the channel is named after the data folder). Calling it again does nothing.
    public void StartCli()
    {
        if (cliServer != null) return;
        cliServer = new CliServer(this, Paths.Roaming);
        cliServer.Start();
    }

    /// Stops the channel without holding up the UI thread: a connection may be waiting inside `Ui(...)` for this very
    /// thread, so waiting for the disposal here could deadlock. It runs on the pool, fire and forget (the process is
    /// about to exit, which closes the pipes anyway), and its errors are only logged.
    public void StopCli()
    {
        var server = cliServer;
        cliServer = null;
        if (server == null) return;
        _ = Task.Run(async () =>
        {
            try { await server.DisposeAsync(); }
            catch (Exception e) { Log.Debug($"cli: stop failed ({e.GetType().Name})"); }
        });
    }

    string ICliApp.Version => App.Updates.Version;

    string? ICliApp.LiveId => Store.LiveId;

    async Task<T> ICliApp.Ui<T>(Func<Task<T>> work)
    {
        if (Volatile.Read(ref shutDown) != 0) throw new OperationCanceledException();
        if (Dispatcher.UIThread.CheckAccess()) return await work();
        try { return await Dispatcher.UIThread.InvokeAsync(work); }
        catch (TaskCanceledException) { throw new OperationCanceledException(); }
    }

    Task ICliApp.StopListening()
    {
        StopListening();
        return Task.CompletedTask;
    }

    async Task<string> ICliApp.ImportMedia(string fileOrUrl, bool keepAudio, IProgress<double> progress, CancellationToken ct) =>
        await ImportMedia(fileOrUrl, IsLink(fileOrUrl), keepAudio, null, progress, ct);

    Task<Session> ICliApp.Transcribe(string file, IProgress<double> progress, CancellationToken ct) =>
        TranscribeFile(file, progress, ct);

    Task ICliApp.DeleteMeetings(IReadOnlyList<string> ids)
    {
        try
        {
            DeleteSessions(ids);
            return Task.CompletedTask;
        }
        catch (InvalidOperationException) { throw; }
        catch (Exception e)
        {
            // System messages may be localized or name private paths: the tool gets a fixed English one.
            Log.Debug($"cli: delete failed ({e.GetType().Name})");
            throw new InvalidOperationException("could not delete the meeting(s)");
        }
    }

    /// Deletes meetings with their recordings: windows are told first so they let go of audio players, then to refresh.
    /// The meeting being recorded is refused. Runs on the UI thread. Throws if a meeting is missing or can't be removed.
    public void DeleteSessions(IReadOnlyList<string> ids)
    {
        if (ids.Any(id => id == Store.LiveId)) throw new InvalidOperationException("the live meeting cannot be deleted");
        MeetingsDeleting?.Invoke(ids);
        try
        {
            foreach (var id in ids) Store.Delete(id);
        }
        finally { MeetingsDeleted?.Invoke(); }
    }

    /// A http(s) address rather than a file path.
    private static bool IsLink(string text) =>
        Uri.TryCreate(text, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);
}
