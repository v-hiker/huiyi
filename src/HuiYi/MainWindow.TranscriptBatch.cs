using HuiYi.Localization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace HuiYi.App;

public partial class MainWindow
{
    private bool lineBatchMode;
    private readonly HashSet<string> selectedLineIds = new(StringComparer.Ordinal);
    private string? lineBatchAnchorId;
    private bool trimmingAudio;
    private string? trimmingSessionId;

    private void ToggleLineBatchMode_Click(object sender, RoutedEventArgs e)
    {
        if (lineBatchMode) ExitLineBatchMode();
        else EnterLineBatchMode();
    }

    private IReadOnlyList<LineVM> DisplayedLines => ReferenceEquals(LinesList?.ItemsSource, visibleLines) ? visibleLines : lines;

    private void EnterLineBatchMode(string? preselectLineId = null)
    {
        var shown = DisplayedLines;
        if (shown.Count == 0) return;
        lineBatchMode = true;
        if (!string.IsNullOrEmpty(preselectLineId) && shown.Any(l => l.Id == preselectLineId))
        {
            selectedLineIds.Add(preselectLineId);
            lineBatchAnchorId = preselectLineId;
        }
        SyncLineBatchVisuals();
    }

    private void ExitLineBatchMode_Click(object sender, RoutedEventArgs e) => ExitLineBatchMode();

    private void ExitLineBatchMode()
    {
        if (!lineBatchMode && selectedLineIds.Count == 0 && lineBatchAnchorId == null) return;
        lineBatchMode = false;
        selectedLineIds.Clear();
        lineBatchAnchorId = null;
        SyncLineBatchVisuals();
    }

    private void SyncLineBatchVisuals()
    {
        if (LinesNormalBar == null || LinesBatchBar == null) return;

        var shown = DisplayedLines;
        if (shown.Count == 0 && lineBatchMode)
        {
            lineBatchMode = false;
            selectedLineIds.Clear();
            lineBatchAnchorId = null;
        }

        if (selectedLineIds.Count > 0 || lineBatchAnchorId != null)
        {
            var validIds = shown.Select(l => l.Id).ToHashSet(StringComparer.Ordinal);
            selectedLineIds.IntersectWith(validIds);
            if (lineBatchAnchorId != null && !validIds.Contains(lineBatchAnchorId))
                lineBatchAnchorId = null;
        }

        foreach (var vm in lines)
        {
            vm.IsSelecting = lineBatchMode;
            vm.IsChecked = lineBatchMode && selectedLineIds.Contains(vm.Id);
        }

        LinesNormalBar.Visibility = lineBatchMode ? Visibility.Collapsed : Visibility.Visible;
        LinesBatchBar.Visibility = lineBatchMode ? Visibility.Visible : Visibility.Collapsed;

        var count = selectedLineIds.Count;
        UiText.Set(LineBatchCountText, "Text", () => L.F("已选 {0} 句", count));
        var allSelected = shown.Count > 0 && shown.All(vm => selectedLineIds.Contains(vm.Id));
        UiText.Set(LineSelectAllBtn, "Content", () => allSelected ? L.T("取消全选") : L.T("全选"));
        UiText.Set(LineDeleteSelectedBtn, "Content", () => count > 0 ? L.F("删除所选 ({0})", count) : L.T("删除所选"));
        LineDeleteSelectedBtn.IsEnabled = count > 0;

        LineMultiSelectBtn.IsEnabled = shown.Count > 0;
        TrimAfterBtn.IsEnabled = !trimmingAudio && (lines.Count > 0 || currentAudioPath != null);
    }

    private void LineRow_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (!lineBatchMode) return;
        if (sender is not FrameworkElement row || row.DataContext is not LineVM vm) return;
        if (IsInsideLineInteractive(e.OriginalSource as DependencyObject, row)) return;

