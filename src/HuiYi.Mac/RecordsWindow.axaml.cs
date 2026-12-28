using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using HuiYi.Localization;

namespace HuiYi.Mac;

/// The meeting records (the Windows app's MainWindow): every meeting with its notes and bilingual
/// transcript. Rename, write the notes again, export, merge, ask, delete.
public partial class RecordsWindow : Window
{
    private readonly MacAppModel model;
    private readonly ObservableCollection<LineVM> lines = [];
    private string? selected;
    private string? revealedLiveId;
    private bool refreshingList;
    private int searchRevision;
    /// A search hit: in the notes, one of their text blocks; in the transcript (whose lines are only
    /// made while in view), the line and which of its two texts.
    private sealed record SearchMatch(SelectableTextBlock? Box, int Line = -1, bool InDst = false)
    {
        public bool Notes => Box != null;
    }
    private readonly List<SearchMatch> searchMatches = [];
    private int searchIndex = -1;
    private string appliedQuery = "";
    private string? appliedSession;
    private readonly DispatcherTimer searchTimer = new() { Interval = TimeSpan.FromMilliseconds(180) };
    /// While a meeting runs the store changes several times a second: the list follows at most once a
    /// second, and not while minimised (the Windows app's issue #1).
    private readonly DispatcherTimer listTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private DateTime listShown;
    private bool listPending;
    /// What the notes on show were built from: unchanged, they aren't built again.
    private string? notesKey;
    private string? waitingNotesSessionId;
    private int glossaryRevision;
    private readonly MacAudioPlayer audioPlayer = new();
    private readonly DispatcherTimer audioTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private string? currentAudioPath;
    private bool draggingAudioSlider;

    public RecordsWindow() : this(null!) { }

    public RecordsWindow(MacAppModel model)
    {
        this.model = model;
        InitializeComponent();
        if (model == null) return;
        searchTimer.Tick += (_, _) => { searchTimer.Stop(); RefreshList(); };
        listTimer.Tick += (_, _) => { listTimer.Stop(); RefreshList(); };
        audioTimer.Tick += (_, _) => RefreshAudioBar();
        audioPlayer.StateChanged += () => Dispatcher.UIThread.Post(RefreshAudioBar);
        UiText.Set(this, TitleProperty, () => L.F("{0} · 会议记录", Brand.Name));
        Icon = Icons.Window();
        Logo.Source = Icons.Mark(52, false);
        // The Aa slider at the current size from the start: a slider first shown at 0 is pulled up to
        // its minimum, and that change would be taken for the user's.
        TextSize_Click(null, new RoutedEventArgs());
        LinesList.ItemsSource = lines;
        LinesList.Tag = "";
        HookAudioSlider();
        HookMeetingSelection();
        L.Changed += Refresh;
        void StoreChanged() => Dispatcher.UIThread.Post(RequestList);
        void StateChanged() => Dispatcher.UIThread.Post(() => { Refresh(); RefreshSelectedDetails(); });
        void GlossaryChanged() => Dispatcher.UIThread.Post(() => { glossaryRevision++; RefreshSelectedDetails(); });
        void ThemeChanged() => Dispatcher.UIThread.Post(() => { notesKey = null; RefreshThemeToggle(); RefreshSelectedDetails(); });
        model.Store.Changed += StoreChanged;
        model.StateChanged += StateChanged;
        model.NotesChanged += OnNotesChanged;
        model.CleanupChanged += OnCleanupChanged;
        model.Glossary.Changed += GlossaryChanged;
        model.GlossaryReview.Changed += GlossaryChanged;
        Palette.ThemeChanged += ThemeChanged;
        // Deletes also come from the command-line tool: let go of the audio before, refresh after.
        void BeforeDelete(IReadOnlyList<string> ids) { if (selected != null && ids.Contains(selected)) ApplyAudioPath(null); }
        void AfterDelete()
        {
            if (selected != null && model.Store.Get(selected) == null) selected = null;
            RefreshList();
        }
        model.MeetingsDeleting += BeforeDelete;
        model.MeetingsDeleted += AfterDelete;
        Closed += (_, _) =>
        {
            searchTimer.Stop();
            listTimer.Stop();
            audioTimer.Stop();
            audioPlayer.Dispose();
            L.Changed -= Refresh;
            model.Store.Changed -= StoreChanged;
            model.StateChanged -= StateChanged;
            model.NotesChanged -= OnNotesChanged;
            model.CleanupChanged -= OnCleanupChanged;
            model.Glossary.Changed -= GlossaryChanged;
            model.GlossaryReview.Changed -= GlossaryChanged;
            Palette.ThemeChanged -= ThemeChanged;
            model.MeetingsDeleting -= BeforeDelete;
            model.MeetingsDeleted -= AfterDelete;
        };
        PropertyChanged += (_, e) =>
        {
            if (e.Property == WindowStateProperty && WindowState != WindowState.Minimized && listPending) RefreshList();
        };
        Refresh();
    }

    public void Refresh()
    {
        AppName.Text = Brand.Name;
        UiText.Set(ListenBtn, ContentControl.ContentProperty, () => model.IsListening ? L.T("● 收听中 · 点击结束") : L.T("开始收听"));
        ListenBtn.Classes.Set("primary", !model.IsListening);
        ListenBtn.Classes.Set("onair", model.IsListening);
        LiveBtn.IsVisible = model.IsListening;
        TranslateOn.IsChecked = model.Settings.TranslationOn;
        RefreshThemeToggle();
        RefreshListeningProject();
        RequestList();
    }

    /// The list and details again, soon: now if they were last drawn over a second ago, else once
    /// that second is up; when the window is minimised, as it comes back.
    private void RequestList()
    {
        listPending = true;
        if (WindowState == WindowState.Minimized || listTimer.IsEnabled) return;
        var wait = listShown + TimeSpan.FromSeconds(1) - DateTime.Now;
        if (wait <= TimeSpan.Zero) RefreshList();
        else
        {
            listTimer.Interval = wait;
            listTimer.Start();
        }
    }

    private void Live_Click(object? sender, RoutedEventArgs e) => App.Instance.ShowLive();
    private void Templates_Click(object? sender, RoutedEventArgs e) =>
        App.Instance.OpenTemplates(selected is { } id ? model.TemplateFor(model.Store.Get(id)).Id : null);
    private void Glossary_Click(object? sender, RoutedEventArgs e) =>
        App.Instance.OpenGlossary(selected is { } id ? model.Store.GroupOf(id) : null);
    private void StickyNotes_Click(object? sender, RoutedEventArgs e) => App.Instance.OpenStickyNotes();
    private void Settings_Click(object? sender, RoutedEventArgs e) => App.Instance.OpenSettings();

    private void ThemeToggle_Click(object? sender, RoutedEventArgs e) =>
        model.SetTheme(Palette.IsDark ? AppTheme.Light : AppTheme.Dark);

    private void RefreshThemeToggle()
    {
        ThemeToggleBtn.Content = Palette.IsDark ? "☀" : "🌙";
        ToolTip.SetTip(ThemeToggleBtn, Palette.IsDark ? L.T("切换浅色外观") : L.T("切换深色外观"));
    }

    private void Translate_Click(object? sender, RoutedEventArgs e) => model.SetTranslation(TranslateOn.IsChecked == true);

