using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using HuiYi.Localization;

namespace HuiYi.Mac;

/// The sidebar: groups, the archive, merging (the Windows app's MainWindow.Library and .GroupExport).
public partial class RecordsWindow
{
    private int archiveScope;
    private readonly Dictionary<string, bool> expandedGroups = [];
    private List<SessionGroupNode> treeGroups = [];
    private string treeQuery = "";
    private int treeScope;
    private bool mergeMode;
    private readonly HashSet<string> mergeCheckedIds = new(StringComparer.Ordinal);
    /// Meetings picked with ⌘-click or Shift-click for a batch move or archive, and the row the next
    /// Shift-click extends from.
    private readonly HashSet<string> multiIds = new(StringComparer.Ordinal);
    private string? anchorId;

    private void ClearMultiSelection()
    {
        if (multiIds.Count == 0 && anchorId == null) return;
        multiIds.Clear();
        anchorId = null;
        foreach (var row in treeGroups.SelectMany(g => g.Children))
        {
            row.IsMultiSelected = false;
            row.IsBatchSelecting = false;
        }
    }

    /// ⌘/Shift-clicks on a meeting row are seen before the tree selects it; Esc drops the pick.
    private void HookMeetingSelection()
    {
        SessionList.AddHandler(PointerPressedEvent, SessionList_PointerPressed, RoutingStrategies.Tunnel);
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key != Key.Escape || anchorId == null) return;
            ClearMultiSelection();
            e.Handled = true;
        }, RoutingStrategies.Tunnel);
    }

    private void SessionList_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        var button = e.GetCurrentPoint(SessionList).Properties;
        if (!button.IsLeftButtonPressed && !button.IsRightButtonPressed) return;
        for (var node = e.Source as Avalonia.Visual; node != null && node != SessionList; node = node.GetVisualParent())
        {
            // The ⋯ button, the merge check box and the group's arrow keep their own clicks.
            if (node is Button or CheckBox or Avalonia.Controls.Primitives.ToggleButton) return;
            if (node is not TreeViewItem { DataContext: SessionRow row }) continue;
            // A right-click on the pick opens the batch menu without opening that one meeting.
            if (button.IsRightButtonPressed) e.Handled = multiIds.Count >= 2 && multiIds.Contains(row.Id);
            else e.Handled = ApplyMeetingSelection(row, e.KeyModifiers);
            return;
        }
    }

    /// The platform's command key (⌘ on a Mac) toggles a meeting, Shift picks the visible rows from
    /// the last one picked (or the one open). True when the click was taken for the pick, so the
    /// tree doesn't open the meeting.
    private bool ApplyMeetingSelection(SessionRow row, KeyModifiers modifiers)
    {
        if (mergeMode) return false;
        // ⌘ whatever the platform settings say (the off-screen snapshot's say Ctrl, which a Mac keeps for right-click).
        var command = (Avalonia.Application.Current?.PlatformSettings?.HotkeyConfiguration.CommandModifiers ?? 0) | KeyModifiers.Meta;
        var toggle = (modifiers & command) != 0;
        var range = modifiers.HasFlag(KeyModifiers.Shift);
        if (!toggle && !range)
        {
            ClearMultiSelection();
            return false;
        }
        var live = model.Store.LiveId;
        if (row.Id == live) return true;
        if (range)
        {
            // Rows in folded groups are left out: nothing is picked without being seen.
            var visible = treeGroups.Where(group => group.IsExpanded).SelectMany(group => group.Children).ToList();
            var end = visible.FindIndex(r => r.Id == row.Id);
            if (end < 0) return true;
            var start = visible.FindIndex(r => r.Id == anchorId);
            if (start < 0) start = visible.FindIndex(r => r.Id == selected);
            if (start < 0) start = end;
            anchorId = visible[start].Id;
            multiIds.Clear();
            for (var i = Math.Min(start, end); i <= Math.Max(start, end); i++)
                if (visible[i].Id != live) multiIds.Add(visible[i].Id);
        }
        else
        {
            // The meeting open in the details joins the selection, but only when it is on screen: a
            // row in a folded group is never picked up without being seen (as Shift leaves them out).
            if (anchorId == null && selected is { } current && current != live
                && treeGroups.Any(group => group.IsExpanded && group.Children.Any(r => r.Id == current)))
                multiIds.Add(current);
            if (!multiIds.Add(row.Id)) multiIds.Remove(row.Id);
            anchorId = row.Id;
        }
        SyncRowCheckState(treeGroups.SelectMany(g => g.Children));
        return true;
    }

    private void SyncRowCheckState(IEnumerable<SessionRow> rows)
    {
        var live = model.Store.LiveId;
        if (multiIds.Count > 0 || anchorId != null)
        {
            // Picked meetings that left the list (deleted, filtered, now live) drop out of the pick.
            var eligible = rows.Where(row => row.Id != live).Select(row => row.Id).ToHashSet(StringComparer.Ordinal);
            multiIds.IntersectWith(eligible);
            if (anchorId != null && !eligible.Contains(anchorId)) anchorId = null;
        }
        foreach (var row in rows)
        {
            row.IsBatchSelecting = !mergeMode && anchorId != null;
            row.IsMultiSelected = !mergeMode && multiIds.Contains(row.Id);
            var canCheck = mergeMode && row.Id != live;
            row.CheckVisible = canCheck;
            row.IsChecked = canCheck && mergeCheckedIds.Contains(row.Id);
        }
        UpdateMergeBar();
    }

    private void UpdateMergeBar()
    {
        // Drop any checked ids that were deleted or became live.
        mergeCheckedIds.RemoveWhere(id => id == model.Store.LiveId || model.Store.Get(id) == null);
        MergeBar.IsVisible = mergeMode;
        var count = mergeCheckedIds.Count;
        UiText.Set(MergeCountText, TextBlock.TextProperty, () => L.F("已选 {0} 场", count));
        MergeConfirmBtn.IsEnabled = count >= 2;
        MergeModeBtn.Foreground = mergeMode ? Palette.Primary : Palette.Grey;
    }

    private void SetMergeMode(bool enabled, string? precheckId = null)
    {
        ClearMultiSelection();
        mergeMode = enabled;
        mergeCheckedIds.Clear();
        if (enabled && !string.IsNullOrEmpty(precheckId) && precheckId != model.Store.LiveId) mergeCheckedIds.Add(precheckId);
        SyncRowCheckState(treeGroups.SelectMany(g => g.Children));
    }

    private void MergeMode_Click(object? sender, RoutedEventArgs e) => SetMergeMode(!mergeMode);

    private void CancelMergeMode_Click(object? sender, RoutedEventArgs e) => SetMergeMode(false);

    private void RowCheck_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox { DataContext: SessionRow row } cb) return;
        if (cb.IsChecked == true && row.Id != model.Store.LiveId) mergeCheckedIds.Add(row.Id);
        else mergeCheckedIds.Remove(row.Id);
        UpdateMergeBar();
        e.Handled = true;
    }

    private void MergeSelected_Click(object? sender, RoutedEventArgs e) => _ = MergeChecked();

    private bool mergingMeetings;

    private async Task MergeChecked()
    {
        if (mergingMeetings) return;
        var ids = mergeCheckedIds.Where(id => id != model.Store.LiveId && model.Store.Get(id) != null).ToList();
        if (ids.Count < 2) return;
        mergingMeetings = true;
        string? releasedAudioId = null;
        try
        {
            // A just-ended meeting may still have its archive open for writing.
            IsEnabled = false;
            if (model.Meeting is { } meeting) await meeting.WaitPostProcessAsync();
            await model.Store.WaitRecordingSavesAsync();
            var preview = model.Store.ComputeMergePreview(ids);
            IsEnabled = true;
            if (await MergeSessionsWindow.Ask(this, preview, model.Ai.HasKey) is not { } choice) return;

            IsEnabled = false;
            if (!choice.KeepSources && selected is { } id && ids.Contains(id))
            {
                ApplyAudioPath(null);
                releasedAudioId = id;
            }
            var merger = new HuiYi.Audio.MacAudioArchive.MeetingMerger();
            var (merged, audio) = await Task.Run(() => model.Store.MergeSessions(ids, choice.Title, merger, choice.KeepSources));
            SetMergeMode(false);
            selected = merged.Id;
            RefreshList();
            var generateNotes = choice.GenerateNotes && model.Ai.HasKey && merged.Lines.Count > 0;
            if (generateNotes)
            {
                StartGenerateNotes(merged.Id);
            }
            else
            {
                ShowDetail(merged.Id, keepTab: false);
                ShowTab(true);
            }
            model.Say(audio is MergeAudioStatus.Missing or MergeAudioStatus.GapLimitExceeded
                ? L.T("会议已合并，但新记录没有录音。")
                : generateNotes
                    ? L.F("已合并 {0} 场会议，正在生成完整 AI 纪要…", ids.Count)
                    : L.F("已合并 {0} 场会议，可点击「生成纪要」整理完整纪要", ids.Count));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Log.Debug($"merge: failed ({ex.GetType().Name})");
            if (releasedAudioId == selected && releasedAudioId != null && model.Store.Get(releasedAudioId) is { } source)
                RenderAudioSection(source);
            UiText.Set(LibraryError, TextBlock.TextProperty, () => L.T("合并失败，请检查所选会议状态后重试。"));
            LibraryError.IsVisible = true;
        }
        finally
        {
            IsEnabled = true;
            mergingMeetings = false;
        }
    }

    private IReadOnlyList<(SessionGroup Group, IReadOnlyList<SessionRow> Rows, string? ExportFolder)> OrderMeetingGroups(
        IReadOnlyList<SessionRow> rows)
    {
        var byGroup = rows.GroupBy(row => model.Store.GroupOf(row.Id) ?? "")
            .ToDictionary(group => group.Key, group => (IReadOnlyList<SessionRow>)group.ToList());
        // Rows already run newest-first. Keep 未分组 at the top even when it has no visible meetings.
        return model.Store.Groups.Prepend(new SessionGroup("", L.T("未分组")))
            .Select(group => (Group: group, Rows: byGroup.GetValueOrDefault(group.Id) ?? [],
                ExportFolder: model.Store.GroupExportFolder(group.Id)))
            .OrderBy(group => group.Group.Id.Length != 0)
            .ThenByDescending(group => group.Rows.FirstOrDefault()?.StartedAt)
            .ToArray();
    }

    private void BuildMeetingTree(IReadOnlyList<(SessionGroup Group, IReadOnlyList<SessionRow> Rows, string? ExportFolder)> groups,
        string query)
    {
        // Search folds are temporary. Capture the normal folds before entering a search, including a
        // manual toggle immediately before it. The same search keeps its folds through refreshes.
        if (treeQuery.Length == 0)
            foreach (var group in treeGroups) expandedGroups[group.Id] = group.IsExpanded;
        var sameSearch = query.Length > 0 && query == treeQuery && archiveScope == treeScope;
        var previous = sameSearch ? treeGroups.ToDictionary(group => group.Id) : null;
        bool Expanded(string id, int count)
        {
            if (query.Length == 0) return expandedGroups.GetValueOrDefault(id);
            if (count == 0) return false;
            return previous?.GetValueOrDefault(id) is { Count: > 0 } group ? group.IsExpanded : true;
        }
        treeGroups = groups.Select(entry => new SessionGroupNode(entry.Group.Id, entry.Group.Name, entry.Rows)
        {
            ExportFolder = entry.ExportFolder,
            IsExpanded = Expanded(entry.Group.Id, entry.Rows.Count),
        }).ToList();
        treeQuery = query;
        treeScope = archiveScope;
        SessionList.ItemsSource = treeGroups;
        SyncRowCheckState(treeGroups.SelectMany(g => g.Children));
    }

    /// The same groups holding the same meetings in the same order, under the same search: the rows on
    /// show take the new titles and counts, and true. Otherwise false, for a new tree.
    private bool UpdateMeetingTree(IReadOnlyList<(SessionGroup Group, IReadOnlyList<SessionRow> Rows, string? ExportFolder)> groups,
        string query)
    {
        if (query != treeQuery || archiveScope != treeScope || groups.Count != treeGroups.Count) return false;
        for (var i = 0; i < groups.Count; i++)
        {
            var node = treeGroups[i];
            var (group, children, exportFolder) = groups[i];
            if (node.Id != group.Id || node.Title != group.Name || node.Children.Count != children.Count
                || node.ExportFolder != exportFolder) return false;
            for (var j = 0; j < children.Count; j++)
                if (node.Children[j].Id != children[j].Id || node.Children[j].Archived != children[j].Archived) return false;
        }
        for (var i = 0; i < groups.Count; i++)
        {
            var children = groups[i].Rows;
            for (var j = 0; j < children.Count; j++)
            {
                treeGroups[i].Children[j].Title = children[j].Title;
                treeGroups[i].Children[j].Meta = children[j].Meta;
            }
        }
        SyncRowCheckState(treeGroups.SelectMany(g => g.Children));
        return true;
    }

    private bool InLibraryScope(Session session)
    {
        var archived = model.Store.IsArchived(session.Id);
        return archiveScope == 1 || (archiveScope == 2 ? archived : !archived);
    }

    private string LibraryMeta(string id)
    {
        var groupId = model.Store.GroupOf(id);
        var group = model.Store.Groups.FirstOrDefault(g => g.Id == groupId);
        return (group == null ? "" : " · " + group.Name) + (model.Store.IsArchived(id) ? " · " + L.T("已归档") : "");
    }

    private void RenderLibraryEmpty(string query)
    {
        UiText.Set(EmptyTitle, TextBlock.TextProperty, () => query.Length > 0 ? L.T("没有匹配的会议")
            : archiveScope == 2 ? L.T("暂无已归档会议") : L.T("还没有会议记录"));
        UiText.Set(EmptyHint, TextBlock.TextProperty, () => query.Length > 0 || archiveScope != 0
            ? L.T("试试其他关键词，或调整分组与归档范围。")
            : L.T("点左上角「开始收听」，或点菜单栏里的会译图标。会议里听到的内容会整理在这里。"));
    }

    private void LibraryScope_Checked(object? sender, RoutedEventArgs e)
    {
        if (SessionList == null || sender is not RadioButton { IsChecked: true, Tag: string value }) return;
        ClearMultiSelection();
        archiveScope = int.Parse(value, System.Globalization.CultureInfo.InvariantCulture);
        searchTimer.Stop();
        RefreshList();
    }

    private void RefreshSelectedDetails()
    {
        if (selected == null) return;
        var session = model.Store.Get(selected);
        var query = (SearchBox.Text ?? "").Trim();
        if (session != null && InLibraryScope(session) && SessionSearch.Matches(session, query))
            ShowDetail(session.Id, keepTab: true);
        else RefreshList();
    }

    private void LibraryAction(Action action)
    {
        try
        {
            action();
            LibraryError.IsVisible = false;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        {
            UiText.Set(LibraryError, TextBlock.TextProperty, () => e is IOException or UnauthorizedAccessException
                ? L.T("保存失败，请检查数据目录的写入权限后重试。") : L.T("会议或分组已变更，请重新选择。"));
            LibraryError.IsVisible = true;
        }
    }

    private void NewGroup_Click(object? sender, RoutedEventArgs e) => _ = OpenNewGroup(null);

    /// `onCreated`: what to do with the new group once the list shows it (a batch move into it).
    private async Task OpenNewGroup(string? meetingId, Action<string>? onCreated = null)
    {
        if (await GroupNameWindow.Ask(this, model.Store, meetingId) is not { } created) return;
        RefreshList();
        onCreated?.Invoke(created.Id);
    }

    // MARK: The ⋯ menu and right-click

    private void TreeMenu_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button button || button.FindAncestorOfType<TreeViewItem>() is not { } item) return;
        e.Handled = true;
        OpenTreeMenu(item.DataContext, button);
    }

    private void Tree_ContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if ((e.Source as Avalonia.Visual)?.FindAncestorOfType<TreeViewItem>(includeSelf: true) is not { } item) return;
        e.Handled = true;
        OpenTreeMenu(item.DataContext, item);
    }

    private void OpenTreeMenu(object? node, Control target)
    {
        var menu = new ContextMenu();
        if (!PopulateTreeMenu(menu, node)) return;
        menu.Open(target);
    }

    /// A picked meeting (with at least one more picked) gets the batch menu; anything else drops the
    /// pick and gets its own menu, the meeting opened in the details as before.
    private bool PopulateTreeMenu(ContextMenu menu, object? node)
    {
        if (multiIds.Count > 0) SyncRowCheckState(treeGroups.SelectMany(g => g.Children));
        if (node is SessionRow row && multiIds.Count >= 2 && multiIds.Contains(row.Id))
        {
            BatchMenu(menu, multiIds.ToArray());
            return true;
        }
        ClearMultiSelection();
        if (node is SessionRow single && model.Store.Get(single.Id) is { } session)
        {
            single.IsSelected = true;
            ShowDetail(single.Id, keepTab: false);
            MeetingMenu(menu, session);
        }
        else if (node is SessionGroupNode group) GroupMenu(menu, group);
        else return false;
        return true;
    }

    /// 已选 N 场, 移动到分组 ▸ and 归档 (恢复 when all of them are archived).
    private void BatchMenu(ContextMenu menu, string[] ids)
    {
        menu.Items.Add(new MenuItem { Header = L.F("已选 {0} 场", ids.Length), IsEnabled = false });
        var move = new MenuItem { Header = L.T("移动到分组") };
        move.Items.Add(Item("＋ " + L.T("新建分组"), () => _ = OpenNewGroup(null, group => BatchMove(ids, group))));
        move.Items.Add(new Separator());
        void AddGroup(string? groupId, string label)
        {
            var item = new MenuItem { Header = new TextBlock { Text = label, MaxWidth = 230, TextTrimming = TextTrimming.CharacterEllipsis } };
            ToolTip.SetTip(item, label);
            item.Click += (_, _) => BatchMove(ids, groupId);
            move.Items.Add(item);
        }
        AddGroup(null, L.T("未分组"));
        foreach (var group in SessionGroupOrder.ByName(model.Store.Groups)) AddGroup(group.Id, group.Name);
        menu.Items.Add(move);
        var archive = !ids.All(model.Store.IsArchived);
        menu.Items.Add(Item(archive ? L.T("归档") : L.T("恢复"), () => RunBatch(ids, eligible => model.Store.SetArchived(eligible, archive),
            archive ? "已归档 {0} 场会议" : "已恢复 {0} 场会议")));
    }

    /// Developer snapshot: the menu a right-click on `row` would open, and the meetings now picked.
    internal (ContextMenu? Menu, IReadOnlyCollection<string> Picked) TreeMenuForSnapshot(SessionRow row)
    {
        var menu = new ContextMenu();
        return (PopulateTreeMenu(menu, row) ? menu : null, multiIds.ToArray());
    }

    private void BatchMove(string[] ids, string? group) =>
        RunBatch(ids, eligible => model.Store.MoveToGroup(eligible, group), "已移动 {0} 场会议");

    /// Runs a batch change on the picked meetings (never the live one), then says how many it changed.
    private void RunBatch(string[] ids, Action<string[]> action, string feedback) => LibraryAction(() =>
    {
        var eligible = ids.Where(id => id != model.Store.LiveId).ToArray();
        if (eligible.Length == 0) return;
        action(eligible);
        RefreshList();
        model.Say(L.F(feedback, eligible.Length));
    });

    private static MenuItem Item(string header, Action click, bool enabled = true)
    {
        var item = new MenuItem { Header = header, IsEnabled = enabled };
        item.Click += (_, _) => click();
        return item;
    }

    private void GroupMenu(ContextMenu menu, SessionGroupNode node)
    {
        var group = model.Store.Groups.FirstOrDefault(g => g.Id == node.Id);
        menu.Items.Add(Item(L.T("重命名分组"), () => { if (group != null) _ = GroupNameWindow.Ask(this, model.Store, editGroup: group); }, group != null));
        if (group != null)
        {
            var folder = model.Store.GroupExportFolder(group.Id);
            menu.Items.Add(Item(L.T("绑定导出文件夹…"), () => _ = BindExportFolder(group, folder)));
            menu.Items.Add(Item(L.T("取消绑定"), () => LibraryAction(() => model.Store.SetGroupExportFolder(group.Id, null)), folder != null));
        }
        var occupied = group != null && model.Store.GroupHasMeetings(group.Id);
        var delete = Item(L.T("删除分组"), async () =>
        {
            if (group != null && await Dialog.Confirm(this, L.T("删除分组"), L.F("删除分组「{0}」？", group.Name), L.T("删除"), danger: true))
                LibraryAction(() => model.Store.DeleteGroup(group.Id));
        }, group != null && !occupied);
        if (occupied) ToolTip.SetTip(delete, L.T("请先移出或删除分组内的会议（含归档）。"));
        menu.Items.Add(delete);
    }

    private async Task BindExportFolder(SessionGroup group, string? current)
    {
        var options = new FolderPickerOpenOptions { Title = L.T("绑定导出文件夹…"), AllowMultiple = false };
        if (current != null && Directory.Exists(current)) options.SuggestedStartLocation = await StorageProvider.TryGetFolderFromPathAsync(current);
        var picked = await StorageProvider.OpenFolderPickerAsync(options);
        if (picked.Count > 0 && picked[0].TryGetLocalPath() is { } path) LibraryAction(() => model.Store.SetGroupExportFolder(group.Id, path));
    }

    private void MeetingMenu(ContextMenu menu, Session session)
    {
        var id = session.Id;
        var isLive = id == model.Store.LiveId;
        if (!isLive)
        {
            if (mergeMode && mergeCheckedIds.Count >= 2 && mergeCheckedIds.Contains(id))
            {
                var merge = Item(L.F("合并已选的 {0} 场会议…", mergeCheckedIds.Count), () => _ = MergeChecked());
                merge.FontWeight = FontWeight.SemiBold;
                merge.Foreground = Palette.Primary;
                menu.Items.Add(merge);
            }
            else
            {
                menu.Items.Add(Item(L.T("选择并合并会议…"), () =>
                {
                    if (!mergeMode) SetMergeMode(true, precheckId: id);
                    else
                    {
                        mergeCheckedIds.Add(id);
                        SyncRowCheckState(treeGroups.SelectMany(g => g.Children));
                    }
                }));
            }
            if (!model.IsListening) menu.Items.Add(Item(L.T("继续此会议"), () => _ = ResumeSessionAsync(id)));
            menu.Items.Add(new Separator());
        }
        var currentGroup = model.Store.GroupOf(id);
        var move = new MenuItem { Header = L.T("移动到分组") };
        move.Items.Add(Item("＋ " + L.T("新建分组"), () => _ = OpenNewGroup(id)));
        move.Items.Add(new Separator());
        void AddGroup(string? groupId, string label)
        {
            var item = new MenuItem
            {
                Header = new TextBlock { Text = label, MaxWidth = 230, TextTrimming = TextTrimming.CharacterEllipsis },
                ToggleType = MenuItemToggleType.CheckBox, IsChecked = currentGroup == groupId,
            };
            ToolTip.SetTip(item, label);
            item.Click += (_, _) => LibraryAction(() => model.Store.MoveToGroup(id, groupId));
            move.Items.Add(item);
        }
        AddGroup(null, L.T("未分组"));
        foreach (var group in SessionGroupOrder.ByName(model.Store.Groups)) AddGroup(group.Id, group.Name);
        menu.Items.Add(move);
        menu.Items.Add(new Separator());
        var archived = model.Store.IsArchived(id);
        menu.Items.Add(Item(archived ? L.T("恢复") : L.T("归档"), () => LibraryAction(() => model.Store.SetArchived(id, !archived)), !isLive));
        menu.Items.Add(new Separator());
        var delete = Item(L.T("删除"), () => DeleteSession(id), !isLive);
        delete.Foreground = Palette.Solid(0xD5, 0x48, 0x4D);
        menu.Items.Add(delete);
    }
}
