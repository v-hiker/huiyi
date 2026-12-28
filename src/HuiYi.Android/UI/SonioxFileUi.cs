using Android.Content;
using Google.Android.Material.Dialog;
using HuiYi.Localization;
using HuiYi.Speech;
using AlertDialog = AndroidX.AppCompat.App.AlertDialog;

namespace HuiYi.App.UI;

internal static class SonioxFileUi
{
    internal static string Route() => L.F("Soniox 整份文件识别 · {0}", SonioxAsyncClient.Model);

    internal static AlertDialog Confirm(Context ctx, Action onConfirmed, Action? onCancelled = null)
    {
        var handled = false;
        var dialog = new MaterialAlertDialogBuilder(ctx)
            .SetTitle(L.T("上传音频到 Soniox？"))!
            .SetMessage(L.F("整份音轨将上传到 Soniox（api.soniox.com），按音频时长计费。启用词库时也会发送相关术语。识别模型：{0}。", SonioxAsyncClient.Model))!
            .SetPositiveButton(L.T("上传并转录"), (_, _) =>
            {
                handled = true;
                onConfirmed();
            })!
            .SetNegativeButton(L.T("取消"), (_, _) =>
            {
                handled = true;
                onCancelled?.Invoke();
            })!
            .Create()!;
        dialog.DismissEvent += (_, _) =>
        {
            if (!handled) onCancelled?.Invoke();
        };
        dialog.Show();
        return dialog;
    }

    internal static string Stage(SonioxFileProgress progress)
    {
        var label = L.T(progress.Stage switch
        {
            SonioxFileStage.Preparing => "正在准备整份音轨…",
            SonioxFileStage.Uploading => "正在上传整份录音至 Soniox…",
            SonioxFileStage.Queued => "Soniox 已收件，正在排队…",
            SonioxFileStage.Processing => "Soniox 正在识别整份录音…",
            _ => "正在整理逐字稿…",
        });
        return progress.Stage is SonioxFileStage.Queued or SonioxFileStage.Processing || progress.Elapsed > TimeSpan.Zero
            ? L.F("{0} · 已等待 {1}", label, progress.Elapsed.ToString(@"hh\:mm\:ss"))
            : label;
    }

    internal static string Failure(SonioxFileException error) => L.T(error.Failure switch
    {
        SonioxFileFailure.DurationLimit => "Soniox 单份录音最长 300 分钟。此录音未上传。",
        SonioxFileFailure.NoText => "Soniox 已完成识别，但没有返回有效文字。",
        SonioxFileFailure.CreateUncertain => "未能确认 Soniox 是否创建转录任务。没有自动重提；如再次开始，可能重复计费。",
        SonioxFileFailure.Configuration or SonioxFileFailure.Unauthorized => "Soniox 无法验证密钥，请检查识别服务设置。",
        SonioxFileFailure.Throttled => "Soniox 请求过多，请稍后重试。",
        SonioxFileFailure.Network => "无法连接 Soniox，请检查网络后重试。",
        SonioxFileFailure.Refused => "Soniox 拒绝了请求，请检查服务配置、账户余额或上传文件。",
        SonioxFileFailure.JobMissing => "Soniox 转录任务已被删除或不存在。",
        SonioxFileFailure.JobTimeout when error.RemoteCleanupCompleted => "已等待 Soniox 转录 3 小时，仍未取得结果。远端任务和文件已被删除。",
        SonioxFileFailure.JobTimeout => "已等待 Soniox 转录 3 小时，仍未取得结果。已停止查询。",
        _ => "Soniox 未能完成识别，请稍后重试。",
    });
}