    private void RefreshList()
    {
        listTimer.Stop();
        listPending = false;
        listShown = DateTime.Now;
        RefreshListeningProject();
        RefreshTodoBadge();
        var q = (SearchBox.Text ?? "").Trim();
        var liveId = model.Store.LiveId;
        if (liveId == null) revealedLiveId = null;
        var rows = model.Store.All
            .Where(InLibraryScope)
            .Where(s => SessionSearch.Matches(s, q) || (q.Length > 0 && s.DisplayTitle.Contains(q, StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(s => s.StartedAt)
            .Select(s => new SessionRow(s.Id, (s.Id == liveId ? "● " : "") + s.DisplayTitle,
                L.F("{0:MM-dd HH:mm} · {1} · {2} 句", s.StartedAt.ToLocalTime(), Minutes(s), s.Lines.Count))
                { Archived = model.Store.IsArchived(s.Id), StartedAt = s.StartedAt })
            .ToList();
        var groups = OrderMeetingGroups(rows);
        var keep = selected;
        refreshingList = true;
        // Only counts and titles changed (a meeting running): those rows change in place. A new tree
        // would build every row again and drop the scroll position.
        if (!UpdateMeetingTree(groups, q)) BuildMeetingTree(groups, q);
        EmptyText.IsVisible = rows.Count == 0;
        RenderLibraryEmpty(q);
        var shown = treeGroups.SelectMany(g => g.Children).ToList();
        var liveGroup = liveId != null && liveId != revealedLiveId
            ? treeGroups.FirstOrDefault(group => group.Children.Any(r => r.Id == liveId)) : null;
        var newLive = liveGroup?.Children.First(r => r.Id == liveId);
        var newestId = rows.FirstOrDefault()?.Id;
        var row = newLive ?? shown.FirstOrDefault(r => r.Id == keep) ?? shown.FirstOrDefault(r => r.Id == newestId);
        if (row == null)
        {
            selected = null;
            lines.Clear();
            refreshingList = false;
            searchRevision++;
            ClearHighlights();
            searchMatches.Clear();
            SearchNavigation.IsVisible = false;
            Detail.IsVisible = false;
            return;
        }
        // An ongoing meeting is revealed once; opening the newest saved record need not unfold it.
        if (liveGroup != null)
        {
            revealedLiveId = liveId;
            ClearMultiSelection();
            liveGroup.IsExpanded = true;
            Dispatcher.UIThread.Post(() =>
            {
                if (selected == row.Id)
                    SessionList.GetVisualDescendants().OfType<TreeViewItem>()
                        .FirstOrDefault(item => ReferenceEquals(item.DataContext, row))?.BringIntoView();
            }, DispatcherPriority.Loaded);
        }
        row.IsSelected = true;
        refreshingList = false;
        ShowDetail(row.Id, keepTab: true);
    }

    private static string Minutes(Session s)
    {
        var m = (int)Math.Round(s.Duration.TotalMinutes);
        return m < 1 ? L.T("不到 1 分钟") : L.F("{0} 分钟", m);
    }

    private void Session_Selected(object? sender, SelectionChangedEventArgs e)
    {
        if (!refreshingList && e.AddedItems.Count > 0 && e.AddedItems[0] is SessionRow r && r.Id != selected) ShowDetail(r.Id, keepTab: false);
    }

    private async void Snip_Click(object? sender, RoutedEventArgs e)
    {
        if (selected is not { } id) return;
        await model.Snip(id, Hide, () =>
        {
            Show();
            Activate();
        });
        if (selected == id) ShowDetail(id, keepTab: true);
    }

    private async void Import_Click(object? sender, RoutedEventArgs e)
    {
        var window = new MediaImportWindow(model);
        await window.ShowDialog(this);
        if (window.ImportedId is not { } id) return;
        Refresh();
        ShowSession(id, notes: false);
    }

    /// Opens a meeting, as from the to-do centre or the panel's 查看纪要.
    public void ShowSession(string id, bool notes) => ShowSession(id, notes ? RecordsTab.Notes : RecordsTab.Lines);

    public void ShowSession(string id, RecordsTab tab)
    {
        if (model.Store.Get(id) is not { } s) return;
        if (!InLibraryScope(s))
        {
            ActiveScope.IsChecked = false;
            archiveScope = 1;
        }
        selected = id;
        SearchBox.Text = "";
        RefreshList();
        ShowTab(tab);
    }

    /// Searches at once (the snapshot's 网关), without waiting for typing to pause.
    public void SearchFor(string query)
    {
        SearchBox.Text = query;
        searchTimer.Stop();
        RefreshList();
    }

    private void ShowDetail(string id, bool keepTab)
    {
        var s = model.Store.Get(id);
        if (s == null) { Detail.IsVisible = false; return; }
        var switched = selected != id;
        if (switched) LibraryError.IsVisible = false;
        selected = id;
        Detail.IsVisible = true;
        EmptyText.IsVisible = false;
        if (!TitleBox.IsFocused) TitleBox.Text = s.DisplayTitle;
        if (!UserNotesBox.IsFocused) UserNotesBox.Text = s.UserNotes ?? "";
        var starred = s.Lines.Count(l => l.Starred == true);
        UserNotesStarBadge.IsVisible = starred > 0;
        if (starred > 0) UiText.Set(UserNotesStarText, TextBlock.TextProperty, () => L.F("★ {0} 句已标星", starred));
        UserNotesSavedHint.Foreground = Palette.Grey2;
        UiText.Set(UserNotesSavedHint, TextBlock.TextProperty, () => L.T("AI 整理纪要时会优先纳入"));
        UiText.Set(MetaText, TextBlock.TextProperty, () => L.F("{0:yyyy年M月d日 HH:mm} · 时长 {1} · {2} 句{3}", s.StartedAt.ToLocalTime(), Minutes(s), s.Lines.Count,
            s.Id == model.LiveSessionId ? " · 正在记录" : "") + LibraryMeta(s.Id));
        ToolTip.SetTip(MetaText, MetaText.Text);
        if (switched) lines.Clear();
        var displayMode = model.SpeakerDisplayFor(s);
        if (model.Store.Snapshot(id) is { } snap)
        {
            RenderAudioSection(snap);
            LineVM.Sync(lines, snap, displayMode: displayMode, canReplay: currentAudioPath != null);
            RenderSpeakers(snap);
            RenderSnapshots(snap);
        }
        RenderSpeakerDisplayBox(s);
        RenderTemplateBox(s);
        var generating = model.Notes.GeneratingId == id;
        var notesErr = !generating && model.Notes.LastFailedId == id ? model.Notes.LastError : null;
        UiText.Set(NotesBtn, ContentControl.ContentProperty, () => generating ? L.T("整理中…") : s.Notes is { IsEmpty: false } ? L.T("重新整理纪要") : L.T("生成纪要"));
        NotesBtn.IsEnabled = !generating && s.Id != model.LiveSessionId;
        ResumeBtn.IsVisible = s.Id != model.LiveSessionId && !model.IsListening;
        InsertLinesBtn.IsEnabled = s.Id != model.LiveSessionId;
        ToolTip.SetTip(NotesBtn, generating ? L.T("AI 正在通读整场会议…") : s.Notes?.UpdatedAt is { } at ? L.F("纪要更新于 {0:M月d日 HH:mm}", at.ToLocalTime()) : null);
        var names = SpeakerLabels.Names(s);
        var builtIn = model.TemplateFor(s).BuiltIn;
        var key = string.Join("|", s.Id, model.Store.GroupOf(s.Id), L.Language, Palette.IsDark, model.Ai.HasKey, generating, notesErr ?? "", glossaryRevision, builtIn, displayMode,
            model.TemplateFor(s).Id,
            string.Join(",", names.OrderBy(n => n.Key).Select(n => $"{n.Key}={n.Value}")),
            s.Notes is { IsEmpty: false } ? System.Text.Json.JsonSerializer.Serialize(s.Notes) : "");
        if (key != notesKey || NotesHost.Content == null)
        {
            notesKey = key;
            NotesHost.Content = BuildNotesContent(s, generating, notesErr, names, builtIn, displayMode);
        }
        RenderCleaned(id, switched, displayMode);
        if (!keepTab && switched) ShowTab(s.Notes is { IsEmpty: false });
        QueueSearch();
    }

    private Control BuildNotesContent(Session s, bool generating, string? notesErr, Dictionary<int, string> names, bool builtIn, SpeakerDisplayMode displayMode)
    {
        if (s.Notes is { IsEmpty: false } n)
        {
            var context = model.GlossaryFor(s.Id);
            var view = model.Glossary.ScopeView(context.Template, context.Project);
            var review = GlossaryReview.ReviewTerms(n).ToDictionary(t => t.Name,
                t => model.GlossaryReview.Resolve(s.Id, t, context, model.Glossary, view), StringComparer.OrdinalIgnoreCase);
            TermReviewItem? Resolve(NoteTerm term) => review.GetValueOrDefault(term.Name.Trim());
            var rendered = TextHighlight.MakeSelectable(NotesRenderer.Build(n, s.StartedAt, 14, cards: true, names: names, localizeHeadings: builtIn,
                termExtra: term => TermReviewButton(s.Id, term, Resolve(term)), displayMode: displayMode,
                termAction: () => ReviewButton(s.Id), foldTerm: term => Resolve(term)?.Status == TermReviewStatus.Known));
            if (!generating && string.IsNullOrEmpty(notesErr)) return rendered;
            return new StackPanel { Children = { NotesStatusBanner(generating, notesErr), rendered } };
        }
        if (generating)
        {
            var stack = new StackPanel();
            stack.Children.Add(new TextBlock { Text = L.T("AI 正在通读整场会议，整理完整纪要…"), FontSize = 13.5, FontWeight = FontWeight.SemiBold, Foreground = Palette.Primary });
            stack.Children.Add(new ProgressBar { IsIndeterminate = true, Height = 4, Margin = new Thickness(0, 10, 0, 8) });
            stack.Children.Add(new TextBlock { Classes = { "helper" }, FontSize = 12.5, TextWrapping = TextWrapping.Wrap, Text = L.T("较长的会议可能需要 10 ~ 40 秒，完成后会自动显示在这里。") });
            return new Border { Classes = { "panel" }, CornerRadius = new CornerRadius(12), Child = stack };
        }
        if (!string.IsNullOrEmpty(notesErr)) return NotesStatusBanner(false, notesErr);
        var empty = new StackPanel();
        empty.Children.Add(UiText.Bind(new TextBlock { Classes = { "helper" }, FontSize = 13, TextWrapping = TextWrapping.Wrap },
            (TextBlock.TextProperty, () => model.Ai.HasKey ? L.T("这场会议还没有纪要，点击下方或右上角「生成纪要」即可开始整理。")
                : L.T("在「设置 › AI 服务」里接入一个大模型后可以生成纪要。完整的双语内容在「逐字稿」里。"))));
        if (s.Id != model.LiveSessionId)
        {
            var btn = new Button { Content = model.Ai.HasKey ? L.T("生成纪要") : L.T("去配置 AI 服务"), Classes = { "primary" }, Padding = new Thickness(16, 6), Margin = new Thickness(0, 12, 0, 0) };
            btn.Click += Generate_Click;
            empty.Children.Add(btn);
        }
        return new Border { Classes = { "panel" }, CornerRadius = new CornerRadius(12), Child = empty };
    }

    private Border NotesStatusBanner(bool generating, string? notesErr)
    {
        var stack = new StackPanel();
        if (generating)
        {
            stack.Children.Add(new TextBlock { Text = L.T("AI 正在重新整理整场会议纪要…"), FontSize = 13, FontWeight = FontWeight.SemiBold, Foreground = Palette.Primary });
            stack.Children.Add(new ProgressBar { IsIndeterminate = true, Height = 4, Margin = new Thickness(0, 8, 0, 0) });
            return new Border
            {
                Background = Palette.PrimarySoft, BorderBrush = Palette.LineStrong, BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10), Padding = new Thickness(14, 10), Margin = new Thickness(0, 0, 0, 12), Child = stack,
            };
        }
        stack.Children.Add(new TextBlock { Text = L.T("纪要生成未完成"), FontSize = 13, FontWeight = FontWeight.SemiBold, Foreground = Palette.Warn });
        stack.Children.Add(new TextBlock { Text = notesErr ?? L.T("纪要这次没刷新"), FontSize = 12.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 10) });
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var retry = new Button { Content = L.T("重试生成"), Classes = { "primary" }, Padding = new Thickness(14, 5) };
        retry.Click += Generate_Click;
        actions.Children.Add(retry);
        if (model.Notes.Status is NotesEngine.State.NoKey or NotesEngine.State.InvalidKey)
        {
            var cfg = new Button { Content = L.T("检查 AI 服务设置"), Padding = new Thickness(12, 5) };
            cfg.Click += (_, _) => App.Instance.OpenSettings(1);
            actions.Children.Add(cfg);
        }
        stack.Children.Add(actions);
        return new Border
        {
            Background = Palette.WarnSoft, BorderBrush = Palette.WarnBorder, BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10), Padding = new Thickness(14, 10), Margin = new Thickness(0, 0, 0, 12), Child = stack,
        };
    }

