using HuiYi.Localization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace HuiYi.App;

/// Pure state helpers for range selection and two-step exit across transcript delete modes.
internal static class LineDeleteFlow
{
    public static (int Lo, int Hi)? ComputeRangeBounds(IReadOnlyList<string> orderedIds, string? startId, string? endId)
    {
        if (orderedIds.Count == 0 || string.IsNullOrEmpty(startId)) return null;
        var startIdx = -1;
        var endIdx = -1;
        for (var i = 0; i < orderedIds.Count; i++)
        {
            if (orderedIds[i] == startId) startIdx = i;
            if (endId != null && orderedIds[i] == endId) endIdx = i;
        }
        if (startIdx < 0) return null;
        if (endIdx < 0) return (startIdx, startIdx);
        return (Math.Min(startIdx, endIdx), Math.Max(startIdx, endIdx));
    }

    /// 1st exit while items/range are selected clears selection and stays in delete mode;
    /// 2nd exit with nothing selected leaves delete mode.
    public static (bool StayInMode, bool ClearedSelection) StepExit(bool inMode, bool hasSelection)
    {
        if (!inMode) return (false, false);
        if (hasSelection) return (true, true);
        return (false, false);
    }
}

public partial class MainWindow
{
    private bool lineBatchMode;
    private bool rangeDeleteMode;
    private string? rangeStartLineId;
    private string? rangeEndLineId;
    private string? rangeHoverLineId;
    private readonly HashSet<string> selectedLineIds = new(StringComparer.Ordinal);
    private string? lineBatchAnchorId;
    private bool trimmingAudio;
    private string? trimmingSessionId;
    private Point? lineClickDownPos;
    private string? lineClickDownId;
    private int lineClickDownCount;
    private bool lineClickHadSelection;
    private SelectableText? lineClickBox;

    private IReadOnlyList<LineVM> DisplayedLines => ReferenceEquals(LinesList?.ItemsSource, visibleLines) ? visibleLines : lines;

    private void ToggleLineBatchMode_Click(object sender, RoutedEventArgs e)
    {
        if (lineBatchMode) StepExitLineBatchMode();
        else EnterLineBatchMode();
    }

    private void EnterLineBatchMode(string? preselectLineId = null)
    {
        var shown = DisplayedLines;
        if (shown.Count == 0) return;
        rangeDeleteMode = false;
        rangeStartLineId = null;
        rangeEndLineId = null;
        rangeHoverLineId = null;
        lineBatchMode = true;
        if (!string.IsNullOrEmpty(preselectLineId) && shown.Any(l => l.Id == preselectLineId))
        {
            selectedLineIds.Add(preselectLineId);
            lineBatchAnchorId = preselectLineId;
        }
        SyncLineBatchVisuals();
    }

    private void StepExitLineBatch_Click(object sender, RoutedEventArgs e) => StepExitLineBatchMode();

    private void StepExitLineBatchMode()
    {
        var (stay, cleared) = LineDeleteFlow.StepExit(lineBatchMode, selectedLineIds.Count > 0);
        if (cleared)
        {
            selectedLineIds.Clear();
            lineBatchAnchorId = null;
        }
        lineBatchMode = stay;
        SyncLineBatchVisuals();
    }

    private void StartLineRangeDelete(LineVM vm)
    {
        var shown = DisplayedLines;
        if (shown.Count == 0 || !shown.Any(l => l.Id == vm.Id)) return;
        lineBatchMode = false;
        selectedLineIds.Clear();
        lineBatchAnchorId = null;
        rangeDeleteMode = true;
        rangeStartLineId = vm.Id;
        rangeEndLineId = null;
        rangeHoverLineId = null;
        SyncLineBatchVisuals();
    }

    private void StepExitLineRange_Click(object sender, RoutedEventArgs e) => StepExitLineRangeMode();

