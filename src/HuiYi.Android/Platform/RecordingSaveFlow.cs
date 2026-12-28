using Android.App;
using Android.Content;
using Android.Provider;
using Android.Webkit;
using Android.Widget;
using AndroidX.Activity.Result;
using AndroidX.Activity.Result.Contract;
using Google.Android.Material.Dialog;
using Google.Android.Material.ProgressIndicator;
using HuiYi.Localization;
using AlertDialog = AndroidX.AppCompat.App.AlertDialog;
using Uri = Android.Net.Uri;

namespace HuiYi.App.Platform;

/// Saves copies of a meeting's local recordings through the system "save as" picker (the Storage Access
/// Framework's create-document screen): one picker per file in turn, each followed by a streamed copy, so
/// a recording of any length is never read into memory. Used by 「另存录音…」 and by deleting a meeting with
/// 「另存录音并删除会议」, which deletes only once every copy has finished: a cancelled picker or a failed
/// copy reports false, and the caller keeps the meeting and its audio.
internal sealed class RecordingSaveFlow
{
    private readonly ActivityResultLauncher launcher;
    private readonly Func<Activity?> host;
    private Run? run;

    /// One save in progress: the recordings still to go, the names offered for them, and who to tell.
    private sealed class Run(IReadOnlyList<string> sources, DateTime startedAt, string title, bool beforeDelete, Action<bool> done)
    {
        public IReadOnlyList<string> Sources { get; } = sources;
        public DateTime StartedAt { get; } = startedAt;
        public string Title { get; } = title;
        public bool BeforeDelete { get; } = beforeDelete;
        public Action<bool> Done { get; } = done;
        public int Next { get; set; }
    }

    /// Registers the picker with `caller` (an activity or fragment): call it while the caller is being
    /// created, as Android requires. `host` gives the activity to show progress and errors over.
    public RecordingSaveFlow(IActivityResultCaller caller, Func<Activity?> host)
    {
        this.host = host;
        launcher = caller.RegisterForActivityResult(new ActivityResultContracts.StartActivityForResult(), new Callback(this));
    }

    /// A save is under way (a picker is open or a copy is running).
    public bool Busy => run != null;

    /// Saves each of `sources` in turn; `done(true)` once all are copied, `done(false)` when the user
    /// cancels a picker or a copy fails (copies already finished stay where the user put them).
    /// `beforeDelete` words the failure message for the delete flow: nothing was deleted.
    public void Save(IReadOnlyList<string> sources, DateTime startedAt, string title, bool beforeDelete, Action<bool> done)
    {
        if (run != null || sources.Count == 0) return;
        run = new Run(sources, startedAt, title, beforeDelete, done);
        LaunchNext();
    }

    /// The type the picker is told. Android's own map comes first (e.g. audio/x-wav): a provider that does
    /// not tie the type to the extension renames a duplicate as "name.wav (1)" instead of "name (1).wav".
    private static string MimeFor(string source)
    {
        var extension = Path.GetExtension(source).TrimStart('.').ToLowerInvariant();
        if (MimeTypeMap.Singleton?.GetMimeTypeFromExtension(extension) is { Length: > 0 } known) return known;
        return extension switch
        {
            "wav" => "audio/wav",
            "m4a" => "audio/mp4",
            "opus" => "audio/ogg",
            _ => "application/octet-stream",
        };
    }

    private void LaunchNext()
    {
        if (run is not { } current) return;
        if (current.Next >= current.Sources.Count)
        {
            Finish(true);
            return;
        }
        var source = current.Sources[current.Next];
        var activity = host();
        if (activity == null || activity.IsFinishing || activity.IsDestroyed)
        {
            Finish(false);
            return;
        }
        if (current.Sources.Count > 1)
        {
            var step = L.F("另存录音（{0}/{1}）", current.Next + 1, current.Sources.Count);
            Toast.MakeText(activity, step, ToastLength.Short)?.Show();
        }
        var intent = new Intent(Intent.ActionCreateDocument);
        intent.AddCategory(Intent.CategoryOpenable);
        intent.SetType(MimeFor(source));
        intent.PutExtra(Intent.ExtraTitle, RecordingBackup.SuggestedFileName(current.StartedAt, current.Title, source));
        try
        {
            launcher.Launch(intent);
        }
        catch (ActivityNotFoundException)
        {
            ShowError(activity, current.BeforeDelete
                ? L.T("未删除会议或本地录音。请检查保存位置是否可写，以及磁盘空间是否充足。")
                : L.T("请检查保存位置是否可写，以及磁盘空间是否充足。"));
            Finish(false);
        }
    }