    private void OnNotesChanged() => Dispatcher.UIThread.Post(() =>
    {
        if (waitingNotesSessionId is { } waiting && model.Notes.GeneratingId != waiting)
        {
            waitingNotesSessionId = null;
            if (model.Notes.LastFailedId == waiting && !string.IsNullOrWhiteSpace(model.Notes.LastError)) model.Say(model.Notes.LastError);
        }
        RefreshSelectedDetails();
    });

    // MARK: Other windows

    private SpeakersWindow? speakersWindow;
    private AskMeetingWindow? askWindow;
    private TodoCenterWindow? todoWindow;

    private void Todos_Click(object? sender, RoutedEventArgs e)
    {
        if (todoWindow is { IsVisible: true })
        {
            todoWindow.Activate();
            return;
        }
        todoWindow = new TodoCenterWindow(model, id =>
        {
            ShowSession(id, notes: true);
            Activate();
        });
        todoWindow.Closed += (_, _) => todoWindow = null;
        todoWindow.Show(this);
    }

    private void RefreshTodoBadge()
    {
        var pending = TodoCenter.Collect(model.Store).Count(t => !t.Done);
        TodoBadge.IsVisible = pending > 0;
        if (pending > 0) TodoBadgeText.Text = pending > 99 ? "99+" : pending.ToString();
    }

    private void AskMeeting_Click(object? sender, RoutedEventArgs e)
    {
        if (selected == null) return;
        if (askWindow is { IsVisible: true } open && open.SessionId == selected)
        {
            open.Activate();
            return;
        }
        askWindow?.Close();
        askWindow = new AskMeetingWindow(model, selected);
        askWindow.Show(this);
    }

    private void RenderSpeakers(Session session)
    {
        var voices = SpeakerLabels.VoiceNumbers(session);
        SpeakersPanel.IsVisible = voices.Count > 0;
        UiText.Set(SpeakersCount, TextBlock.TextProperty, () => L.F("发言人 · {0} 人", voices.Count));
        var names = SpeakerLabels.Names(session);
        var mode = model.SpeakerDisplayFor(session);
        UiText.Set(SpeakersPreview, TextBlock.TextProperty, () => string.Join(" · ", voices.OrderBy(v => v.Value).Take(3)
            .Select(v => SpeakerLabels.Format(v.Value, names.GetValueOrDefault(v.Value), mode, num => L.F("发言人 {0}", num))))
            + (voices.Count > 3 ? $"  +{voices.Count - 3}" : ""));
    }

    private void Speakers_Click(object? sender, RoutedEventArgs e)
    {
        if (selected == null) return;
        if (speakersWindow is { IsVisible: true } open && open.SessionId == selected)
        {
            open.Activate();
            return;
        }
        speakersWindow?.Close();
        speakersWindow = new SpeakersWindow(model, selected);
        speakersWindow.Show(this);
    }

    // MARK: Tabs and search

    public void ShowTab(bool notes) => ShowTab(notes ? RecordsTab.Notes : RecordsTab.Lines);

    public void ShowTab(RecordsTab tab)
    {
        TabNotes.IsChecked = tab == RecordsTab.Notes;
        TabCleaned.IsChecked = tab == RecordsTab.Cleaned;
        TabLines.IsChecked = tab == RecordsTab.Lines;
        ApplyTab(tab);
    }