    private void StepExitLineRangeMode()
    {
        var hasSelection = rangeStartLineId != null || rangeEndLineId != null;
        var (stay, cleared) = LineDeleteFlow.StepExit(rangeDeleteMode, hasSelection);
        if (cleared)
        {
            rangeStartLineId = null;
            rangeEndLineId = null;
            rangeHoverLineId = null;
        }
        rangeDeleteMode = stay;
        if (!stay) rangeHoverLineId = null;
        SyncLineBatchVisuals();
    }

    private void ResetLineDeleteModes()
    {
        var hadAny = rangeDeleteMode || rangeStartLineId != null || rangeEndLineId != null || rangeHoverLineId != null
            || lineBatchMode || selectedLineIds.Count > 0 || lineBatchAnchorId != null;
        rangeDeleteMode = false;
        rangeStartLineId = null;
        rangeEndLineId = null;
        rangeHoverLineId = null;
        lineBatchMode = false;
        selectedLineIds.Clear();
        lineBatchAnchorId = null;
        if (hadAny) SyncLineBatchVisuals();
    }

    private void LineRangeToEnd_Click(object sender, RoutedEventArgs e)
    {
        var startId = rangeStartLineId;
        if (startId == null) return;
        var vm = lines.FirstOrDefault(l => l.Id == startId);
        if (vm != null) ConfirmTrimFromLine(vm);
    }

    private void LineRangeDeleteSelected_Click(object sender, RoutedEventArgs e) => DeleteSelectedRangeLines();