    private async void OnPicked(ActivityResult result)
    {
        // A result with nothing pending belongs to a screen recreated meanwhile: nothing to continue.
        if (run is not { } current) return;
        if (result.ResultCode != (int)Result.Ok || result.Data?.Data is not { } target)
        {
            Finish(false);
            return;
        }
        var activity = host();
        if (activity == null || activity.IsFinishing || activity.IsDestroyed)
        {
            Finish(false);
            return;
        }

        var source = current.Sources[current.Next];
        var resolver = activity.ContentResolver!;
        if (!File.Exists(source))
        {
            DeleteQuietly(resolver, target);
            Toast.MakeText(activity, L.T("本地录音已不存在。"), ToastLength.Short)?.Show();
            Finish(false);
            return;
        }

        var progress = ShowProgress(activity);
        Exception? failure = null;
        try
        {
            await Task.Run(() => Copy(resolver, source, target));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Java.Lang.Exception
                                       or ArgumentException or NotSupportedException or InvalidOperationException)
        {
            failure = ex;
        }
        progress?.Dismiss();

        if (failure != null)
        {
            Log.Debug($"audio: save copy failed ({failure.GetType().Name})");
            DeleteQuietly(resolver, target);
            if (!activity.IsFinishing && !activity.IsDestroyed)
            {
                if (!File.Exists(source)) Toast.MakeText(activity, L.T("本地录音已不存在。"), ToastLength.Short)?.Show();
                else ShowError(activity, current.BeforeDelete
                    ? L.T("未删除会议或本地录音。请检查保存位置是否可写，以及磁盘空间是否充足。")
                    : L.T("请检查保存位置是否可写，以及磁盘空间是否充足。"));
            }
            Finish(false);
            return;
        }

        if (!current.BeforeDelete && !activity.IsFinishing && !activity.IsDestroyed)
        {
            var shown = DisplayName(resolver, target) ?? RecordingBackup.SuggestedFileName(current.StartedAt, current.Title, source);
            Toast.MakeText(activity, L.F("已保存：{0}", shown), ToastLength.Short)?.Show();
        }
        current.Next++;
        LaunchNext();
    }

    /// Streams the recording into the picked document ("wt" replaces whatever the provider had there).
    private static void Copy(ContentResolver resolver, string source, Uri target)
    {
        using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16);
        using var output = resolver.OpenOutputStream(target, "wt")
            ?? throw new IOException("The picked document cannot be written.");
        input.CopyTo(output, 1 << 16);
        output.Flush();
    }

    /// The picker creates the document before the copy: an unfinished one is removed, not left half written.
    private static void DeleteQuietly(ContentResolver resolver, Uri target)
    {
        try { DocumentsContract.DeleteDocument(resolver, target); }
        catch (Exception ex) { Log.Debug($"audio: removing unfinished copy failed ({ex.GetType().Name})"); }
    }

    private static string? DisplayName(ContentResolver resolver, Uri target)
    {
        try
        {
            using var cursor = resolver.Query(target, [IOpenableColumns.DisplayName], null, null, null);
            return cursor != null && cursor.MoveToFirst() ? cursor.GetString(0) : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static AlertDialog? ShowProgress(Activity activity)
    {
        var dp = activity.Resources!.DisplayMetrics!.Density;
        var bar = new LinearProgressIndicator(activity) { Indeterminate = true };
        var frame = new FrameLayout(activity);
        frame.SetPadding((int)(24 * dp), (int)(12 * dp), (int)(24 * dp), (int)(8 * dp));
        frame.AddView(bar);
        return new MaterialAlertDialogBuilder(activity)
            .SetTitle(L.T("另存录音…"))!
            .SetView(frame)!
            .SetCancelable(false)!
            .Show();
    }

    private static void ShowError(Activity activity, string message) =>
        new MaterialAlertDialogBuilder(activity)
            .SetTitle(L.T("无法另存录音"))!
            .SetMessage(message)!
            .SetPositiveButton(L.T("确定"), (_, _) => { })!
            .Show();

    private void Finish(bool ok)
    {
        var current = run;
        run = null;
        current?.Done(ok);
    }

    private sealed class Callback(RecordingSaveFlow owner) : Java.Lang.Object, IActivityResultCallback
    {
        public void OnActivityResult(Java.Lang.Object? result)
        {
            if (result is ActivityResult activityResult) owner.OnPicked(activityResult);
        }
    }
}