    private void Tab_Checked(object? sender, RoutedEventArgs e)
    {
        if (NotesScroll == null || sender is not RadioButton { IsChecked: true }) return;
        // The tab just picked, not the others' state: they are unchecked only after this event.
        ApplyTab(sender == TabNotes ? RecordsTab.Notes : sender == TabCleaned ? RecordsTab.Cleaned : RecordsTab.Lines);
    }

    /// The 整理稿 sits in the transcript's panel in place of its lines, so the replay bar serves both.
    private void ApplyTab(RecordsTab tab)
    {
        var cleaned = tab == RecordsTab.Cleaned;
        NotesScroll.IsVisible = tab == RecordsTab.Notes;
        LinesScroll.IsVisible = tab != RecordsTab.Notes;
        LinesHeader.IsVisible = LinesList.IsVisible = tab == RecordsTab.Lines;
        CleanedHeader.IsVisible = CleanedScroll.IsVisible = cleaned;
    }

    private void Search_Changed(object? sender, TextChangedEventArgs e)
    {
        ClearMultiSelection();
        searchTimer.Stop();
        if ((SearchBox.Text ?? "").Trim().Length == 0) RefreshList();
        else searchTimer.Start();
    }

    private void QueueSearch()
    {
        var revision = ++searchRevision;
        Dispatcher.UIThread.Post(() =>
        {
            if (revision != searchRevision) return;
            var query = (SearchBox.Text ?? "").Trim();
            var relocate = query != appliedQuery || selected != appliedSession;
            var previous = searchIndex;
            appliedQuery = query;
            appliedSession = selected;
            searchMatches.Clear();
            searchIndex = -1;
            if (query.Length == 0)
            {
                ClearHighlights();
                SearchNavigation.IsVisible = false;
                return;
            }
            foreach (var box in TextHighlight.Boxes(NotesHost))
                for (var n = TextHighlight.Apply(box, query); n > 0; n--) searchMatches.Add(new SearchMatch(box));
            // The transcript is searched in its lines' text, not in boxes: most of them aren't made.
            for (var i = 0; i < lines.Count; i++)
            {
                for (var n = TextHighlight.Count(lines[i].Src, query); n > 0; n--) searchMatches.Add(new SearchMatch(null, i, false));
                if (lines[i].HasDst) for (var n = TextHighlight.Count(lines[i].Dst, query); n > 0; n--) searchMatches.Add(new SearchMatch(null, i, true));
            }
            LinesList.Tag = query;
            SearchNavigation.IsVisible = true;
            if (searchMatches.Count > 0 && relocate) MoveSearch(1);
            else
            {
                searchIndex = searchMatches.Count == 0 ? -1 : Math.Clamp(previous, 0, searchMatches.Count - 1);
                SearchCount.Text = searchMatches.Count == 0 ? "0 / 0" : $"{searchIndex + 1} / {searchMatches.Count}";
            }
        }, DispatcherPriority.Loaded);
    }

    private void MoveSearch(int direction)
    {
        if (searchMatches.Count == 0) return;
        searchIndex = (searchIndex + direction + searchMatches.Count) % searchMatches.Count;
        var match = searchMatches[searchIndex];
        ShowTab(match.Notes);
        if (match.Box is { } box) Dispatcher.UIThread.Post(() => box.BringIntoView(), DispatcherPriority.Loaded);
        else if (match.Line >= 0 && match.Line < lines.Count) Dispatcher.UIThread.Post(() => LinesList.ScrollIntoView(match.Line), DispatcherPriority.Loaded);
        SearchCount.Text = $"{searchIndex + 1} / {searchMatches.Count}";
    }

    private void ClearHighlights()
    {
        LinesList.Tag = "";
        foreach (var box in TextHighlight.Boxes(NotesHost)) TextHighlight.Apply(box, "");
    }

    private void PreviousMatch_Click(object? sender, RoutedEventArgs e) => MoveSearch(-1);
    private void NextMatch_Click(object? sender, RoutedEventArgs e) => MoveSearch(1);