    private void DeleteLineMenu_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: LineVM vm } btn || selected is not { } id || model.Store.Get(id) is not { } s)
            return;
        e.Handled = true;

        var trailingCount = SessionStore.LinesAtOrAfter(s.Lines, vm.T, vm.Id).Count;
        var menu = new ContextMenu
        {
            PlacementTarget = btn,
            Placement = PlacementMode.Bottom,
        };

        var delSingle = new MenuItem { Header = L.T("删除此句"), Foreground = Theme.Danger };
        delSingle.Click += (_, _) => DeleteLineConfirm(vm);
        menu.Items.Add(delSingle);

        var delRange = new MenuItem { Header = L.T("删除至某一句…") };
        delRange.Click += (_, _) => StartLineRangeDelete(vm);
        menu.Items.Add(delRange);

        var delToEnd = new MenuItem
        {
            Header = trailingCount > 1 ? L.F("从此句删至末尾（共 {0} 句）", trailingCount) : L.T("从此句删至末尾"),
            Foreground = Theme.Danger,
        };
        delToEnd.Click += (_, _) => ConfirmTrimFromLine(vm);
        menu.Items.Add(delToEnd);

        menu.Items.Add(new Separator());

        var batch = new MenuItem { Header = L.T("多选模式") };
        batch.Click += (_, _) => EnterLineBatchMode(vm.Id);
        menu.Items.Add(batch);

        menu.IsOpen = true;
    }

    private void SyncLineBatchVisuals()
    {
        if (LinesNormalBar == null || LinesBatchBar == null || LinesRangeBar == null) return;

        var shown = DisplayedLines;
        if (shown.Count == 0)
        {
            lineBatchMode = false;
            rangeDeleteMode = false;
            rangeStartLineId = null;
            rangeEndLineId = null;
            rangeHoverLineId = null;
            selectedLineIds.Clear();
            lineBatchAnchorId = null;
        }

        var orderedIds = shown.Select(l => l.Id).ToList();
        var validIds = orderedIds.ToHashSet(StringComparer.Ordinal);

        if (rangeStartLineId != null && !validIds.Contains(rangeStartLineId))
        {
            rangeStartLineId = null;
            rangeEndLineId = null;
            rangeHoverLineId = null;
        }
        if (rangeEndLineId != null && !validIds.Contains(rangeEndLineId))
            rangeEndLineId = null;
        if (rangeHoverLineId != null && !validIds.Contains(rangeHoverLineId))
            rangeHoverLineId = null;

        if (selectedLineIds.Count > 0 || lineBatchAnchorId != null)
        {
            selectedLineIds.IntersectWith(validIds);
            if (lineBatchAnchorId != null && !validIds.Contains(lineBatchAnchorId))
                lineBatchAnchorId = null;
        }

        var selBounds = rangeDeleteMode ? LineDeleteFlow.ComputeRangeBounds(orderedIds, rangeStartLineId, rangeEndLineId) : null;
        var prevBounds = rangeDeleteMode && rangeStartLineId != null && rangeEndLineId == null && rangeHoverLineId != null
            ? LineDeleteFlow.ComputeRangeBounds(orderedIds, rangeStartLineId, rangeHoverLineId)
            : null;

        var indexById = new Dictionary<string, int>(orderedIds.Count, StringComparer.Ordinal);
        for (var i = 0; i < orderedIds.Count; i++) indexById[orderedIds[i]] = i;

        foreach (var vm in lines)
        {
            vm.IsSelecting = lineBatchMode;
            vm.IsChecked = lineBatchMode && selectedLineIds.Contains(vm.Id);
            vm.IsRangeMode = rangeDeleteMode;

            if (rangeDeleteMode && indexById.TryGetValue(vm.Id, out var idx))
            {
                var inSel = selBounds is { } sb && idx >= sb.Lo && idx <= sb.Hi;
                var inPrev = !inSel && prevBounds is { } pb && idx >= pb.Lo && idx <= pb.Hi;
                vm.IsRangeSelected = inSel;
                vm.IsRangePreview = inPrev;
                if (selBounds is { } tagBounds)
                {
                    if (rangeEndLineId != null && tagBounds.Lo == tagBounds.Hi && idx == tagBounds.Lo)
                        vm.RangeTag = L.T("已选");
                    else if (rangeEndLineId != null && idx == tagBounds.Lo)
                        vm.RangeTag = L.T("起点");
                    else if (rangeEndLineId != null && idx == tagBounds.Hi)
                        vm.RangeTag = L.T("终点");
                    else if (rangeEndLineId == null && idx == tagBounds.Lo)
                        vm.RangeTag = L.T("起点");
                    else
                        vm.RangeTag = "";
                }
                else
                {
                    vm.RangeTag = "";
                }
            }
            else
            {
                vm.IsRangeSelected = false;
                vm.IsRangePreview = false;
                vm.RangeTag = "";
            }
        }

        if (rangeDeleteMode)
        {
            LinesNormalBar.Visibility = Visibility.Collapsed;
            LinesBatchBar.Visibility = Visibility.Collapsed;
            LinesRangeBar.Visibility = Visibility.Visible;

            if (rangeStartLineId == null)
            {
                LineRangePromptText.Text = L.T("范围删除模式：请点击起点句");
                LineRangeToEndBtn.Visibility = Visibility.Collapsed;
                LineRangeDeleteBtn.Visibility = Visibility.Collapsed;
                LineRangeExitBtn.Content = L.T("退出删除");
            }
            else if (rangeEndLineId == null && selBounds is { } sbOnly)
            {
                var startVm = shown[sbOnly.Lo];
                var trailingCount = lines.SkipWhile(l => l.Id != startVm.Id).Count();
                LineRangePromptText.Text = L.F("已选起点 {0}「{1}」— 请点击结束句", startVm.Time, ShortSnippet(startVm.Src, 18));
                LineRangeToEndBtn.Content = L.F("删至末尾 (共 {0} 句)", trailingCount);
                LineRangeToEndBtn.Visibility = Visibility.Visible;
                LineRangeDeleteBtn.Visibility = Visibility.Collapsed;
                LineRangeExitBtn.Content = L.T("取消选中");
            }
            else if (selBounds is { } sbFull)
            {
                var count = sbFull.Hi - sbFull.Lo + 1;
                var loVm = shown[sbFull.Lo];
                var hiVm = shown[sbFull.Hi];
                LineRangePromptText.Text = L.F("已选 {0} 句（{1} – {2}）", count, loVm.Time, hiVm.Time);
                LineRangeToEndBtn.Visibility = Visibility.Collapsed;
                LineRangeDeleteBtn.Content = L.F("删除所选 ({0})", count);
                LineRangeDeleteBtn.Visibility = Visibility.Visible;
                LineRangeExitBtn.Content = L.T("取消选中");
            }
        }
        else if (lineBatchMode)
        {
            LinesNormalBar.Visibility = Visibility.Collapsed;
            LinesRangeBar.Visibility = Visibility.Collapsed;
            LinesBatchBar.Visibility = Visibility.Visible;

            var count = selectedLineIds.Count;
            UiText.Set(LineBatchCountText, "Text", () => L.F("已选 {0} 句", count));
            var allSelected = shown.Count > 0 && shown.All(vm => selectedLineIds.Contains(vm.Id));
            UiText.Set(LineSelectAllBtn, "Content", () => allSelected ? L.T("取消全选") : L.T("全选"));
            UiText.Set(LineDeleteSelectedBtn, "Content", () => count > 0 ? L.F("删除所选 ({0})", count) : L.T("删除所选"));
            LineDeleteSelectedBtn.IsEnabled = count > 0;
            LineExitBatchBtn.Content = count > 0 ? L.T("取消选中") : L.T("退出删除");
        }
        else
        {
            LinesBatchBar.Visibility = Visibility.Collapsed;
            LinesRangeBar.Visibility = Visibility.Collapsed;
            LinesNormalBar.Visibility = Visibility.Visible;
        }

        LineMultiSelectBtn.IsEnabled = shown.Count > 0;
        if (AudioTrimBtn != null)
            AudioTrimBtn.IsEnabled = !trimmingAudio && selected != model.LiveSessionId && (lines.Count > 0 || currentAudioPath != null);
    }

    private void LineRow_MouseEnter(object sender, MouseEventArgs e)
    {
        if (!rangeDeleteMode || rangeStartLineId == null || rangeEndLineId != null) return;
        if (sender is not FrameworkElement { DataContext: LineVM vm }) return;
        if (rangeHoverLineId == vm.Id) return;
        rangeHoverLineId = vm.Id;
        SyncLineBatchVisuals();
    }

    private void LinesList_MouseLeave(object sender, MouseEventArgs e)
    {
        if (rangeHoverLineId == null) return;
        rangeHoverLineId = null;
        SyncLineBatchVisuals();
    }

    private void LineRow_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (!rangeDeleteMode && !lineBatchMode)
        {
            lineClickDownPos = null;
            lineClickDownId = null;
            lineClickDownCount = 0;
            lineClickHadSelection = false;
            lineClickBox = null;

            if (sender is FrameworkElement normalRow && normalRow.DataContext is LineVM normalVm
                && !IsInsideLineInteractive(e.OriginalSource as DependencyObject, normalRow))
            {
                var box = FindAncestor<SelectableText>(e.OriginalSource as DependencyObject, normalRow);
                lineClickDownPos = e.GetPosition(this);
                lineClickDownId = normalVm.Id;
                lineClickDownCount = e.ClickCount;
                lineClickBox = box;
                lineClickHadSelection = box != null && !box.Selection.IsEmpty;
            }
            return;
        }

        if (sender is not FrameworkElement row || row.DataContext is not LineVM vm) return;
        if (IsInsideLineInteractive(e.OriginalSource as DependencyObject, row)) return;

        e.Handled = true;
        if (rangeDeleteMode)
        {
            if (rangeStartLineId == null)
            {
                rangeStartLineId = vm.Id;
                rangeEndLineId = null;
                rangeHoverLineId = null;
            }
            else
            {
                rangeEndLineId = vm.Id;
                rangeHoverLineId = null;
            }
            SyncLineBatchVisuals();
        }
        else
        {
            ToggleLineBatchSelection(vm, Keyboard.Modifiers);
        }
    }

    private void LineRow_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        var downPos = lineClickDownPos;
        var downId = lineClickDownId;
        var downCount = lineClickDownCount;
        var hadSelection = lineClickHadSelection;
        var box = lineClickBox;
        lineClickDownPos = null;
        lineClickDownId = null;
        lineClickDownCount = 0;
        lineClickHadSelection = false;
        lineClickBox = null;

        if (rangeDeleteMode || lineBatchMode || downPos == null || downId == null || downCount != 1 || hadSelection)
            return;
        if (sender is not FrameworkElement row || row.DataContext is not LineVM vm || vm.Id != downId)
            return;
        if (IsInsideLineInteractive(e.OriginalSource as DependencyObject, row))
            return;
        if ((e.GetPosition(this) - downPos.Value).Length >= 4.0)
            return;

        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input, new Action(() =>
        {
            if (rangeDeleteMode || lineBatchMode) return;
            if (box != null && !box.Selection.IsEmpty) return;

            if (vm.CanReplay && currentAudioPath != null)
            {
                PlayFrom(vm.T);
            }
            else
            {
                var dur = TimelineDurationSeconds();
                updatingAudioSlider = true;
                try
                {
                    AudioSlider.Maximum = dur;
                    var val = Math.Clamp(vm.T, 0, dur);
                    AudioSlider.Value = val;
                    AudioClockText.Text = $"{TranscriptExport.Clock(val)} / {TranscriptExport.Clock(dur)}";
                }
                finally
                {
                    updatingAudioSlider = false;
                }
                SyncActiveLyric(vm.T, scrollIntoView: false, clampToFirst: true);
            }
        }));
    }

    private static T? FindAncestor<T>(DependencyObject? source, DependencyObject stopAt) where T : DependencyObject
    {
        while (source != null && !ReferenceEquals(source, stopAt))
        {
            if (source is T match) return match;
            source = source is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(source)
                : LogicalTreeHelper.GetParent(source);
        }
        return null;
    }

    private void DeleteSelectedRangeLines()
    {
        if (selected is not { } id || model.Store.Get(id) is not { } s || rangeStartLineId == null || rangeEndLineId == null)
            return;

        var shown = DisplayedLines;
        var orderedIds = shown.Select(l => l.Id).ToList();
        if (LineDeleteFlow.ComputeRangeBounds(orderedIds, rangeStartLineId, rangeEndLineId) is not { } bounds)
            return;

        var targets = shown.Skip(bounds.Lo).Take(bounds.Hi - bounds.Lo + 1).ToList();
        var first = targets[0];
        var last = targets[^1];

        var folder = model.Store.SessionFolder(id);
        var hasAudio = id != model.LiveSessionId && AudioArchive.FindAudioFile(folder) != null;
        if (hasAudio && IsContiguousTailOfSession(s.Lines, targets))
        {
            _ = OpenTrimAfterDialog(first.T, first.Id, first.Who, first.Time, defaultTrimAudio: true);
            return;
        }

        var ok = Dialog.Confirm(
            this,
            L.F("删除选中的 {0} 句？", targets.Count),
            L.F("将删除从 {0}「{1}」到 {2}「{3}」的共 {4} 句逐字稿，删除后无法恢复。",
                first.Time, ShortSnippet(first.Src, 18), last.Time, ShortSnippet(last.Src, 18), targets.Count),
            L.T("删除"),
            danger: true);
        if (!ok) return;

        var removed = model.DeleteLines(id, targets.Select(t => t.Id));
        ResetLineDeleteModes();
        if (removed > 0)
        {
            ShowDetail(id, keepTab: true);
            model.Say(L.F("已删除 {0} 句逐字稿", removed));
        }
    }

    private static bool IsContiguousTailOfSession(IReadOnlyList<TranscriptLine> sessionLines, IReadOnlyList<LineVM> targets)
    {
        if (sessionLines.Count == 0 || targets.Count == 0) return false;
        var offset = sessionLines.Count - targets.Count;
        if (offset < 0) return false;
        for (var i = 0; i < targets.Count; i++)
        {
            if (!string.Equals(sessionLines[offset + i].Id, targets[i].Id, StringComparison.Ordinal))
                return false;
        }
        return true;
    }

    private static string ShortSnippet(string text, int maxChars)
    {
        var clean = (text ?? "").Replace('\r', ' ').Replace('\n', ' ').Trim();
        return clean.Length > maxChars ? clean[..maxChars] + "…" : clean;
    }

    private static bool IsInsideLineInteractive(DependencyObject? source, DependencyObject stopAt)
    {
        while (source != null && !ReferenceEquals(source, stopAt))
        {
            if (source is FrameworkElement { Name: "whoChip" or "replayChip" or "starBtn" or "playLineBtn" or "editLineBtn" or "deleteLineBtn" } or ButtonBase)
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
        ResetLineDeleteModes();
        if (removed > 0)
        {
            ShowDetail(id, keepTab: true);
            model.Say(L.F("已删除 {0} 句逐字稿", removed));
        }
    }

    private bool HandleLineBatchKeyDown(KeyEventArgs e)
    {
        if (LinesScroll.Visibility != Visibility.Visible) return false;
        if (rangeDeleteMode)
        {
            if (e.Key == Key.Escape)
            {
                StepExitLineRangeMode();
                e.Handled = true;
                return true;
            }
            if (e.Key == Key.Delete && Keyboard.FocusedElement is not TextBoxBase && rangeStartLineId != null && rangeEndLineId != null)
            {
                DeleteSelectedRangeLines();
                e.Handled = true;
                return true;
            }
            return false;
        }
        if (!lineBatchMode) return false;
        if (e.Key == Key.Escape)
        {
            StepExitLineBatchMode();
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

    private void AudioTrimAfter_Click(object sender, RoutedEventArgs e)
    {
        var pos = audioPlayer.IsLoaded ? audioPlayer.PositionSeconds : AudioSlider.Value;
        var anchor = ResolveAnchorLineForTime(pos);
        if (anchor != null)
            _ = OpenTrimAfterDialog(anchor.T, anchor.Id, anchor.Who, anchor.Time, defaultTrimAudio: currentAudioPath != null);
        else
            _ = OpenTrimAfterDialog(pos, null, null, null, defaultTrimAudio: currentAudioPath != null);
    }

    private void ConfirmTrimFromLine(LineVM vm) =>
        _ = OpenTrimAfterDialog(vm.T, vm.Id, vm.Who, vm.Time, defaultTrimAudio: currentAudioPath != null);

    private void TrimAfterLine(LineVM vm) => ConfirmTrimFromLine(vm);

    private async Task OpenTrimAfterDialog(
        double cutoffSeconds,
        string? anchorLineId,
        string? anchorSpeaker,
        string? anchorTimeLabel,
        bool defaultTrimAudio)
    {
        if (trimmingAudio || selected is not { } id || model.Store.Snapshot(id) is not { } s) return;

        var folder = model.Store.SessionFolder(id);
        var audioFile = AudioArchive.FindAudioFile(folder);
        var canTrimAudio = id != model.LiveSessionId && audioFile != null;
        if (canTrimAudio && audioFile != null && !audioPlayer.IsLoaded)
            audioPlayer.Load(audioFile);

        var audioDur = canTrimAudio && audioPlayer.IsLoaded ? audioPlayer.DurationSeconds : 0;

        var choice = TrimAfterWindow.Ask(
            this,
            s.Lines,
            cutoffSeconds,
            anchorLineId,
            anchorSpeaker,
            anchorTimeLabel,
            canTrimAudio,
            audioDur,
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

        ResetLineDeleteModes();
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
        AudioTrimBtn.IsEnabled = enabled && selected != model.LiveSessionId && (lines.Count > 0 || currentAudioPath != null);
        AudioDeleteBtn.IsEnabled = enabled;
        AudioPlayBtn.IsEnabled = enabled;
    }
}