        e.Handled = true;
        ToggleLineBatchSelection(vm, Keyboard.Modifiers);
    }

    private static bool IsInsideLineInteractive(DependencyObject? source, DependencyObject stopAt)
    {
        while (source != null && !ReferenceEquals(source, stopAt))
        {
            if (source is FrameworkElement { Name: "whoChip" or "replayChip" or "starBtn" or "editLineBtn" } or ButtonBase)
                return true;
            source = source is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(source)
                : LogicalTreeHelper.GetParent(source);
        }
        return false;
    }

    private void ToggleLineBatchSelection(LineVM vm, ModifierKeys modifiers)
    {
        var shown = DisplayedLines;
        if (modifiers.HasFlag(ModifierKeys.Shift) && lineBatchAnchorId != null)
        {
            var start = -1;
            var end = -1;
            for (var i = 0; i < shown.Count; i++)
            {
                if (shown[i].Id == lineBatchAnchorId) start = i;
                if (shown[i].Id == vm.Id) end = i;
            }
            if (start >= 0 && end >= 0)
            {
                for (var i = Math.Min(start, end); i <= Math.Max(start, end); i++)
                    selectedLineIds.Add(shown[i].Id);
                SyncLineBatchVisuals();
                return;
            }
        }

        if (!selectedLineIds.Add(vm.Id)) selectedLineIds.Remove(vm.Id);
        lineBatchAnchorId = vm.Id;
        SyncLineBatchVisuals();
    }

    private void LineSelectAll_Click(object sender, RoutedEventArgs e)
    {
        var shown = DisplayedLines;
        if (shown.Count == 0) return;
        if (shown.All(vm => selectedLineIds.Contains(vm.Id)))
            selectedLineIds.Clear();
        else
            foreach (var vm in shown) selectedLineIds.Add(vm.Id);
        lineBatchAnchorId = shown.LastOrDefault()?.Id;
        SyncLineBatchVisuals();
    }

    private void LineDeleteSelected_Click(object sender, RoutedEventArgs e) => DeleteSelectedLines();

    private void DeleteSelectedLines()
    {
        if (selected is not { } id || selectedLineIds.Count == 0) return;
        var ids = selectedLineIds.ToArray();
        if (!Dialog.Confirm(this, L.F("删除选中的 {0} 句？", ids.Length), L.T("这些逐字稿将从本场会议中删除，删除后无法恢复。"), L.T("删除"), danger: true))
            return;
        var removed = model.DeleteLines(id, ids);
        ExitLineBatchMode();
        if (removed > 0)
        {
            ShowDetail(id, keepTab: true);
            model.Say(L.F("已删除 {0} 句逐字稿", removed));
        }
    }

    private bool HandleLineBatchKeyDown(KeyEventArgs e)
    {
        if (!lineBatchMode || LinesScroll.Visibility != Visibility.Visible) return false;
        if (e.Key == Key.Escape)
        {
            ExitLineBatchMode();
            e.Handled = true;
            return true;
        }
        if (e.Key == Key.Delete && Keyboard.FocusedElement is not TextBoxBase)
        {
            DeleteSelectedLines();
            e.Handled = true;
            return true;
        }
        return false;
    }

    private void TrimAfterToolbar_Click(object sender, RoutedEventArgs e)
    {
        var initial = currentAudioPath != null && audioPlayer.IsLoaded && audioPlayer.PositionSeconds > 0.1
            ? audioPlayer.PositionSeconds
            : (lines.LastOrDefault()?.T ?? 0);
        _ = OpenTrimAfterDialog(initial, anchorLineId: null, defaultTrimAudio: currentAudioPath != null);
    }

    private void AudioTrimAfter_Click(object sender, RoutedEventArgs e)
    {
        var initial = audioPlayer.IsLoaded ? audioPlayer.PositionSeconds : 0;
        _ = OpenTrimAfterDialog(initial, anchorLineId: null, defaultTrimAudio: true);
    }

    private void TrimAfterLine(LineVM vm) =>
        _ = OpenTrimAfterDialog(vm.T, anchorLineId: vm.Id, defaultTrimAudio: currentAudioPath != null);

    private async Task OpenTrimAfterDialog(double initialCutoffSeconds, string? anchorLineId, bool defaultTrimAudio)
    {
        if (trimmingAudio || selected is not { } id || model.Store.Snapshot(id) is not { } s) return;

        var folder = model.Store.SessionFolder(id);
        var audioFile = AudioArchive.FindAudioFile(folder);
        var canTrimAudio = id != model.LiveSessionId && audioFile != null;
        if (canTrimAudio && audioFile != null && !audioPlayer.IsLoaded)
            audioPlayer.Load(audioFile);

        var audioDur = canTrimAudio && audioPlayer.IsLoaded ? audioPlayer.DurationSeconds : 0;
        var audioPos = canTrimAudio && audioPlayer.IsLoaded ? audioPlayer.PositionSeconds : 0;

        var choice = TrimAfterWindow.Ask(
            this,
            s.Lines,
            initialCutoffSeconds,
            anchorLineId,
            canTrimAudio,
            audioDur,
            audioPos,
            canTrimAudio && defaultTrimAudio);
        if (choice == null) return;

        var trimmedAudio = false;
        var removedAudioAll = false;
        var prevPos = audioPlayer.PositionSeconds;
        if (choice.TrimAudio && canTrimAudio)
        {
            trimmingAudio = true;
            trimmingSessionId = id;
            SetAudioTrimControlsEnabled(false);
            audioTimer.Stop();
            audioPlayer.Unload();
            currentAudioPath = null;
            model.Say(L.T("正在截断本地录音…"));

            WindowsAudioArchive.AudioTrimResult trimResult;
            try
            {
                trimResult = await Task.Run(() => WindowsAudioArchive.TrimAfter(folder, choice.CutoffSeconds));
            }
            catch (Exception ex)
            {
                trimResult = new(false, null, false, ex.Message);
            }
            finally
            {
                trimmingAudio = false;
                trimmingSessionId = null;
                SetAudioTrimControlsEnabled(true);
            }

            if (!trimResult.Success)
            {
                if (selected == id)
                    ApplyAudioPath(AudioArchive.FindAudioFile(folder));
                model.Say(L.T(trimResult.ErrorMessage ?? "截断本地录音失败"));
                return;
            }

            trimmedAudio = true;
            removedAudioAll = trimResult.RemovedAll;
            model.Store.SetHasAudio(id, trimResult.AudioPath != null);
        }

        var deletedLines = 0;
        if (choice.DeleteLines)
            deletedLines = model.DeleteLinesAfter(id, choice.CutoffSeconds, choice.AnchorLineId, shortenEndedAt: !canTrimAudio || trimmedAudio);
        else if (trimmedAudio)
            model.ShortenEndedAt(id, choice.CutoffSeconds);

        ExitLineBatchMode();
        if (selected == id)
        {
            ShowDetail(id, keepTab: true);
            if (trimmedAudio && !removedAudioAll && audioPlayer.IsLoaded)
            {
                var clampedPos = Math.Min(prevPos, Math.Max(0, audioPlayer.DurationSeconds - 0.1));
                audioPlayer.Seek(clampedPos);
                RefreshAudioBar();
            }
        }

        if (deletedLines > 0 && trimmedAudio)
        {
            model.Say(removedAudioAll
                ? L.F("已删除 {0} 句逐字稿并清空本地录音", deletedLines)
                : L.F("已删除 {0} 句逐字稿并截断本地录音", deletedLines));
        }
        else if (deletedLines > 0)
        {
            model.Say(L.F("已删除 {0} 句逐字稿", deletedLines));
        }
        else if (trimmedAudio)
        {
            model.Say(removedAudioAll ? L.T("已删除本场本地录音") : L.T("已截断本地录音"));
        }
    }

    private void SetAudioTrimControlsEnabled(bool enabled)
    {
        AudioTrimBtn.IsEnabled = enabled;
        AudioDeleteBtn.IsEnabled = enabled;
        AudioPlayBtn.IsEnabled = enabled;
        TrimAfterBtn.IsEnabled = enabled && (lines.Count > 0 || currentAudioPath != null);
    }
}