    private void Search_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        if (searchTimer.IsEnabled)
        {
            searchTimer.Stop();
            RefreshList();
            return;
        }
        MoveSearch(e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? -1 : 1);
    }

    // MARK: Meetings

    private void RefreshListeningProject()
    {
        var groups = model.Store.Groups;
        ListenProjectBox.IsVisible = !model.IsListening && groups.Count > 0;
        ListenProjectBox.IsEnabled = !model.IsListening;
        ListenBtn.Margin = new Thickness(0, ListenProjectBox.IsVisible ? 8 : 14, 0, 0);
        var selectedProject = (ListenProjectBox.SelectedItem as Choice)?.Tag;
        var options = SessionGroupOrder.ByName(groups)
            .Select(g => new Choice(g.Id, g.Name))
            .Prepend(new Choice("", L.T("未分组")))
            .ToList();
        if (ListenProjectBox.ItemsSource is List<Choice> old &&
            old.Select(c => (c.Tag, c.Label)).SequenceEqual(options.Select(c => (c.Tag, c.Label)))) return;
        ListenProjectBox.ItemsSource = options;
        ListenProjectBox.SelectedItem = options.FirstOrDefault(c => c.Tag == selectedProject) ?? options[0];
    }

    private async void Listen_Click(object? sender, RoutedEventArgs e)
    {
        if (model.ListeningRun is { } run)
        {
            App.Instance.RequestEndMeeting(run, sender as Control);
        }
        else
        {
            var project = (ListenProjectBox.SelectedItem as Choice)?.Tag is { Length: > 0 } id ? id : null;
            await App.Instance.StartListening(project);
            if (model.IsListening && ListenProjectBox.ItemsSource is List<Choice> { Count: > 0 } options)
                ListenProjectBox.SelectedItem = options[0];
        }
        Refresh();
    }

    private async void ResumeMeeting_Click(object? sender, RoutedEventArgs e)
    {
        if (selected == null) return;
        await ResumeSessionAsync(selected);
    }

    private async Task ResumeSessionAsync(string sessionId)
    {
        if (model.IsListening) return;
        await App.Instance.ResumeMeeting(sessionId);
        Refresh();
    }

    private async void InsertLines_Click(object? sender, RoutedEventArgs e)
    {
        if (selected is not { } id || id == model.LiveSessionId || model.Store.Snapshot(id) is not { } snap) return;
        var entries = await InsertLinesWindow.Ask(this, snap, model.Settings.SpeakerDisplay);
        if (entries is not { Count: > 0 }) return;
        var added = model.Store.InsertLines(id, entries);
        if (added == 0) return;
        ShowDetail(id, keepTab: true);
        ShowTab(false);
        model.Say(L.F("已补录 {0} 句内容，可点击「生成纪要」更新纪要", added));
    }

    private bool fillingTemplates;
    private bool fillingSpeakerDisplay;

    private sealed record Choice(string Tag, string Label, string? Tip = null)
    {
        public override string ToString() => Label;
    }

    private static string SpeakerDisplayLabel(SpeakerDisplayMode mode) => mode switch
    {
        SpeakerDisplayMode.NameWithNumber => L.T("姓名（编号）"),
        SpeakerDisplayMode.NumberOnly => L.T("仅编号（匿名）"),
        _ => L.T("仅姓名"),
    };

    private void RenderSpeakerDisplayBox(Session s)
    {
        if (SpeakerDisplayBox.IsDropDownOpen) return;
        fillingSpeakerDisplay = true;
        var current = s.SpeakerDisplay?.ToString() ?? "";
        List<Choice> options =
        [
            new("", L.F("跟随默认（{0}）", SpeakerDisplayLabel(model.Settings.SpeakerDisplay))),
            new(nameof(SpeakerDisplayMode.Name), L.T("仅姓名")),
            new(nameof(SpeakerDisplayMode.NameWithNumber), L.T("姓名（编号）")),
            new(nameof(SpeakerDisplayMode.NumberOnly), L.T("仅编号（匿名）")),
        ];
        SpeakerDisplayBox.ItemsSource = options;
        SpeakerDisplayBox.SelectedItem = options.FirstOrDefault(o => o.Tag == current) ?? options[0];
        fillingSpeakerDisplay = false;
    }

    private void SpeakerDisplay_Changed(object? sender, SelectionChangedEventArgs e)
    {
        if (fillingSpeakerDisplay || selected == null || SpeakerDisplayBox.SelectedItem is not Choice { Tag: var tag }) return;
        SpeakerDisplayMode? picked = Enum.TryParse<SpeakerDisplayMode>(tag, out var parsed) ? parsed : null;
        var s = model.Store.Get(selected);
        if (s == null || s.SpeakerDisplay == picked) return;
        model.Store.SetSpeakerDisplay(selected, picked);
        ShowDetail(selected, keepTab: true);
    }

    /// The meeting's template: its own pick, else the default (marked so).
    private void RenderTemplateBox(Session s)
    {
        if (TemplateBox.IsDropDownOpen) return;
        fillingTemplates = true;
        var chosen = model.TemplateFor(s).Id;
        var items = model.Templates.Select(t =>
        {
            var name = t.BuiltIn ? L.T(t.Name) : t.Name;
            return new Choice(t.Id, t.Id == model.Settings.DefaultTemplateId ? L.F("{0}（默认）", name) : name, t.BuiltIn ? L.T(t.Description) : t.Description);
        }).ToList();
        TemplateBox.ItemsSource = items;
        TemplateBox.SelectedItem = items.FirstOrDefault(i => i.Tag == chosen);
        ToolTip.SetTip(TemplateBox, (TemplateBox.SelectedItem as Choice)?.Tip ?? L.T("这场会议的纪要模板：换了就按新模板重新整理"));
        fillingTemplates = false;
    }

    /// A new template for this meeting: rewrite its notes in that shape (a live meeting picks it up
    /// at its next update).
    private void Template_Changed(object? sender, SelectionChangedEventArgs e)
    {
        if (fillingTemplates || selected == null || TemplateBox.SelectedItem is not Choice { Tag: var tid }) return;
        var s = model.Store.Get(selected);
        if (s == null || model.TemplateFor(s).Id == tid) return;
        model.Store.SetTemplate(selected, tid == model.Settings.DefaultTemplateId ? null : tid);
        if (selected == model.LiveSessionId)
        {
            ToolTip.SetTip(NotesBtn, L.T("下一次更新起按新模板整理"));
            model.Notes.UpdateNow();
            return;
        }
        if (model.Ai.HasKey && s.Lines.Count > 0)
        {
            model.Notes.Generate(selected);
            ShowDetail(selected, keepTab: true);
            ShowTab(true);
        }
    }

    /// 整理术语…, with how many differences still wait, so the card says what is left without opening it.
    private Control ReviewButton(string id) => TermAction(ReviewLabel(id), async () =>
    {
        if (model.Store.Get(id) is not { } session) return;
        await ReviewTermsAsync(id, model.GlossaryReview.Collect([session], s => model.GlossaryFor(s.Id), model.Glossary,
            new HashSet<string>(), includeKnown: true));
    });

    private string ReviewLabel(string id)
    {
        if (model.Store.Get(id) is not { } session) return L.T("整理术语…");
        var pending = model.GlossaryReview.Collect([session], s => model.GlossaryFor(s.Id), model.Glossary, new HashSet<string>()).Count;
        return pending > 0 ? L.F("整理术语（{0}）…", pending) : L.T("整理术语…");
    }

    private Button? TermReviewButton(string id, NoteTerm term, TermReviewItem? item)
    {
        if (item == null) return null;
        string Label(TermReviewItem row) => row.Status switch
        {
            TermReviewStatus.Known => L.F("{0} · 编辑词条…", GlossaryScopeUi.ScopeName(model.Store, row.Project)),
            TermReviewStatus.NewMisheard => L.F("{0} · 补充误听…", GlossaryScopeUi.ScopeName(model.Store, row.Project)),
            TermReviewStatus.Similar or TermReviewStatus.Conflict => L.T("查看词库对照…"),
            _ => L.T("编辑后加入…"),
        };
        return TermAction(Label(item), async () =>
        {
            var context = model.GlossaryFor(id);
            var current = GlossaryReview.ReviewTerms(model.Store.Get(id)?.Notes).FirstOrDefault(t => Glossary.SameText(t.Name, term.Name.Trim()));
            if (current == null) { RefreshSelectedDetails(); return; }
            if (model.GlossaryReview.Resolve(id, current, context, model.Glossary) is not { } fresh) return;
            if (fresh is { Status: TermReviewStatus.Known, Target: { } known })
                await new GlossaryWindow(model, project: known.Project, termId: known.TermId, reviewItem: fresh).ShowDialog(this);
            else
                await ReviewTermsAsync(id, [fresh]);
        });
    }

    private static Button TermAction(string label, Func<Task> action)
    {
        var b = new Button
        {
            Content = label, Classes = { "ghost" }, FontSize = 12,
            Padding = new Thickness(4, 3), HorizontalAlignment = HorizontalAlignment.Left,
        };
        b.Click += async (_, _) => await action();
        return b;
    }

    private async Task ReviewTermsAsync(string id, IReadOnlyList<TermReviewItem> terms)
    {
        var window = new GlossaryCandidatesWindow(model, terms, meetingId: id);
        await window.ShowDialog(this);
        glossaryRevision++;
        if (selected == id) RefreshSelectedDetails();
    }

    // MARK: Transcript lines

    /// Right-click on a transcript line: copy, correct the selected word into the glossary, or edit/delete the line.
    private void Src_ContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if (sender is not SelectableText box) return;
        e.Handled = true;
        var picked = (box.SelectedText ?? "").Trim();
        var menu = new ContextMenu();
        var copy = new MenuItem { Header = L.T("复制"), IsEnabled = picked.Length > 0 };
        copy.Click += (_, _) => box.Copy();
        menu.Items.Add(copy);
        var meetingId = selected;
        var usable = meetingId != null && picked.Length is > 0 and <= 30 && !picked.Contains('\n');
        var fix = new MenuItem { Header = usable ? L.F("改正「{0}」并加入词库…", picked) : L.T("选中认错的字，可以改正并加入词库"), IsEnabled = usable };
        if (meetingId != null) fix.Click += (_, _) => FixWord(meetingId, picked);
        menu.Items.Add(fix);
        if (box.DataContext is LineVM vm && selected != null)
        {
            menu.Items.Add(new Separator());
            var edit = new MenuItem { Header = L.T("编辑此句…") };
            edit.Click += (_, _) => EditLine(vm);
            menu.Items.Add(edit);
            var del = new MenuItem { Header = L.T("删除此句"), Foreground = Palette.Solid(0xD5, 0x48, 0x4D) };
            del.Click += (_, _) => DeleteLineConfirm(vm);
            menu.Items.Add(del);
        }
        menu.Open(box);
    }

    private void EditLine_Click(object? sender, PointerReleasedEventArgs e)
    {
        if (e.InitialPressMouseButton != MouseButton.Left || sender is not Control { DataContext: LineVM vm }) return;
        e.Handled = true;
        EditLine(vm);
    }

    private async void EditLine(LineVM vm)
    {
        if (selected is not { } id || model.Store.Get(id) is not { } s) return;
        var line = s.Lines.FirstOrDefault(l => l.Id == vm.Id);
        if (line == null) return;
        if (await LineEditWindow.Ask(this, vm.Who, vm.Time, line.Src, line.Dst) is not { } answer) return;
        if (answer.Deleted)
        {
            if (!model.DeleteLine(id, vm.Id)) return;
            ShowDetail(id, keepTab: true);
            model.Say(L.T("已删除该句"));
            return;
        }
        if (!model.UpdateLineText(id, vm.Id, answer.Src, answer.Dst)) return;
        ShowDetail(id, keepTab: true);
        model.Say(L.T("已保存修改"));
    }

    private async void DeleteLineConfirm(LineVM vm)
    {
        if (selected is not { } id || model.Store.Get(id) is not { } s || s.Lines.All(l => l.Id != vm.Id)) return;
        if (!await LineEditWindow.ConfirmDelete(this) || !model.DeleteLine(id, vm.Id)) return;
        ShowDetail(id, keepTab: true);
        model.Say(L.T("已删除该句"));
    }

    private async void FixWord(string id, string heard)
    {
        if (model.Store.Get(id) is not { } s) return;
        var count = s.Lines.Sum(l => Glossary.CountOf(l.Src, heard));
        if (await TermFixWindow.Ask(this, heard, count) is not { } answer) return;
        if (!model.Store.TryGroupOf(id, out var project) || model.Store.Get(id) is not { } current)
        {
            model.Say(L.T("会议已不存在。"));
            return;
        }
        var context = new GlossaryContext(model.TemplateFor(current).Id, project);
        // The correction the user typed is a new spelling for the transcript: resolve it as a candidate so
        // a word the glossary already has offers to append rather than make a second entry.
        var term = new NoteTerm { Name = answer.Text, Heard = answer.Text == heard ? [] : [heard] };
        var item = model.GlossaryReview.Resolve(id, term, context, model.Glossary, respectIgnored: false, useAssociation: false);
        if (item == null) return;
        if (item is { Status: TermReviewStatus.Known, TargetTerm: { } known })
        {
            // The first dialog already asked whether to correct this meeting. There is nothing left to
            // write to the glossary, but the user can still apply that correction to the old transcript.
            if (answer.Everywhere) ApplyMeetingCorrection(id, heard, known.Text);
            return;
        }
        var review = new GlossaryCandidatesWindow(model, [item with { Manual = true }], meetingId: id);
        await review.ShowDialog(this);
        if (review.SavedCount > 0 && answer.Everywhere) ApplyMeetingCorrection(id, heard, review.LastSavedText!);
    }

    private void ApplyMeetingCorrection(string id, string heard, string text)
    {
        var changed = model.CorrectMeeting(id, heard, text);
        if (changed > 0) model.Say(L.F("已加入词库，这场会议改正了 {0} 处", changed));
    }

    private void StarLine_Click(object? sender, PointerReleasedEventArgs e)
    {
        if (e.InitialPressMouseButton != MouseButton.Left || sender is not Control { DataContext: LineVM vm } || selected is not { } id) return;
        e.Handled = true;
        vm.Starred = model.Store.ToggleLineStar(id, vm.Id);
    }

    private void LineSpeaker_Click(object? sender, PointerReleasedEventArgs e)
    {
        if (e.InitialPressMouseButton != MouseButton.Left || sender is not Control { DataContext: LineVM vm } chip || selected is not { } id) return;
        e.Handled = true;
        LineSpeakerMenu.Open(chip, this, model, id, vm, () => ShowDetail(id, keepTab: true));
    }

    // MARK: Notes

    private void Generate_Click(object? sender, RoutedEventArgs e)
    {
        if (selected != null) StartGenerateNotes(selected);
    }

    private void StartGenerateNotes(string id)
    {
        var s = model.Store.Get(id);
        if (s == null) return;
        if (!model.Ai.HasKey)
        {
            model.Say(L.T("在「设置 › AI 服务」里接入一个大模型后可以生成纪要。"));
            App.Instance.OpenSettings(1);
            return;
        }
        if (s.Lines.Count == 0)
        {
            model.Say(L.T("这场会议还没有对话内容"));
            return;
        }
        waitingNotesSessionId = id;
        ShowTab(true);
        model.Notes.Generate(id);
        notesKey = null;
        ShowDetail(id, keepTab: true);
    }

    private void Export_Click(object? sender, RoutedEventArgs e)
    {
        if (selected == null || sender is not Button button) return;
        ExportMenu(selected).Open(button);
    }

    /// The export formats, then 另存录音… when the meeting has a recording.
    private ContextMenu ExportMenu(string id)
    {
        var menu = new ContextMenu { Placement = PlacementMode.BottomEdgeAlignedRight };
        (string Label, string Format)[] items =
        [
            ("Word 文档 (.docx)", "docx"), ("Markdown (.md)", "md"),
            ("HTML（不含图片）", "html"),
            ("HTML（含图片）", "html-images"), ("文本 (.txt)", "txt"),
            ("双语字幕 (.srt)", "srt-bilingual"), ("原文字幕 (.srt)", "srt-source"), ("双语字幕 (.vtt)", "vtt-bilingual"),
        ];
        foreach (var (label, fmt) in items)
        {
            if (fmt == "srt-bilingual") menu.Items.Add(new Separator());
            var item = new MenuItem { Header = L.T(label) };
            item.Click += (_, _) => _ = ExportTo(fmt);
            menu.Items.Add(item);
            if (fmt == "txt") AddCleanedExport(menu, id);
        }
        AddRecordingExport(menu, id);
        return menu;
    }

    /// Developer snapshot: the export menu of the meeting on show.
    internal ContextMenu? ExportMenuForSnapshot() => selected == null ? null : ExportMenu(selected);

    private async Task ExportTo(string format)
    {
        if (selected == null || model.Store.Snapshot(selected) is not { } s) return;
        // The store's Snapshot doesn't copy the 整理稿; the exports that carry it need it.
        s.Cleaned ??= model.Store.Get(selected)?.Cleaned;
        if ((format == "docx" && !WordExport.CanExport(s)) ||
            (format is "md" or "html" or "html-images" or "txt" && !TranscriptExport.CanExportMarkdown(s)))
        {
            model.Say(L.T("这场会议还没有对话内容"));
            return;
        }
        var (extension, label) = format switch
        {
            "html" or "html-images" => ("html", "HTML (.html)"),
            "docx" => ("docx", L.T("Word 文档 (.docx)")),
            "md" => ("md", "Markdown (.md)"),
            "srt-bilingual" => ("srt", L.T("双语字幕 (.srt)")),
            "srt-source" => ("srt", L.T("原文字幕 (.srt)")),
            "vtt-bilingual" => ("vtt", L.T("双语字幕 (.vtt)")),
            "cleaned-md" => ("md", L.T("整理稿（Markdown）")),
            "cleaned-txt" => ("txt", L.T("整理稿（纯文本）")),
            _ => ("txt", L.T("文本 (.txt)")),
        };
        var suffix = format is "cleaned-md" or "cleaned-txt" ? L.T("整理稿") : null;
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            SuggestedFileName = s.SuggestedFileName("." + extension, suffix), DefaultExtension = extension, ShowOverwritePrompt = true,
            FileTypeChoices = [new FilePickerFileType(label) { Patterns = ["*." + extension] }],
        });
        if (file?.TryGetLocalPath() is not { } path) return;
        var temporary = Path.Combine(Path.GetDirectoryName(path)!, $".huiyi-{Guid.NewGuid():N}.tmp");
        try
        {
            var utf8 = new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
            var display = model.Settings.SpeakerDisplay;
            switch (format)
            {
                case "html":
                case "html-images":
                    var folder = format == "html-images" ? model.Store.SessionFolder(s.Id) : null;
                    await Task.Run(() =>
                    {
                        using var writer = new StreamWriter(temporary);
                        HtmlExport.Write(writer, s, display, folder);
                    });
                    break;
                case "docx": await File.WriteAllBytesAsync(temporary, WordExport.Create(s, display)); break;
                case "srt-bilingual": await File.WriteAllTextAsync(temporary, TranscriptExport.Srt(s, TranscriptExport.SubtitleTrack.Bilingual, includeSpeaker: false, display), utf8); break;
                case "srt-source": await File.WriteAllTextAsync(temporary, TranscriptExport.Srt(s, TranscriptExport.SubtitleTrack.SourceOnly, includeSpeaker: false, display), utf8); break;
                case "vtt-bilingual": await File.WriteAllTextAsync(temporary, TranscriptExport.Vtt(s, TranscriptExport.SubtitleTrack.Bilingual, includeSpeaker: false, display), utf8); break;
                case "cleaned-md": await File.WriteAllTextAsync(temporary, TranscriptExport.Cleaned(s, display, markdown: true), utf8); break;
                case "cleaned-txt": await File.WriteAllTextAsync(temporary, TranscriptExport.Cleaned(s, display, markdown: false), utf8); break;
                default: await File.WriteAllTextAsync(temporary, TranscriptExport.Markdown(s, display)); break;
            }
            File.Move(temporary, path, overwrite: true);
            MacWindows.Reveal(path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            Log.Debug($"export: failed {error.GetType().Name}");
            await Dialog.Tell(this, L.T("导出失败"), L.T("请检查文件是否正被占用，以及保存位置是否可写。"));
        }
        finally
        {
            try { if (File.Exists(temporary)) File.Delete(temporary); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    private void Detail_SizeChanged(object? sender, SizeChangedEventArgs e)
    {
        if (!e.WidthChanged) return;
        // Reserve a readable title and metadata line when the translated controls need most of the width.
        var compact = e.NewSize.Width < 640;
        Grid.SetColumnSpan(TitleBox, compact ? 2 : 1);
        TitleBox.Margin = compact ? new Thickness(-7, 0, 0, 0) : new Thickness(-7, 0, 16, 0);
        if (compact)
        {
            TitleBox.TextWrapping = TextWrapping.Wrap;
            TitleBox.MaxLines = 2;
        }
        else
        {
            TitleBox.ClearValue(TextBox.TextWrappingProperty);
            TitleBox.ClearValue(TextBox.MaxLinesProperty);
        }
        Grid.SetRow(MeetingActions, compact ? 1 : 0);
        Grid.SetColumn(MeetingActions, compact ? 0 : 1);
        Grid.SetColumnSpan(MeetingActions, compact ? 2 : 1);
        MeetingActions.Margin = compact ? new Thickness(0, 4, 0, 0) : new Thickness(0);

        Grid.SetColumnSpan(MetaText, compact ? 2 : 1);
        MetaText.TextWrapping = compact ? TextWrapping.Wrap : TextWrapping.NoWrap;
        MetaText.TextTrimming = compact ? TextTrimming.None : TextTrimming.CharacterEllipsis;
        Grid.SetRow(SpeakersPanel, compact ? 1 : 0);
        Grid.SetColumn(SpeakersPanel, compact ? 0 : 1);
        Grid.SetColumnSpan(SpeakersPanel, compact ? 2 : 1);
        SpeakersPanel.HorizontalAlignment = compact ? HorizontalAlignment.Left : HorizontalAlignment.Stretch;
        SpeakersPanel.Margin = compact ? new Thickness(0, 4, 0, 0) : new Thickness(16, 0, 0, 0);
    }

    private void HeaderToolbar_SizeChanged(object? sender, SizeChangedEventArgs e)
    {
        if (NotesTools == null) return;
        var compact = e.NewSize.Width < 780;
        Grid.SetRow(NotesTools, compact ? 1 : 0);
        Grid.SetColumn(NotesTools, compact ? 0 : 1);
        Grid.SetColumnSpan(NotesTools, compact ? 2 : 1);
        NotesTools.Margin = compact ? new Thickness(0, 8, 0, 0) : new Thickness(0);
        NotesTools.HorizontalAlignment = compact ? HorizontalAlignment.Left : HorizontalAlignment.Right;
    }

    private void UserNotes_GotFocus(object? sender, FocusChangedEventArgs e) => UserNotesCard.BorderBrush = Palette.Primary;

    private void UserNotes_LostFocus(object? sender, FocusChangedEventArgs e)
    {
        UserNotesCard.BorderBrush = Palette.Line;
        if (selected is not { } id || model.Store.Get(id) is not { } s) return;
        var next = string.IsNullOrWhiteSpace(UserNotesBox.Text) ? null : UserNotesBox.Text.Trim();
        if (string.Equals(s.UserNotes, next, StringComparison.Ordinal)) return;
        model.Store.SetUserNotes(id, next);
        UserNotesSavedHint.Foreground = Palette.OnAir;
        UiText.Set(UserNotesSavedHint, TextBlock.TextProperty, () => L.T("✓ 已保存"));
    }

    private async void ExpandNotes_Click(object? sender, RoutedEventArgs e)
    {
        if (selected is not { } id || model.Store.Snapshot(id) is not { } s) return;
        await new ScratchpadWindow(s, text =>
        {
            model.Store.SetUserNotes(id, string.IsNullOrWhiteSpace(text) ? null : text);
            UserNotesBox.Text = text;
            UserNotesSavedHint.Foreground = Palette.OnAir;
            UiText.Set(UserNotesSavedHint, TextBlock.TextProperty, () => L.T("✓ 已保存"));
        }).ShowDialog(this);
    }

    private void RenderSnapshots(Session session)
    {
        SnapshotsStrip.Children.Clear();
        var items = session.Snapshots;
        SnapshotsCard.IsVisible = items is { Count: > 0 };
        if (items is not { Count: > 0 }) return;
        SnapshotsCountText.Text = L.F("{0} 张截图", items.Count);
        var folder = Path.Combine(model.Store.SessionFolder(session.Id), "snapshots");
        var start = session.StartedAt.ToLocalTime();
        foreach (var snap in items.OrderBy(x => x.T))
        {
            var imgPath = Path.Combine(folder, snap.FileName);
            if (!File.Exists(imgPath)) continue;
            Bitmap? thumb;
            try
            {
                using var stream = File.OpenRead(imgPath);
                thumb = Bitmap.DecodeToWidth(stream, 360);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
            {
                Log.Debug($"snapshot: thumbnail failed {ex.GetType().Name}");
                continue;
            }
            var clock = NotesPrompt.ClockAt(start, snap.T);
            var image = new Border
            {
                Height = 104, CornerRadius = new CornerRadius(7), ClipToBounds = true, Background = Brushes.Black, Cursor = new Cursor(StandardCursorType.Hand),
                Child = new Image { Source = thumb, Stretch = Stretch.UniformToFill },
            };
            ToolTip.SetTip(image, L.T("点击查看大图"));
            var caption = snap.Caption;
            image.PointerReleased += (_, _) => ShowImage(imgPath, clock, caption);
            var meta = new DockPanel { Margin = new Thickness(0, 7, 0, 0) };
            var del = new Button { Content = "×", Classes = { "ghost", "muted" }, FontSize = 12, Padding = new Thickness(5, 0) };
            ToolTip.SetTip(del, L.T("删除截图"));
            var snapId = snap.Id;
            var sid = session.Id;
            del.Click += (_, _) =>
            {
                model.Store.RemoveSnapshot(sid, snapId);
                ShowDetail(sid, keepTab: true);
            };
            DockPanel.SetDock(del, Dock.Right);
            meta.Children.Add(del);
            if (string.IsNullOrWhiteSpace(snap.Caption) && model.Ai.HasKey)
            {
                var vision = new Button { Content = L.T("AI 识图"), Classes = { "ghost" }, FontSize = 11, Padding = new Thickness(6, 0), Margin = new Thickness(0, 0, 2, 0) };
                vision.Click += async (_, _) =>
                {
                    vision.IsEnabled = false;
                    vision.Content = L.T("识图中…");
                    if (!await model.DescribeSnapshotAsync(sid, snapId)) model.Say(L.T("当前模型暂不支持识图，请换用支持视觉的模型"));
                    ShowDetail(sid, keepTab: true);
                };
                DockPanel.SetDock(vision, Dock.Right);
                meta.Children.Add(vision);
            }
            meta.Children.Add(new TextBlock { Text = clock, FontSize = 11.5, FontWeight = FontWeight.SemiBold, Foreground = Palette.Primary, VerticalAlignment = VerticalAlignment.Center });
            var stack = new StackPanel { Children = { image, meta } };
            if (!string.IsNullOrWhiteSpace(snap.Caption))
            {
                var cap = new TextBlock { Text = snap.Caption, FontSize = 11.5, Foreground = Palette.Grey, TextWrapping = TextWrapping.Wrap, MaxHeight = 46, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 4, 0, 0) };
                ToolTip.SetTip(cap, snap.Caption);
                stack.Children.Add(cap);
            }
            SnapshotsStrip.Children.Add(new Border
            {
                Width = 204, Background = Palette.SurfaceRaised, BorderBrush = Palette.Line, BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10), Padding = new Thickness(8), Margin = new Thickness(0, 0, 10, 0), Child = stack,
            });
        }
    }

    private void ShowImage(string path, string clock, string? caption)
    {
        if (!File.Exists(path)) return;
        Bitmap full;
        try { full = new Bitmap(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException) { return; }
        var dock = new DockPanel();
        if (!string.IsNullOrWhiteSpace(caption))
        {
            var bar = new Border { Background = Palette.Solid(0x1F, 0x22, 0x33), Padding = new Thickness(18, 12), Child = new SelectableTextBlock { Text = caption, Foreground = Brushes.White, FontSize = 13, TextWrapping = TextWrapping.Wrap } };
            DockPanel.SetDock(bar, Dock.Bottom);
            dock.Children.Add(bar);
        }
        dock.Children.Add(new Image { Source = full, Stretch = Stretch.Uniform, Margin = new Thickness(14) });
        var screen = (Screens.ScreenFromWindow(this) ?? Screens.Primary)?.WorkingArea.Size.ToSize(Scaling(this)) ?? new Size(1400, 900);
        var win = new Window
        {
            Title = $"{L.T("会议截图")} · {clock}", Width = Math.Min(1100, screen.Width * 0.85), Height = Math.Min(760, screen.Height * 0.85),
            WindowStartupLocation = WindowStartupLocation.CenterOwner, Background = Palette.Solid(0x16, 0x18, 0x22), Content = dock, Icon = Icons.Window(),
        };
        win.KeyDown += (_, e) => { if (e.Key == Key.Escape) win.Close(); };
        win.ShowDialog(this);
    }

    private static double Scaling(Window w) => (w.Screens.ScreenFromWindow(w) ?? w.Screens.Primary)?.Scaling ?? 1;

    // MARK: Replay

    private void RenderAudioSection(Session session) => ApplyAudioPath(AudioArchive.FindAudioFile(model.Store.SessionFolder(session.Id)));

    private void ApplyAudioPath(string? path)
    {
        if (!string.Equals(path, currentAudioPath, StringComparison.Ordinal))
        {
            audioTimer.Stop();
            audioPlayer.Unload();
        }
        currentAudioPath = path;
        AudioReplayBar.IsVisible = path != null;
        AudioFileActions.IsVisible = path != null;
        foreach (var line in lines) line.CanReplay = path != null;
        AudioFileMissing.IsVisible = path == null && selected != model.Store.LiveId;
        if (path == null) return;
        audioPlayer.Load(path);
        RefreshAudioBar();
    }

    private void RefreshAudioBar()
    {
        if (currentAudioPath == null || !audioPlayer.IsLoaded)
        {
            audioTimer.Stop();
            return;
        }
        var playing = audioPlayer.IsPlaying;
        AudioPlayBtn.Content = playing ? "❚❚" : "▶";
        var pos = audioPlayer.PositionSeconds;
        var dur = Math.Max(0.1, audioPlayer.DurationSeconds);
        if (!draggingAudioSlider)
        {
            AudioClockText.Text = $"{TranscriptExport.Clock(pos)} / {TranscriptExport.Clock(dur)}";
            AudioSlider.Maximum = dur;
            AudioSlider.Value = Math.Clamp(pos, 0, dur);
        }
        if (playing && !audioTimer.IsEnabled) audioTimer.Start();
        else if (!playing && audioTimer.IsEnabled) audioTimer.Stop();
    }

    private void HookAudioSlider()
    {
        AudioSlider.AddHandler(PointerPressedEvent, (_, _) => draggingAudioSlider = true, RoutingStrategies.Tunnel, handledEventsToo: true);
        AudioSlider.AddHandler(PointerReleasedEvent, (_, _) =>
        {
            draggingAudioSlider = false;
            if (!audioPlayer.IsLoaded) return;
            audioPlayer.Seek(AudioSlider.Value);
            RefreshAudioBar();
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        AudioSlider.ValueChanged += (_, _) =>
        {
            if (draggingAudioSlider && audioPlayer.IsLoaded)
                AudioClockText.Text = $"{TranscriptExport.Clock(AudioSlider.Value)} / {TranscriptExport.Clock(audioPlayer.DurationSeconds)}";
        };
    }

    private void PlayLine_Click(object? sender, PointerReleasedEventArgs e)
    {
        if (e.InitialPressMouseButton != MouseButton.Left || sender is not Control { DataContext: LineVM vm } || selected is not { } id) return;
        e.Handled = true;
        PlayFrom(id, vm.T);
    }

    /// Plays the meeting's recording from `t` seconds (a little before, so the first word isn't cut).
    private void PlayFrom(string id, double t)
    {
        var path = AudioArchive.FindAudioFile(model.Store.SessionFolder(id));
        ApplyAudioPath(path);
        if (path == null)
        {
            model.Say(L.T("本场会议未保留本地录音，可在「设置 › 会议」开启录音回听"));
            return;
        }
        audioPlayer.PlayFrom(path, Math.Max(0, t - 0.3));
        RefreshAudioBar();
    }

    private void AudioPlay_Click(object? sender, RoutedEventArgs e)
    {
        if (currentAudioPath == null) return;
        if (!audioPlayer.IsLoaded) audioPlayer.Load(currentAudioPath);
        audioPlayer.Toggle();
        RefreshAudioBar();
    }

    private async void AudioDelete_Click(object? sender, RoutedEventArgs e)
    {
        if (selected is not { } id) return;
        if (!await Dialog.Confirm(this, L.T("删除本场本地录音？"), L.T("仅删除本机保存的录音文件，逐字稿与会议纪要不受影响。"), L.T("删除"), danger: true)) return;
        audioTimer.Stop();
        audioPlayer.Unload();
        currentAudioPath = null;
        var folder = model.Store.SessionFolder(id);
        AudioArchive.DeleteAudioFiles(folder);
        var path = AudioArchive.FindAudioFile(folder);
        model.Store.SetHasAudio(id, path != null);
        ApplyAudioPath(path);
    }

    private void OpenRecording_Click(object? sender, RoutedEventArgs e) => LaunchRecording(reveal: false);
    private void RevealRecording_Click(object? sender, RoutedEventArgs e) => LaunchRecording(reveal: true);

    private async void LaunchRecording(bool reveal)
    {
        if (selected is not { } id) return;
        // The file may have been moved or removed since this meeting was shown.
        var path = AudioArchive.FindAudioFile(model.Store.SessionFolder(id));
        ApplyAudioPath(path);
        if (path == null)
        {
            model.Say(L.T(MissingRecordingMessage));
            return;
        }
        if (!await MacWindows.TryOpen(path, reveal)) model.Say(L.T("无法打开本机录音，请检查文件和系统的默认播放器。"));
    }

    // MARK: Title

    private void Title_LostFocus(object? sender, RoutedEventArgs e) => SaveTitle();

    private void Title_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        SaveTitle();
        Focus();
    }

    private void SaveTitle()
    {
        if (selected == null || model.Store.Get(selected) is not { } s) return;
        var t = (TitleBox.Text ?? "").Trim();
        if (t.Length > 0 && t != s.DisplayTitle) model.Store.Rename(selected, t);
    }
}
