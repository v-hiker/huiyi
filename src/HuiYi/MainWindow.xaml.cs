using HuiYi.Localization;
using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;

namespace HuiYi.App;

/// The meeting records: every meeting with its notes and bilingual transcript. Rename, write the
/// notes again, export to Markdown, delete.
public partial class MainWindow : Window
{
    private readonly AppModel model;
    private readonly ObservableCollection<LineVM> lines = [];
    private readonly ObservableCollection<LineVM> visibleLines = [];
    private bool fillingLineSpeakers;
    private string lineSpeakerFilter = "";
    private string? selected;
    private string? revealedLiveId;
    private bool refreshingList;
    private int searchRevision;
    /// A search hit: in the notes, a range of one of their text boxes; in the transcript (whose lines are
    /// only made while in view), the line, which of its two texts, and which hit in that text.
    private sealed record SearchMatch(SelectableText? Box, System.Windows.Documents.TextRange? Range, int Line = -1, bool InDst = false, int Nth = 0)
    {
        public bool Notes => Box != null;
    }
    private readonly List<SearchMatch> searchMatches = [];
    /// What the transcript's lines highlight as they come into view.
    private string highlighted = "";
    private int searchIndex = -1;
    private string appliedQuery = "";
    private string? appliedSession;
    private readonly System.Windows.Threading.DispatcherTimer searchTimer = new() { Interval = TimeSpan.FromMilliseconds(180) };
    /// While a meeting runs the store changes several times a second (each line, each translation).
    /// Redrawing the list and the details for each kept the window busy most of the time and every
    /// click waited (issue #1): the list follows at most once a second, and not while minimised.
    private readonly System.Windows.Threading.DispatcherTimer listTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private DateTime listShown;
    private bool listPending;
    /// What the notes on show were built from: unchanged, they aren't built again.
    private string? notesKey;
    private string? waitingNotesSessionId;
    private int glossaryRevision;
    private readonly LocalAudioPlayer audioPlayer = new();
    private readonly System.Windows.Threading.DispatcherTimer audioTimer = new() { Interval = TimeSpan.FromMilliseconds(150) };
    private string? currentAudioPath;
    private bool draggingAudioSlider;

    public MainWindow(AppModel model)
    {
        this.model = model;
        InitializeComponent();
        searchTimer.Tick += (_, _) => { searchTimer.Stop(); RefreshList(); };
        listTimer.Tick += (_, _) => { listTimer.Stop(); RefreshList(); };
        audioTimer.Tick += (_, _) => RefreshAudioBar();
        audioPlayer.StateChanged += () => Dispatcher.BeginInvoke(RefreshAudioBar);
        Action onThemeChanged = () => Dispatcher.BeginInvoke(() => { notesKey = null; Refresh(); });
        Theme.Changed += onThemeChanged;
        Closed += (_, _) => { Theme.Changed -= onThemeChanged; searchTimer.Stop(); listTimer.Stop(); audioTimer.Stop(); audioPlayer.Dispose(); };
        StateChanged += (_, _) => { if (WindowState != WindowState.Minimized && listPending) RefreshList(); };
        UiText.Set(this, "Title", () => L.F("{0} · 会议记录", L.T("会译")));
        Icon = Icons.Mark(64, false);
        Logo.Source = Icons.Mark(52, false);
        AppName.Text = Brand.Name;
        // Roomy by default, but never bigger than the screen it opens on.
        var area = SystemParameters.WorkArea;
        Width = Math.Min(Width, area.Width * 0.92);
        Height = Math.Min(Height, area.Height * 0.92);
        LinesList.ItemsSource = lines;
        PropertyChangedEventManager.AddHandler(L.Instance, LanguageChanged, "Item[]");
        model.Store.Changed += () => Dispatcher.BeginInvoke(RequestList);
        model.StateChanged += () => Dispatcher.BeginInvoke(RefreshSelectedDetails);
        model.NotesChanged += OnNotesChanged;
        model.CleanupChanged += OnCleanupChanged;
        Closed += (_, _) => model.CleanupChanged -= OnCleanupChanged;
        // Deletes also come from the command-line tool: let go of the audio before, refresh after.
        void BeforeDelete(IReadOnlyList<string> ids) { if (selected != null && ids.Contains(selected)) ApplyAudioPath(null); }
        void AfterDelete()
        {
            if (selected != null && model.Store.Get(selected) == null) selected = null;
            RefreshList();
        }
        model.MeetingsDeleting += BeforeDelete;
        model.MeetingsDeleted += AfterDelete;
        Closed += (_, _) => { model.MeetingsDeleting -= BeforeDelete; model.MeetingsDeleted -= AfterDelete; };
        // The notes card reflects both current entries and saved candidate associations.
        void RefreshGlossaryReview() => Dispatcher.BeginInvoke(() => { glossaryRevision++; RefreshSelectedDetails(); });
        model.Glossary.Changed += RefreshGlossaryReview;
        model.GlossaryReview.Changed += RefreshGlossaryReview;
        Closed += (_, _) =>
        {
            model.Glossary.Changed -= RefreshGlossaryReview;
            model.GlossaryReview.Changed -= RefreshGlossaryReview;
        };
        Refresh();
    }

    private void LanguageChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished) return;
        if (Dispatcher.CheckAccess()) Refresh();
        else Dispatcher.BeginInvoke(() => { if (!Dispatcher.HasShutdownStarted) Refresh(); });
    }

    public void Refresh()
    {
        AppName.Text = Brand.Name;
        UiText.Set(ListenBtn, "Content", () => model.IsListening ? L.T("● 收听中 · 点击结束") : L.T("开始收听"));
        ListenBtn.Style = (Style)FindResource(model.IsListening ? "OnAirBtn" : "PrimaryBtn");
        LiveBtn.Visibility = model.IsListening ? Visibility.Visible : Visibility.Collapsed;
        TranslateOn.IsChecked = model.Settings.TranslationOn;
        RefreshThemeToggle();
        RequestList();
    }

    /// The list and details again, soon: now if they were last drawn over a second ago, else once
    /// that second is up; when the window is minimised, as it comes back.
    private void RequestList()
    {
        listPending = true;
        if (WindowState == WindowState.Minimized || listTimer.IsEnabled) return;
        var wait = listShown + listTimer.Interval - DateTime.Now;
        if (wait <= TimeSpan.Zero) RefreshList();
        else
        {
            listTimer.Interval = wait;
            listTimer.Start();
        }
    }

    private void Live_Click(object sender, RoutedEventArgs e) => ((App)Application.Current).ShowLive();

    private void Settings_Click(object sender, RoutedEventArgs e) => ((App)Application.Current).OpenSettings();

    private void ThemeToggle_Click(object sender, RoutedEventArgs e) =>
        model.SetTheme(Theme.IsDark ? AppTheme.Light : AppTheme.Dark);

    private void RefreshThemeToggle()
    {
        ThemeToggleIcon.Text = Theme.IsDark ? "\uE706" : "\uE708";
        ThemeToggleBtn.ToolTip = Theme.IsDark ? L.T("切换浅色外观") : L.T("切换深色外观");
    }

    private void Translate_Click(object sender, RoutedEventArgs e) => model.SetTranslation(TranslateOn.IsChecked == true);

    private void RefreshList()
    {
        listTimer.Stop();
        listTimer.Interval = TimeSpan.FromSeconds(1);
        listPending = false;
        listShown = DateTime.Now;
        RefreshListeningProject();
        RefreshTodoBadge();
        var q = SearchBox.Text.Trim();
        SearchHint.Visibility = q.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        var liveId = model.Store.LiveId;
        if (liveId == null) revealedLiveId = null;
        var rows = model.Store.All
            .Where(InLibraryScope)
            .Where(s => SessionSearch.Matches(s, q))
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
        EmptyText.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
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
            SearchNavigation.Visibility = Visibility.Collapsed;
            Detail.Visibility = Visibility.Collapsed;
            return;
        }
        // An ongoing meeting is revealed once; opening the newest saved record need not unfold it.
        if (liveGroup != null)
        {
            revealedLiveId = liveId;
            ClearMultiSelection();
            liveGroup.IsExpanded = true;
            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, () =>
            {
                if (selected == row.Id && SessionList.ItemContainerGenerator.ContainerFromItem(liveGroup) is TreeViewItem groupItem)
                    (groupItem.ItemContainerGenerator.ContainerFromItem(row) as TreeViewItem)?.BringIntoView();
            });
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

    private void Session_Selected(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (!refreshingList && e.NewValue is SessionRow r) UiWatch.Time("open meeting", () => ShowDetail(r.Id, keepTab: false));
    }

    private void ShowDetail(string id, bool keepTab)
    {
        var s = model.Store.Get(id);
        if (s == null) { Detail.Visibility = Visibility.Collapsed; return; }
        var switched = selected != id;
        if (switched)
        {
            LibraryError.Visibility = Visibility.Collapsed;
            ResetLineDeleteModes();
        }
        selected = id;
        Detail.Visibility = Visibility.Visible;
        EmptyText.Visibility = Visibility.Collapsed;
        if (!TitleBox.IsKeyboardFocused) TitleBox.Text = s.DisplayTitle;
        if (!UserNotesBox.IsKeyboardFocused) UserNotesBox.Text = s.UserNotes ?? "";
        UserNotesPlaceholder.Visibility = string.IsNullOrEmpty(UserNotesBox.Text) ? Visibility.Visible : Visibility.Collapsed;
        var starredCount = s.Lines.Count(l => l.Starred == true);
        UserNotesStarBadge.Visibility = starredCount > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (starredCount > 0) UiText.Set(UserNotesStarText, "Text", () => L.F("★ {0} 句已标星", starredCount));
        UserNotesSavedHint.Foreground = Theme.Grey2;
        UiText.Set(UserNotesSavedHint, "Text", () => L.T("AI 整理纪要时会优先纳入"));
        UiText.Set(MetaText, "Text", () => L.F("{0:yyyy年M月d日 HH:mm} · 时长 {1} · {2} 句{3}", s.StartedAt.ToLocalTime(), Minutes(s), s.Lines.Count, (s.Id == model.LiveSessionId ? " · 正在记录" : "")) + LibraryMeta(s.Id));
        if (switched)
        {
            lines.Clear();
            ResetLineFilterUi();
            ResetLineDeleteModes();
            ResetLyricSyncState();
        }
        var displayMode = model.SpeakerDisplayFor(s);
        if (model.Store.Snapshot(id) is { } snap)
        {
            RenderAudioSection(snap);
            LineVM.Sync(lines, snap, displayMode: displayMode, canReplay: currentAudioPath != null);
            RenderLineSpeakerFilter();
            ApplyLineFilter();
            SyncLineBatchVisuals();
            UpdateTimelineBarState();
            RenderSpeakers(snap);
            RenderSnapshots(snap);
            RenderCleaned(snap);
        }
        RenderSpeakerDisplayBox(s);
        RenderTemplateBox(s);
        var generating = model.Notes.GeneratingId == id;
        var notesErr = !generating && model.Notes.LastFailedId == id ? model.Notes.LastError : null;
        UiText.Set(NotesBtn, "Content", () => generating ? L.T("整理中…") : s.Notes is { IsEmpty: false } ? L.T("重新整理纪要") : L.T("生成纪要"));
        NotesBtn.IsEnabled = !generating && s.Id != model.LiveSessionId;
        ResumeBtn.Visibility = s.Id != model.LiveSessionId && !model.IsListening ? Visibility.Visible : Visibility.Collapsed;
        InsertLinesBtn.IsEnabled = s.Id != model.LiveSessionId;
        UiText.Set(NotesBtn, "ToolTip", () => generating ? L.T("AI 正在通读整场会议…") : s.Notes?.UpdatedAt is { } at ? L.F("纪要更新于 {0:M月d日 HH:mm}", at.ToLocalTime()) : "");
        var names = SpeakerLabels.Names(s);
        var builtIn = model.TemplateFor(s).BuiltIn;
        var key = string.Join("|", s.Id, model.Store.GroupOf(s.Id), L.Language, Theme.IsDark, model.Ai.HasKey, generating, notesErr ?? "", glossaryRevision, builtIn, displayMode,
            model.TemplateFor(s).Id,
            string.Join(",", names.OrderBy(n => n.Key).Select(n => $"{n.Key}={n.Value}")),
            s.Notes is { IsEmpty: false } ? System.Text.Json.JsonSerializer.Serialize(s.Notes) : "");
        if (key == notesKey && NotesHost.Content != null) { FinishDetail(s, keepTab, switched); return; }
        notesKey = key;
        NotesHost.Content = BuildNotesContent(s, generating, notesErr, names, builtIn, displayMode);
        FinishDetail(s, keepTab, switched);
    }

    private UIElement BuildNotesContent(Session s, bool generating, string? notesErr,
        Dictionary<int, string> names, bool builtIn, SpeakerDisplayMode displayMode)
    {
        if (s.Notes is { IsEmpty: false } n)
        {
            var context = model.GlossaryFor(s.Id);
            var view = model.Glossary.ScopeView(context.Template, context.Project);
            var review = GlossaryReview.ReviewTerms(n).ToDictionary(t => t.Name,
                t => model.GlossaryReview.Resolve(s.Id, t, context, model.Glossary, view), StringComparer.OrdinalIgnoreCase);
            TermReviewItem? Resolve(NoteTerm term) => review.GetValueOrDefault(term.Name.Trim());
            var rendered = NotesRenderer.Build(n, s.StartedAt, 14, cards: true, names: names, localizeHeadings: builtIn,
                termExtra: term => TermReviewButton(s.Id, term, Resolve(term)), displayMode: displayMode,
                termAction: () => ReviewButton(s.Id), foldTerm: term => Resolve(term)?.Status == TermReviewStatus.Known);
            if (!generating && string.IsNullOrEmpty(notesErr)) return rendered;

            var wrap = new StackPanel();
            wrap.Children.Add(BuildNotesStatusBanner(generating, notesErr));
            wrap.Children.Add(rendered);
            return wrap;
        }

        if (generating)
        {
            var stack = new StackPanel();
            stack.Children.Add(new TextBlock
            {
                Text = L.T("AI 正在通读整场会议，整理完整纪要…"),
                FontSize = 13.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = Theme.Primary,
            });
            stack.Children.Add(new ProgressBar
            {
                IsIndeterminate = true,
                Height = 4,
                Margin = new Thickness(0, 10, 0, 8),
                Foreground = Theme.Primary,
                Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xEC, 0xEE, 0xFC)),
                BorderThickness = new Thickness(0),
            });
            stack.Children.Add(new TextBlock
            {
                Style = (Style)FindResource("Helper"),
                Margin = new Thickness(0),
                Text = L.T("较长的会议可能需要 10 ~ 40 秒，完成后会自动显示在这里。"),
            });
            return new Border { Style = (Style)FindResource("Panel"), Child = stack };
        }

        if (!string.IsNullOrEmpty(notesErr))
        {
            return BuildNotesStatusBanner(generating: false, notesErr);
        }

        var emptyStack = new StackPanel();
        emptyStack.Children.Add(UiText.Bind(new TextBlock
        {
            Style = (Style)FindResource("Helper"), FontSize = 13, Margin = new Thickness(0),
            Text = model.Ai.HasKey ? L.T("这场会议还没有纪要，点击下方或右上角「生成纪要」即可开始整理。")
                                   : L.T("在「设置 › AI 服务」里接入一个大模型后可以生成纪要。完整的双语内容在「逐字稿」里。"),
        }, ("Text", () => model.Ai.HasKey ? L.T("这场会议还没有纪要，点击下方或右上角「生成纪要」即可开始整理。")
                                          : L.T("在「设置 › AI 服务」里接入一个大模型后可以生成纪要。完整的双语内容在「逐字稿」里。"))));
        if (s.Id != model.LiveSessionId)
        {
            var actionRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 12, 0, 0) };
            var btn = new Button
            {
                Content = model.Ai.HasKey ? L.T("生成纪要") : L.T("去配置 AI 服务"),
                Style = (Style)FindResource("PrimaryBtn"),
                Padding = new Thickness(16, 6, 16, 6),
            };
            btn.Click += Generate_Click;
            actionRow.Children.Add(btn);
            emptyStack.Children.Add(actionRow);
        }
        return new Border { Style = (Style)FindResource("Panel"), Child = emptyStack };
    }

    private Border BuildNotesStatusBanner(bool generating, string? notesErr)
    {
        var stack = new StackPanel();
        if (generating)
        {
            stack.Children.Add(new TextBlock
            {
                Text = L.T("AI 正在重新整理整场会议纪要…"),
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                Foreground = Theme.Primary,
            });
            stack.Children.Add(new ProgressBar
            {
                IsIndeterminate = true,
                Height = 4,
                Margin = new Thickness(0, 8, 0, 0),
                Foreground = Theme.Primary,
                Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xEC, 0xEE, 0xFC)),
                BorderThickness = new Thickness(0),
            });
            return new Border
            {
                Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xF3, 0xF5, 0xFF)),
                BorderBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xD5, 0xDA, 0xFA)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(14, 10, 14, 10),
                Margin = new Thickness(0, 0, 0, 12),
                Child = stack,
            };
        }

        stack.Children.Add(new TextBlock
        {
            Text = L.T("纪要生成未完成"),
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xB5, 0x47, 0x08)),
        });
        stack.Children.Add(new TextBlock
        {
            Text = notesErr ?? L.T("纪要这次没刷新"),
            FontSize = 12.5,
            Foreground = Theme.Ink,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 4, 0, 10),
        });
        var actions = new StackPanel { Orientation = Orientation.Horizontal };
        var retry = new Button
        {
            Content = L.T("重试生成"),
            Style = (Style)FindResource("PrimaryBtn"),
            Padding = new Thickness(14, 5, 14, 5),
        };
        retry.Click += Generate_Click;
        actions.Children.Add(retry);
        if (model.Notes.Status is NotesEngine.State.NoKey or NotesEngine.State.InvalidKey)
        {
            var cfg = new Button
            {
                Content = L.T("检查 AI 服务设置"),
                Style = (Style)FindResource("Btn"),
                Padding = new Thickness(12, 5, 12, 5),
                Margin = new Thickness(8, 0, 0, 0),
            };
            cfg.Click += Settings_Click;
            actions.Children.Add(cfg);
        }
        stack.Children.Add(actions);
        return new Border
        {
            Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xFF, 0xF5, 0xF0)),
            BorderBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xF5, 0xC6, 0xB3)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(14, 10, 14, 10),
            Margin = new Thickness(0, 0, 0, 12),
            Child = stack,
        };
    }

    private void OnNotesChanged()
    {
        if (waitingNotesSessionId is { } waiting && model.Notes.GeneratingId != waiting)
        {
            waitingNotesSessionId = null;
            if (model.Notes.LastFailedId == waiting && !string.IsNullOrWhiteSpace(model.Notes.LastError))
                model.Say(model.Notes.LastError);
        }
        RefreshSelectedDetails();
    }

    private void FinishDetail(Session s, bool keepTab, bool switched)
    {
        if (!keepTab && switched)
        {
            if (s.Notes is { IsEmpty: false }) TabNotes.IsChecked = true;
            else TabLines.IsChecked = true;
        }
        QueueSearch();
    }

    private SpeakersWindow? speakersWindow;
    private AskMeetingWindow? askWindow;
    private TodoCenterWindow? todoWindow;

    private void Todos_Click(object sender, RoutedEventArgs e)
    {
        if (todoWindow is { IsVisible: true })
        {
            todoWindow.Activate();
            return;
        }
        todoWindow = new TodoCenterWindow(model, id =>
        {
            ShowDetail(id, keepTab: false);
            TabNotes.IsChecked = true;
        }) { Owner = this };
        todoWindow.Closed += (_, _) => todoWindow = null;
        todoWindow.Show();
    }

    private void RefreshTodoBadge()
    {
        var pending = TodoCenter.Collect(model.Store).Count(t => !t.Done);
        TodoBadge.Visibility = pending > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (pending > 0) TodoBadgeText.Text = pending > 99 ? "99+" : pending.ToString();
    }

    private void AskMeeting_Click(object sender, RoutedEventArgs e)
    {
        if (selected == null) return;
        if (askWindow is { IsVisible: true } open && open.SessionId == selected)
        {
            open.Activate();
            return;
        }
        askWindow?.Close();
        askWindow = new AskMeetingWindow(model, selected) { Owner = this };
        askWindow.Show();
    }

    private void RenderSpeakers(Session session)
    {
        var voices = SpeakerLabels.VoiceNumbers(session);
        SpeakersPanel.Visibility = voices.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        UiText.Set(SpeakersCount, "Text", () => L.F("发言人 · {0} 人", voices.Count));
        var names = SpeakerLabels.Names(session);
        var mode = model.SpeakerDisplayFor(session);
        UiText.Set(SpeakersPreview, "Text", () => string.Join(" · ", voices.OrderBy(v => v.Value).Take(3)
            .Select(v => SpeakerLabels.Format(v.Value, names.GetValueOrDefault(v.Value), mode, num => L.F("发言人 {0}", num))))
            + (voices.Count > 3 ? $"  +{voices.Count - 3}" : ""));
    }

    private void Speakers_Click(object sender, RoutedEventArgs e)
    {
        if (selected == null) return;
        if (speakersWindow is { IsVisible: true } open && open.SessionId == selected)
        {
            open.Activate();
            return;
        }
        speakersWindow?.Close();
        speakersWindow = new SpeakersWindow(model, selected) { Owner = this };
        speakersWindow.Show();
    }

    public void ShowTab(bool notes)
    {
        TabNotes.IsChecked = notes;
        TabLines.IsChecked = !notes;
    }

    private void Tab_Checked(object sender, RoutedEventArgs e)
    {
        if (NotesScroll == null || CleanedPane == null || LinesScroll == null || AudioReplayBar == null) return;
        var notes = TabNotes.IsChecked == true;
        var cleaned = TabCleaned.IsChecked == true;
        NotesScroll.Visibility = notes ? Visibility.Visible : Visibility.Collapsed;
        CleanedPane.Visibility = cleaned ? Visibility.Visible : Visibility.Collapsed;
        LinesScroll.Visibility = !notes && !cleaned ? Visibility.Visible : Visibility.Collapsed;
        // One player for both: its bar goes with the tab that can play from a time (整理稿 or 逐字稿).
        if (cleaned && AudioReplayBar.Parent == LinesDock)
        {
            LinesDock.Children.Remove(AudioReplayBar);
            CleanedAudioSlot.Child = AudioReplayBar;
        }
        else if (!cleaned && AudioReplayBar.Parent == CleanedAudioSlot)
        {
            CleanedAudioSlot.Child = null;
            LinesDock.Children.Insert(1, AudioReplayBar);
        }
    }

    private void Search_Changed(object sender, TextChangedEventArgs e)
    {
        ClearMultiSelection();
        searchTimer.Stop();
        if (SearchBox.Text.Trim().Length == 0) RefreshList();
        else searchTimer.Start();
    }

    private void QueueSearch()
    {
        var revision = ++searchRevision;
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, new Action(() =>
        {
            if (revision != searchRevision) return;
            var query = SearchBox.Text.Trim();
            var relocate = query != appliedQuery || selected != appliedSession;
            var previousIndex = searchIndex;
            if (query.Length == 0)
            {
                ClearHighlights();
                searchMatches.Clear();
                searchIndex = -1;
                appliedQuery = query;
                appliedSession = selected;
                SearchNavigation.Visibility = Visibility.Collapsed;
                return;
            }
            searchMatches.Clear();
            searchIndex = -1;
            foreach (var box in SelectableText.Descendants(NotesHost))
                foreach (var range in box.Highlight(query)) searchMatches.Add(new SearchMatch(box, range));
            // The transcript is searched in its lines' text, not in boxes: most of them aren't made.
            for (var i = 0; i < lines.Count; i++)
            {
                AddHits(i, lines[i].Src, false);
                if (lines[i].DstVisibility == Visibility.Visible) AddHits(i, lines[i].Dst ?? "", true);
            }
            void AddHits(int line, string text, bool dst)
            {
                var n = 0;
                for (var at = text.IndexOf(query, StringComparison.OrdinalIgnoreCase); at >= 0; at = text.IndexOf(query, at + query.Length, StringComparison.OrdinalIgnoreCase))
                    searchMatches.Add(new SearchMatch(null, null, line, dst, n++));
            }
            highlighted = query;
            foreach (var box in SelectableText.Descendants(LinesList)) box.Highlight(query);
            appliedQuery = query;
            appliedSession = selected;
            SearchNavigation.Visibility = Visibility.Visible;
            if (searchMatches.Count > 0 && relocate) MoveSearch(1);
            else
            {
                searchIndex = searchMatches.Count == 0 ? -1 : Math.Clamp(previousIndex, 0, searchMatches.Count - 1);
                SearchCount.Text = searchMatches.Count == 0 ? "0 / 0" : $"{searchIndex + 1} / {searchMatches.Count}";
            }
        }));
    }

    private void MoveSearch(int direction)
    {
        if (searchMatches.Count == 0) return;
        searchIndex = (searchIndex + direction + searchMatches.Count) % searchMatches.Count;
        var match = searchMatches[searchIndex];
        ShowTab(match.Notes);
        UpdateLayout();
        var (box, range) = match.Notes ? (match.Box, match.Range) : LineHit(match);
        if (box != null)
        {
            var rect = range?.Start.GetCharacterRect(System.Windows.Documents.LogicalDirection.Forward) ?? Rect.Empty;
            if (rect.IsEmpty) box.BringIntoView();
            else box.BringIntoView(rect);
        }
        SearchCount.Text = $"{searchIndex + 1} / {searchMatches.Count}";
    }

    /// A transcript hit's box and range: its line is brought into view first, which makes it.
    private (SelectableText? Box, System.Windows.Documents.TextRange? Range) LineHit(SearchMatch match)
    {
        if (match.Line < 0 || match.Line >= lines.Count) return (null, null);
        if (FindChild<VirtualizingStackPanel>(LinesList) is { } panel) panel.BringIndexIntoViewPublic(match.Line);
        LinesList.UpdateLayout();
        if (LinesList.ItemContainerGenerator.ContainerFromIndex(match.Line) is not DependencyObject item) return (null, null);
        var boxes = SelectableText.Descendants(item).ToList();
        var box = match.InDst ? boxes.ElementAtOrDefault(1) : boxes.FirstOrDefault();
        var ranges = box?.Highlight(highlighted);
        return (box, ranges?.ElementAtOrDefault(match.Nth));
    }

    private static T? FindChild<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
            if (child is T found) return found;
            if (FindChild<T>(child) is { } deeper) return deeper;
        }
        return null;
    }

    /// A transcript line coming into view takes the search's highlight.
    private void LineBox_Loaded(object sender, RoutedEventArgs e)
    {
        if (highlighted.Length > 0 && sender is SelectableText box) box.Highlight(highlighted);
    }

    private void ClearHighlights()
    {
        highlighted = "";
        foreach (var box in searchMatches.Where(m => m.Box != null).Select(m => m.Box!).Distinct()) box.Highlight("");
        foreach (var box in SelectableText.Descendants(LinesList)) box.Highlight("");
    }

    private void PreviousMatch_Click(object sender, RoutedEventArgs e) => UiWatch.Time("search move", () => MoveSearch(-1));
    private void NextMatch_Click(object sender, RoutedEventArgs e) => UiWatch.Time("search move", () => MoveSearch(1));

    private void Search_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        if (searchTimer.IsEnabled)
        {
            searchTimer.Stop();
            RefreshList();
            e.Handled = true;
            return;
        }
        MoveSearch(Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? -1 : 1);
        e.Handled = true;
    }

    private void RefreshListeningProject()
    {
        var groups = model.Store.Groups;
        ListenProjectBox.Visibility = !model.IsListening && groups.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        ListenBtn.Margin = new Thickness(0, ListenProjectBox.Visibility == Visibility.Visible ? 8 : 14, 0, 0);
        var selectedProject = ListenProjectBox.SelectedValue as string;
        var options = SessionGroupOrder.ByName(groups).Prepend(new SessionGroup("", L.T("未分组"))).ToArray();
        if (ListenProjectBox.ItemsSource is IEnumerable<ComboBoxItem> old &&
            old.Select(item => ((string)item.Tag, (string)item.Content)).SequenceEqual(options.Select(g => (g.Id, g.Name)))) return;
        ListenProjectBox.ItemsSource = options.Select(g => new ComboBoxItem { Tag = g.Id, Content = g.Name }).ToArray();
        ListenProjectBox.SelectedValue = options.Any(g => g.Id == selectedProject) ? selectedProject : "";
    }

    private async void Listen_Click(object sender, RoutedEventArgs e)
    {
        var app = (App)Application.Current;
        if (model.ListeningRun is { } run)
        {
            app.RequestEndMeeting(run, sender as FrameworkElement);
        }
        else
        {
            await app.StartListening(GlossaryScopeUi.Project(ListenProjectBox));
            if (model.IsListening) ListenProjectBox.SelectedValue = "";
        }
        Refresh();
    }

    private async void ResumeMeeting_Click(object sender, RoutedEventArgs e)
    {
        if (selected == null) return;
        await ResumeSessionAsync(selected);
    }

    private async Task ResumeSessionAsync(string sessionId)
    {
        if (model.IsListening) return;
        await ((App)Application.Current).ResumeMeeting(sessionId);
        Refresh();
    }

    private void InsertLines_Click(object sender, RoutedEventArgs e)
    {
        if (selected == null || selected == model.LiveSessionId) return;
        var snap = model.Store.Snapshot(selected);
        if (snap == null) return;
        var entries = InsertLinesWindow.Ask(this, snap, model.Settings.SpeakerDisplay);
        if (entries == null || entries.Count == 0) return;
        var added = model.Store.InsertLines(selected, entries);
        if (added > 0)
        {
            ShowDetail(selected, keepTab: true);
            TabLines.IsChecked = true;
            model.Say(L.F("已补录 {0} 句内容，可点击「生成纪要」更新纪要", added));
        }
    }

    private bool fillingTemplates;
    private bool fillingSpeakerDisplay;

    private static string SpeakerDisplayLabel(SpeakerDisplayMode mode) => mode switch
    {
        SpeakerDisplayMode.NameWithNumber => L.T("姓名（编号）"),
        SpeakerDisplayMode.NumberOnly => L.T("仅编号（匿名）"),
        _ => L.T("仅姓名"),
    };

    private void ResetLineFilterUi()
    {
        fillingLineSpeakers = true;
        lineSpeakerFilter = "";
        LineSearchBox.Text = "";
        LineMatchOnlyBox.IsChecked = false;
        LineSpeakerFilterBox.SelectedIndex = 0;
        fillingLineSpeakers = false;
    }

    private void RenderLineSpeakerFilter()
    {
        if (LineSpeakerFilterBox.IsDropDownOpen) return;
        var current = lineSpeakerFilter;
        fillingLineSpeakers = true;
        LineSpeakerFilterBox.Items.Clear();
        var allItem = new ComboBoxItem { Content = L.T("全部发言人"), Tag = "" };
        LineSpeakerFilterBox.Items.Add(allItem);
        ComboBoxItem? match = allItem;
        foreach (var who in lines.Select(l => l.Who).Where(w => !string.IsNullOrWhiteSpace(w)).Distinct(StringComparer.Ordinal))
        {
            var item = new ComboBoxItem { Content = who, Tag = who };
            LineSpeakerFilterBox.Items.Add(item);
            if (string.Equals(who, current, StringComparison.Ordinal)) match = item;
        }
        LineSpeakerFilterBox.SelectedItem = match;
        if (match == allItem) lineSpeakerFilter = "";
        fillingLineSpeakers = false;
    }

    private void LineFilter_Changed(object sender, RoutedEventArgs e)
    {
        if (fillingLineSpeakers) return;
        lineSpeakerFilter = (LineSpeakerFilterBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "";
        ApplyLineFilter();
    }

    private void LineFilterClear_Click(object sender, RoutedEventArgs e)
    {
        ResetLineFilterUi();
        ApplyLineFilter();
    }

    private void ApplyLineFilter()
    {
        var who = lineSpeakerFilter;
        var q = LineSearchBox.Text.Trim();
        var matchOnly = LineMatchOnlyBox.IsChecked == true;
        var filteringRows = who.Length > 0 || (matchOnly && q.Length > 0);
        var hasAnyFilter = who.Length > 0 || q.Length > 0 || matchOnly;

        if (!filteringRows)
        {
            if (!ReferenceEquals(LinesList.ItemsSource, lines)) LinesList.ItemsSource = lines;
        }
        else
        {
            visibleLines.Clear();
            foreach (var vm in lines)
            {
                if (who.Length > 0 && !string.Equals(vm.Who, who, StringComparison.Ordinal)) continue;
                if (matchOnly && q.Length > 0)
                {
                    var hitSrc = vm.Src.Contains(q, StringComparison.OrdinalIgnoreCase);
                    var hitDst = vm.DstVisibility == Visibility.Visible && (vm.Dst?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false);
                    if (!hitSrc && !hitDst) continue;
                }
                visibleLines.Add(vm);
            }
            if (!ReferenceEquals(LinesList.ItemsSource, visibleLines)) LinesList.ItemsSource = visibleLines;
        }

        if (hasAnyFilter)
        {
            var matched = q.Length > 0
                ? (filteringRows ? visibleLines : lines).Count(vm =>
                    vm.Src.Contains(q, StringComparison.OrdinalIgnoreCase)
                    || (vm.DstVisibility == Visibility.Visible && (vm.Dst?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false)))
                : (filteringRows ? visibleLines.Count : lines.Count);
            LineFilterStatus.Text = q.Length > 0 && !matchOnly
                ? L.F("命中 {0} / {1} 句", matched, lines.Count)
                : L.F("已筛选 {0} / {1} 句", filteringRows ? visibleLines.Count : lines.Count, lines.Count);
            LineFilterStatus.Visibility = Visibility.Visible;
            LineFilterClearBtn.Visibility = Visibility.Visible;
            LinesToolbarHint.Visibility = Visibility.Collapsed;
        }
        else
        {
            LineFilterStatus.Visibility = Visibility.Collapsed;
            LineFilterClearBtn.Visibility = Visibility.Collapsed;
            LinesToolbarHint.Visibility = Visibility.Visible;
        }

        var highlightQuery = q.Length > 0 ? q : SearchBox.Text.Trim();
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, new Action(() =>
        {
            foreach (var box in SelectableText.Descendants(LinesList)) box.Highlight(highlightQuery);
        }));
        SyncLineBatchVisuals();
    }

    private void RenderSpeakerDisplayBox(Session s)
    {
        if (SpeakerDisplayBox.IsDropDownOpen) return;
        fillingSpeakerDisplay = true;
        SpeakerDisplayBox.Items.Clear();
        var current = s.SpeakerDisplay?.ToString() ?? "";
        var options = new (string Tag, string Text)[]
        {
            ("", L.F("跟随默认（{0}）", SpeakerDisplayLabel(model.Settings.SpeakerDisplay))),
            (nameof(SpeakerDisplayMode.Name), L.T("仅姓名")),
            (nameof(SpeakerDisplayMode.NameWithNumber), L.T("姓名（编号）")),
            (nameof(SpeakerDisplayMode.NumberOnly), L.T("仅编号（匿名）")),
        };
        foreach (var (tag, text) in options)
        {
            var item = new ComboBoxItem { Content = text, Tag = tag };
            SpeakerDisplayBox.Items.Add(item);
            if (tag == current) SpeakerDisplayBox.SelectedItem = item;
        }
        if (SpeakerDisplayBox.SelectedItem == null && SpeakerDisplayBox.Items.Count > 0) SpeakerDisplayBox.SelectedIndex = 0;
        fillingSpeakerDisplay = false;
    }

    private void SpeakerDisplay_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (fillingSpeakerDisplay || selected == null || SpeakerDisplayBox.SelectedItem is not ComboBoxItem { Tag: string tag }) return;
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
        TemplateBox.Items.Clear();
        var chosen = model.TemplateFor(s).Id;
        foreach (var t in model.Templates)
        {
            var item = UiText.Bind(new ComboBoxItem
            {
                Content = t.Id == model.Settings.DefaultTemplateId ? L.F("{0}（默认）", t.BuiltIn ? L.T(t.Name) : t.Name) : t.BuiltIn ? L.T(t.Name) : t.Name, Tag = t.Id, ToolTip = t.BuiltIn ? L.T(t.Description) : t.Description,
            }, ("Content", () => t.Id == model.Settings.DefaultTemplateId ? L.F("{0}（默认）", t.BuiltIn ? L.T(t.Name) : t.Name) : t.BuiltIn ? L.T(t.Name) : t.Name));
            TemplateBox.Items.Add(item);
            if (t.Id == chosen) TemplateBox.SelectedItem = item;
        }
        fillingTemplates = false;
    }

    /// A new template for this meeting: rewrite its notes in that shape (a live meeting picks it up
    /// at its next update).
    private void Template_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (fillingTemplates || selected == null || TemplateBox.SelectedItem is not ComboBoxItem { Tag: string tid }) return;
        var s = model.Store.Get(selected);
        if (s == null || model.TemplateFor(s).Id == tid) return;
        model.Store.SetTemplate(selected, tid == model.Settings.DefaultTemplateId ? null : tid);
        if (selected == model.LiveSessionId)
        {
            UiText.Set(NotesBtn, "ToolTip", () => L.T("下一次更新起按新模板整理"));
            model.Notes.UpdateNow();
            return;
        }
        if (model.Ai.HasKey && s.Lines.Count > 0)
        {
            model.Notes.Generate(selected);
            ShowDetail(selected, keepTab: true);
            TabNotes.IsChecked = true;
        }
    }

    private void Glossary_Click(object sender, RoutedEventArgs e) => ((App)Application.Current).OpenGlossary();

    private void StickyNotes_Click(object sender, RoutedEventArgs e) => ((App)Application.Current).OpenStickyNotes();

    /// 整理术语…, with how many differences still wait, so the card says what is left without opening it.
    private UIElement ReviewButton(string id) => TermAction(ReviewLabel(id), () =>
    {
        if (model.Store.Get(id) is not { } session) return;
        ReviewTerms(id, model.GlossaryReview.Collect([session], s => model.GlossaryFor(s.Id), model.Glossary,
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
        return TermAction(Label(item), () =>
        {
            var context = model.GlossaryFor(id);
            var current = GlossaryReview.ReviewTerms(model.Store.Get(id)?.Notes).FirstOrDefault(t => Glossary.SameText(t.Name, term.Name.Trim()));
            if (current == null) { RefreshSelectedDetails(); return; }
            if (model.GlossaryReview.Resolve(id, current, context, model.Glossary) is not { } fresh) return;
            if (fresh is { Status: TermReviewStatus.Known, Target: { } known })
                new GlossaryWindow(model, initialProject: known.Project, termId: known.TermId, reviewItem: fresh) { Owner = this }.ShowDialog();
            else ReviewTerms(id, [fresh]);
        });
    }

    private Button TermAction(string label, Action action)
    {
        var b = new Button { Content = label, Style = (Style)FindResource("GhostBtn"), FontSize = 12,
            Padding = new Thickness(4, 3, 4, 3), HorizontalAlignment = HorizontalAlignment.Left };
        b.Click += (_, _) => action();
        return b;
    }

    private void ReviewTerms(string id, IReadOnlyList<TermReviewItem> terms)
    {
        var window = new GlossaryCandidatesWindow(model, terms, meetingId: id) { Owner = this };
        window.ShowDialog();
        glossaryRevision++;
        if (selected == id) RefreshSelectedDetails();
    }

    /// Right-click on a transcript line: copy, correct the selected word into the glossary, or edit/delete the line.
    private void Src_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (sender is not SelectableText box) return;
        var picked = box.Selection.Text.Trim();
        var menu = new ContextMenu();
        menu.Items.Add(new MenuItem { Header = L.T("复制"), Command = ApplicationCommands.Copy, CommandTarget = box });
        var meetingId = selected;
        var usable = meetingId != null && picked.Length is > 0 and <= 30 && !picked.Contains('\n');
        var fix = new MenuItem
        {
            Header = usable ? L.F("改正「{0}」并加入词库…", picked) : L.T("选中认错的字，可以改正并加入词库"),
            IsEnabled = usable,
        };
        if (meetingId != null) fix.Click += (_, _) => FixWord(meetingId, picked);
        menu.Items.Add(fix);
        if (box.DataContext is LineVM vm && selected != null)
        {
            menu.Items.Add(new Separator());
            var edit = new MenuItem { Header = L.T("编辑此句…") };
            edit.Click += (_, _) => EditLine(vm);
            menu.Items.Add(edit);
            var del = new MenuItem
            {
                Header = L.T("删除此句"),
                Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xD5, 0x48, 0x4D)),
            };
            del.Click += (_, _) => DeleteLineConfirm(vm);
            menu.Items.Add(del);
            var delRange = new MenuItem { Header = L.T("删除至某一句…") };
            delRange.Click += (_, _) => StartLineRangeDelete(vm);
            menu.Items.Add(delRange);
            var trimAfter = new MenuItem
            {
                Header = L.T("从此句删至末尾…"),
                Foreground = Theme.Danger,
            };
            trimAfter.Click += (_, _) => ConfirmTrimFromLine(vm);
            menu.Items.Add(trimAfter);
            var batch = new MenuItem { Header = L.T("多选管理") };
            batch.Click += (_, _) => EnterLineBatchMode(vm.Id);
            menu.Items.Add(batch);
        }
        box.ContextMenu = menu;
    }

    private void EditLine_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: LineVM vm }) return;
        e.Handled = true;
        EditLine(vm);
    }

    private void EditLine(LineVM vm)
    {
        if (selected is not { } id || model.Store.Get(id) is not { } s) return;
        var line = s.Lines.FirstOrDefault(l => l.Id == vm.Id);
        if (line == null) return;
        var trailingCount = SessionStore.LinesAtOrAfter(s.Lines, line.T, line.Id).Count;
        if (LineEditWindow.Ask(this, vm.Who, vm.Time, line.Src, line.Dst, trailingCount) is not { } answer) return;
        switch (answer.Action)
        {
            case LineEditAction.DeleteSingle:
                if (model.DeleteLine(id, vm.Id))
                {
                    ShowDetail(id, keepTab: true);
                    model.Say(L.T("已删除该句"));
                }
                return;
            case LineEditAction.DeleteToEnd:
                ConfirmTrimFromLine(vm);
                return;
            case LineEditAction.PickRangeEnd:
                StartLineRangeDelete(vm);
                return;
        }
        if (model.UpdateLineText(id, vm.Id, answer.Src, answer.Dst))
        {
            ShowDetail(id, keepTab: true);
            model.Say(L.T("已保存修改"));
        }
    }

    private void DeleteLineConfirm(LineVM vm)
    {
        if (selected is not { } id || model.Store.Get(id) is not { } s) return;
        if (s.Lines.All(l => l.Id != vm.Id)) return;
        if (!LineEditWindow.ConfirmDelete(this)) return;
        if (model.DeleteLine(id, vm.Id))
        {
            ShowDetail(id, keepTab: true);
            model.Say(L.T("已删除该句"));
        }
    }

    private void FixWord(string id, string heard)
    {
        if (model.Store.Get(id) is not { } s) return;
        var count = s.Lines.Sum(l => Glossary.CountOf(l.Src, heard));
        if (TermFixWindow.Ask(this, heard, count) is not { } answer) return;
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
        var review = new GlossaryCandidatesWindow(model, [item with { Manual = true }], meetingId: id) { Owner = this };
        review.ShowDialog();
        if (review.SavedCount > 0 && answer.Everywhere) ApplyMeetingCorrection(id, heard, review.LastSavedText!);
    }

    private void ApplyMeetingCorrection(string id, string heard, string text)
    {
        var changed = model.CorrectMeeting(id, heard, text);
        if (changed > 0) model.Say(L.F("已加入词库，这场会议改正了 {0} 处", changed));
    }

    private void Templates_Click(object sender, RoutedEventArgs e) =>
        ((App)Application.Current).OpenTemplates(selected is { } id ? model.TemplateFor(model.Store.Get(id)).Id : null);

    private void Generate_Click(object sender, RoutedEventArgs e)
    {
        if (selected == null) return;
        StartGenerateNotes(selected);
    }

    private void StartGenerateNotes(string id)
    {
        var s = model.Store.Get(id);
        if (s == null) return;
        if (!model.Ai.HasKey)
        {
            model.Say(L.T("在「设置 › AI 服务」里接入一个大模型后可以生成纪要。"));
            ((App)Application.Current).OpenSettings();
            return;
        }
        if (s.Lines.Count == 0)
        {
            model.Say(L.T("这场会议还没有对话内容"));
            return;
        }
        waitingNotesSessionId = id;
        TabNotes.IsChecked = true;
        model.Notes.Generate(id);
        notesKey = null;
        ShowDetail(id, keepTab: true);
    }

    private void Export_Click(object sender, RoutedEventArgs e)
    {
        if (selected == null || sender is not Button button) return;
        var menu = new ContextMenu { PlacementTarget = button, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        var items = new (string Label, string Format)[]
        {
            ("Word 文档 (.docx)", "docx"),
            ("Markdown (.md)", "md"),
            ("HTML（不含图片）", "html"),
            ("HTML（含图片）", "html-images"),
            ("文本 (.txt)", "txt"),
            ("双语字幕 (.srt)", "srt-bilingual"),
            ("原文字幕 (.srt)", "srt-source"),
            ("双语字幕 (.vtt)", "vtt-bilingual"),
        };
        var hasCleaned = model.Store.Get(selected)?.Cleaned is { Paragraphs.Count: > 0 };
        foreach (var (label, fmt) in items)
        {
            if (fmt == "srt-bilingual" && hasCleaned)
            {
                menu.Items.Add(new Separator());
                foreach (var (cleanedLabel, cleanedFmt) in new[] { ("整理稿（Markdown）", "cleaned-md"), ("整理稿（纯文本）", "cleaned-txt") })
                {
                    var cleanedItem = UiText.Bind(new MenuItem(), ("Header", () => L.T(cleanedLabel)));
                    cleanedItem.Click += (_, _) => _ = ExportTo(cleanedFmt);
                    menu.Items.Add(cleanedItem);
                }
            }
            if (fmt == "srt-bilingual") menu.Items.Add(new Separator());
            var item = UiText.Bind(new MenuItem(), ("Header", () => L.T(label)));
            item.Click += (_, _) => _ = ExportTo(fmt);
            menu.Items.Add(item);
        }
        AddRecordingExport(menu, selected);
        button.ContextMenu = menu;
        menu.IsOpen = true;
    }

    private async Task ExportTo(string format)
    {
        if (selected == null || model.Store.Snapshot(selected) is not { } s) return;
        if ((format == "docx" && !WordExport.CanExport(s)) ||
            (format is "md" or "html" or "html-images" or "txt" && !TranscriptExport.CanExportMarkdown(s)))
        {
            model.Say(L.T("这场会议还没有对话内容"));
            return;
        }
        var (extension, filter) = format switch
        {
            "html" or "html-images" => (".html", "HTML (.html)"),
            "docx" => (".docx", L.T("Word 文档 (.docx)")),
            "md" or "cleaned-md" => (".md", "Markdown (.md)"),
            "srt-bilingual" => (".srt", L.T("双语字幕 (.srt)")),
            "srt-source" => (".srt", L.T("原文字幕 (.srt)")),
            "vtt-bilingual" => (".vtt", L.T("双语字幕 (.vtt)")),
            _ => (".txt", L.T("文本 (.txt)")),
        };
        var suffix = format is "cleaned-md" or "cleaned-txt" ? L.T("整理稿") : null;
        var dlg = new SaveFileDialog
        {
            FileName = s.SuggestedFileName(extension, suffix), Filter = filter + "|*" + extension,
            DefaultExt = extension, AddExtension = true,
        };
        if (dlg.ShowDialog(this) != true) return;
        var temporary = Path.Combine(Path.GetDirectoryName(dlg.FileName)!, $".huiyi-{Guid.NewGuid():N}.tmp");
        try
        {
            var utf8NoBom = new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
            switch (format)
            {
                case "html":
                case "html-images":
                    var folder = format == "html-images" ? model.Store.SessionFolder(s.Id) : null;
                    var display = model.Settings.SpeakerDisplay;
                    await Task.Run(() =>
                    {
                        using var writer = new StreamWriter(temporary);
                        HtmlExport.Write(writer, s, display, folder);
                    });
                    break;
                case "docx":
                    File.WriteAllBytes(temporary, WordExport.Create(s, model.Settings.SpeakerDisplay));
                    break;
                case "srt-bilingual":
                    File.WriteAllText(temporary, TranscriptExport.Srt(s, TranscriptExport.SubtitleTrack.Bilingual, includeSpeaker: false, model.Settings.SpeakerDisplay), utf8NoBom);
                    break;
                case "srt-source":
                    File.WriteAllText(temporary, TranscriptExport.Srt(s, TranscriptExport.SubtitleTrack.SourceOnly, includeSpeaker: false, model.Settings.SpeakerDisplay), utf8NoBom);
                    break;
                case "cleaned-md":
                case "cleaned-txt":
                    File.WriteAllText(temporary, TranscriptExport.Cleaned(s, model.Settings.SpeakerDisplay, markdown: format == "cleaned-md"), utf8NoBom);
                    break;
                case "vtt-bilingual":
                    File.WriteAllText(temporary, TranscriptExport.Vtt(s, TranscriptExport.SubtitleTrack.Bilingual, includeSpeaker: false, model.Settings.SpeakerDisplay), utf8NoBom);
                    break;
                default:
                    File.WriteAllText(temporary, TranscriptExport.Markdown(s, model.Settings.SpeakerDisplay));
                    break;
            }
            File.Move(temporary, dlg.FileName, overwrite: true);
            Native.Open(Path.GetDirectoryName(dlg.FileName)!);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            Log.Debug($"export: failed {error.GetType().Name}");
            Dialog.Confirm(this, L.T("导出失败"), L.T("请检查文件是否正被占用，以及保存位置是否可写。"), L.T("确定"));
        }
        finally { if (File.Exists(temporary)) { try { File.Delete(temporary); } catch (IOException) { } catch (UnauthorizedAccessException) { } } }
    }

    private void Detail_SizeChanged(object sender, SizeChangedEventArgs e)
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
        else if (TitleBox.ReadLocalValue(TextBox.MaxLinesProperty) != DependencyProperty.UnsetValue)
        {
            TitleBox.ClearValue(TextBox.TextWrappingProperty);
            TitleBox.ClearValue(TextBox.MaxLinesProperty);
            // WPF leaves the template scroll viewer capped when MaxLines returns to its default.
            if (TitleBox.Template.FindName("PART_ContentHost", TitleBox) is ScrollViewer host)
                host.ClearValue(MaxHeightProperty);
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
        SpeakersPanel.HorizontalAlignment = compact ? HorizontalAlignment.Left : HorizontalAlignment.Stretch;
        SpeakersPanel.Margin = compact ? new Thickness(0, 4, 0, 0) : new Thickness(16, 0, 0, 0);
    }

    private void HeaderToolbar_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (NotesTools == null) return;
        var compact = e.NewSize.Width < 780;
        Grid.SetRow(NotesTools, compact ? 1 : 0);
        Grid.SetColumn(NotesTools, compact ? 0 : 1);
        Grid.SetColumnSpan(NotesTools, compact ? 2 : 1);
        NotesTools.Margin = compact ? new Thickness(0, 8, 0, 0) : new Thickness(0);
    }

    private void Title_ToolTipOpening(object sender, ToolTipEventArgs e)
    {
        var isClipped = TitleBox.ExtentWidth > TitleBox.ViewportWidth || TitleBox.ExtentHeight > TitleBox.ViewportHeight;
        TitleTipText.Visibility = isClipped ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Title_LostFocus(object sender, RoutedEventArgs e) => SaveTitle();

    private void UserNotes_TextChanged(object sender, TextChangedEventArgs e)
    {
        UserNotesPlaceholder.Visibility = string.IsNullOrEmpty(UserNotesBox.Text) ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UserNotes_GotFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        UserNotesCard.BorderBrush = Theme.Primary;
    }

    private void UserNotes_LostFocus(object sender, RoutedEventArgs e)
    {
        UserNotesCard.BorderBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xE6, 0xE9, 0xF2));
        if (selected is not { } id || model.Store.Get(id) is not { } s) return;
        var next = string.IsNullOrWhiteSpace(UserNotesBox.Text) ? null : UserNotesBox.Text.Trim();
        if (string.Equals(s.UserNotes, next, StringComparison.Ordinal)) return;
        model.Store.SetUserNotes(id, next);
        UserNotesSavedHint.Foreground = Theme.OnAir;
        UserNotesSavedHint.Text = L.T("✓ 已保存");
    }

    private async void CaptureSnapshot_Click(object sender, RoutedEventArgs e)
    {
        if (selected is not { } id || model.Store.Snapshot(id) is not { } s) return;
        var prevState = WindowState;
        WindowState = WindowState.Minimized;
        await Task.Delay(180);
        byte[]? png = null;
        try { png = ScreenSnipWindow.Capture(); }
        finally { WindowState = prevState == WindowState.Minimized ? WindowState.Normal : prevState; Activate(); }
        if (png == null) return;
        var t = s.Id == model.LiveSessionId
            ? Math.Max(0, (DateTime.UtcNow - s.StartedAt.ToUniversalTime()).TotalSeconds)
            : s.Lines.LastOrDefault()?.T ?? 0;
        model.AttachSnapshot(id, t, png);
        ShowDetail(id, keepTab: true);
    }

    private void RenderSnapshots(Session session)
    {
        SnapshotsStrip.Children.Clear();
        var items = session.Snapshots;
        if (items == null || items.Count == 0)
        {
            SnapshotsCard.Visibility = Visibility.Collapsed;
            return;
        }
        SnapshotsCard.Visibility = Visibility.Visible;
        SnapshotsCountText.Text = L.F("{0} 张截图", items.Count);
        var folder = Path.Combine(model.Store.SessionFolder(session.Id), "snapshots");
        var localStart = session.StartedAt.ToLocalTime();

        foreach (var snap in items.OrderBy(x => x.T))
        {
            var imgPath = Path.Combine(folder, snap.FileName);
            if (!File.Exists(imgPath)) continue;

            var tile = new Border
            {
                Width = 204,
                Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xF8, 0xF9, 0xFC)),
                BorderBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xE6, 0xE9, 0xF2)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(8),
                Margin = new Thickness(0, 0, 10, 0),
            };
            var stack = new StackPanel();

            var bmp = new System.Windows.Media.Imaging.BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
            bmp.DecodePixelWidth = 360;
            bmp.UriSource = new Uri(imgPath);
            bmp.EndInit();
            bmp.Freeze();

            var thumbBorder = new Border
            {
                Height = 104,
                CornerRadius = new CornerRadius(7),
                ClipToBounds = true,
                Cursor = Cursors.Hand,
                Background = System.Windows.Media.Brushes.Black,
                Child = new Image { Source = bmp, Stretch = System.Windows.Media.Stretch.UniformToFill },
                ToolTip = L.T("点击查看大图"),
            };
            var capturedPath = imgPath;
            var capturedTime = NotesPrompt.ClockAt(localStart, snap.T);
            thumbBorder.MouseLeftButtonUp += (_, _) => ShowImageLightbox(capturedPath, capturedTime, snap.Caption);
            stack.Children.Add(thumbBorder);

            var meta = new DockPanel { Margin = new Thickness(0, 7, 0, 0) };
            var delBtn = new Button
            {
                Content = "×",
                Style = (Style)FindResource("GhostBtn"),
                FontSize = 12,
                Padding = new Thickness(5, 0, 5, 0),
                ToolTip = L.T("删除截图"),
            };
            var snapId = snap.Id;
            var sid = session.Id;
            delBtn.Click += (_, _) =>
            {
                model.Store.RemoveSnapshot(sid, snapId);
                ShowDetail(sid, keepTab: true);
            };
            DockPanel.SetDock(delBtn, Dock.Right);
            meta.Children.Add(delBtn);

            if (string.IsNullOrWhiteSpace(snap.Caption) && model.Ai.HasKey)
            {
                var visionBtn = new Button
                {
                    Content = L.T("AI 识图"),
                    Style = (Style)FindResource("GhostBtn"),
                    FontSize = 11,
                    Foreground = Theme.Primary,
                    Padding = new Thickness(6, 0, 6, 0),
                    Margin = new Thickness(0, 0, 2, 0),
                };
                visionBtn.Click += async (_, _) =>
                {
                    visionBtn.IsEnabled = false;
                    visionBtn.Content = L.T("识图中…");
                    var ok = await model.DescribeSnapshotAsync(sid, snapId);
                    if (!ok) model.Say(L.T("当前模型暂不支持识图，请换用支持视觉的模型"));
                    ShowDetail(sid, keepTab: true);
                };
                DockPanel.SetDock(visionBtn, Dock.Right);
                meta.Children.Add(visionBtn);
            }

            meta.Children.Add(new TextBlock
            {
                Text = capturedTime,
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = Theme.Primary,
                VerticalAlignment = VerticalAlignment.Center,
            });
            stack.Children.Add(meta);

            if (!string.IsNullOrWhiteSpace(snap.Caption))
            {
                stack.Children.Add(new TextBlock
                {
                    Text = snap.Caption,
                    FontSize = 11.5,
                    Foreground = Theme.Grey,
                    TextWrapping = TextWrapping.Wrap,
                    MaxHeight = 46,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    Margin = new Thickness(0, 4, 0, 0),
                    ToolTip = snap.Caption,
                });
            }

            tile.Child = stack;
            SnapshotsStrip.Children.Add(tile);
        }
    }

    private void ShowImageLightbox(string imagePath, string clock, string? caption)
    {
        if (!File.Exists(imagePath)) return;
        var full = new System.Windows.Media.Imaging.BitmapImage();
        full.BeginInit();
        full.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
        full.UriSource = new Uri(imagePath);
        full.EndInit();
        full.Freeze();

        var win = new Window
        {
            Owner = this,
            Title = $"{L.T("会议截图")} · {clock}",
            Width = Math.Min(1100, SystemParameters.WorkArea.Width * 0.85),
            Height = Math.Min(760, SystemParameters.WorkArea.Height * 0.85),
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x16, 0x18, 0x22)),
        };
        var dock = new DockPanel();
        if (!string.IsNullOrWhiteSpace(caption))
        {
            var capBar = new Border
            {
                Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x1F, 0x22, 0x33)),
                Padding = new Thickness(18, 12, 18, 12),
                Child = new TextBlock
                {
                    Text = caption,
                    Foreground = System.Windows.Media.Brushes.White,
                    FontSize = 13,
                    TextWrapping = TextWrapping.Wrap,
                },
            };
            DockPanel.SetDock(capBar, Dock.Bottom);
            dock.Children.Add(capBar);
        }
        dock.Children.Add(new Image { Source = full, Stretch = System.Windows.Media.Stretch.Uniform, Margin = new Thickness(14) });
        win.Content = dock;
        win.KeyDown += (_, e) => { if (e.Key == Key.Escape) win.Close(); };
        win.ShowDialog();
    }

    private void ExpandNotes_Click(object sender, RoutedEventArgs e)
    {
        if (selected is not { } id || model.Store.Snapshot(id) is not { } s) return;
        new ScratchpadWindow(s, text =>
        {
            model.Store.SetUserNotes(id, text);
            UserNotesBox.Text = text ?? "";
            UserNotesPlaceholder.Visibility = string.IsNullOrEmpty(UserNotesBox.Text) ? Visibility.Visible : Visibility.Collapsed;
            UserNotesSavedHint.Foreground = Theme.OnAir;
            UserNotesSavedHint.Text = L.T("✓ 已保存");
        }) { Owner = this }.ShowDialog();
    }

    private void RenderAudioSection(Session session)
    {
        if (trimmingAudio && trimmingSessionId == session.Id) return;
        var path = AudioArchive.FindAudioFile(model.Store.SessionFolder(session.Id));
        ApplyAudioPath(path);
    }

    private void ApplyAudioPath(string? path)
    {
        if (!string.Equals(path, currentAudioPath, StringComparison.OrdinalIgnoreCase))
        {
            audioTimer.Stop();
            audioPlayer.Unload();
        }
        currentAudioPath = path;
        AudioFileActions.Visibility = path != null ? Visibility.Visible : Visibility.Collapsed;
        foreach (var line in lines) line.CanReplay = path != null;
        AudioFileMissing.Visibility = path == null && selected != model.Store.LiveId ? Visibility.Visible : Visibility.Collapsed;
        if (path != null)
        {
            if (audioPlayer.Load(path))
            {
                RefreshAudioBar();
            }
            else
            {
                AudioPlayGlyph.Text = "\uE768";
                AudioClockText.Text = "00:00 / 00:00";
                updatingAudioSlider = true;
                AudioSlider.Value = 0;
                updatingAudioSlider = false;
            }
        }
        UpdateTimelineBarState();
    }

    private void RefreshAudioBar()
    {
        if (audioPlayer.LastError is { } audioErr)
        {
            audioPlayer.ClearError();
            model.Say(L.T(audioErr));
        }
        if (currentAudioPath == null || !audioPlayer.IsLoaded)
        {
            audioTimer.Stop();
            return;
        }
        AudioPlayGlyph.Text = audioPlayer.IsPlaying ? "\uE769" : "\uE768";
        var pos = audioPlayer.PositionSeconds;
        var dur = Math.Max(0.1, audioPlayer.DurationSeconds);
        AudioClockText.Text = $"{TranscriptExport.Clock(pos)} / {TranscriptExport.Clock(dur)}";
        if (!draggingAudioSlider)
        {
            updatingAudioSlider = true;
            try
            {
                AudioSlider.Maximum = dur;
                AudioSlider.Value = Math.Clamp(pos, 0, dur);
            }
            finally
            {
                updatingAudioSlider = false;
            }
            SyncActiveLyric(pos, scrollIntoView: audioPlayer.IsPlaying, clampToFirst: false);
        }
        if (audioPlayer.IsPlaying && !audioTimer.IsEnabled) audioTimer.Start();
        else if (!audioPlayer.IsPlaying && audioTimer.IsEnabled) audioTimer.Stop();
    }

    private void PlayLine_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: LineVM vm }) return;
        e.Handled = true;
        PlayFrom(vm.T);
    }

    /// Plays the meeting's recording from `t` seconds (a transcript line's or a 整理稿 paragraph's start).
    private void PlayFrom(double t)
    {
        if (selected is not { } id) return;
        var path = AudioArchive.FindAudioFile(model.Store.SessionFolder(id));
        ApplyAudioPath(path);
        if (path == null)
        {
            model.Say(L.T("本场会议未保留本地录音，可在「设置 › 会议」开启录音回听"));
            return;
        }
        lyricFollowPaused = false;
        AudioFollowBtn.Visibility = Visibility.Collapsed;
        if (!audioPlayer.PlayFrom(path, Math.Max(0, t - 0.15)))
        {
            var err = audioPlayer.LastError;
            audioPlayer.ClearError();
            model.Say(L.T(err ?? "无法播放本场录音，请检查系统播放设备后重试。"));
        }
        SyncActiveLyric(Math.Max(0, t), scrollIntoView: true, clampToFirst: true, forceScroll: true);
        RefreshAudioBar();
    }

    private void AudioPlay_Click(object sender, RoutedEventArgs e)
    {
        if (currentAudioPath == null) return;
        if (!audioPlayer.IsLoaded && !audioPlayer.Load(currentAudioPath))
        {
            var loadErr = audioPlayer.LastError;
            audioPlayer.ClearError();
            model.Say(L.T(loadErr ?? "无法加载本场本地录音，请稍后重试。"));
            RefreshAudioBar();
            return;
        }
        if (!audioPlayer.Toggle())
        {
            var playErr = audioPlayer.LastError;
            audioPlayer.ClearError();
            model.Say(L.T(playErr ?? "无法播放本场录音，请检查系统播放设备后重试。"));
        }
        RefreshAudioBar();
    }

    private void AudioSlider_Down(object sender, MouseButtonEventArgs e)
    {
        draggingAudioSlider = true;
        lyricFollowPaused = false;
        AudioFollowBtn.Visibility = Visibility.Collapsed;
    }

    private void AudioSlider_Up(object sender, MouseButtonEventArgs e)
    {
        draggingAudioSlider = false;
        var val = AudioSlider.Value;
        if (audioPlayer.IsLoaded)
        {
            audioPlayer.Seek(val);
            RefreshAudioBar();
        }
        SyncActiveLyric(val, scrollIntoView: true, clampToFirst: true, forceScroll: true);
    }

    private void AudioSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (updatingAudioSlider) return;
        var val = AudioSlider.Value;
        var dur = TimelineDurationSeconds();
        AudioClockText.Text = $"{TranscriptExport.Clock(val)} / {TranscriptExport.Clock(dur)}";
        SyncActiveLyric(val, scrollIntoView: true, clampToFirst: true, forceScroll: !draggingAudioSlider);
        if (!draggingAudioSlider && audioPlayer.IsLoaded)
        {
            audioPlayer.Seek(val);
            RefreshAudioBar();
        }
    }

    private void AudioDelete_Click(object sender, RoutedEventArgs e)
    {
        if (selected is not { } id) return;
        if (!Dialog.Confirm(this, L.T("删除本场本地录音？"), L.T("仅删除本机保存的录音文件，逐字稿与会议纪要不受影响。"), L.T("删除"), danger: true))
            return;
        audioTimer.Stop();
        audioPlayer.Unload();
        currentAudioPath = null;
        var folder = model.Store.SessionFolder(id);
        AudioArchive.DeleteAudioFiles(folder);
        var path = AudioArchive.FindAudioFile(folder);
        model.Store.SetHasAudio(id, path != null);
        ApplyAudioPath(path);
    }

    private void StarLine_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: LineVM vm } || selected is not { } id) return;
        e.Handled = true;
        vm.Starred = model.Store.ToggleLineStar(id, vm.Id);
    }

    private void LineSpeaker_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: LineVM vm } chip || selected is not { } id) return;
        e.Handled = true;
        LineSpeakerMenu.Open(chip, this, model, id, vm, () => ShowDetail(id, keepTab: true));
    }

    private void Title_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        SaveTitle();
        Keyboard.ClearFocus();
    }

    private void SaveTitle()
    {
        if (selected == null || model.Store.Get(selected) is not { } s) return;
        var t = TitleBox.Text.Trim();
        if (t.Length > 0 && t != s.DisplayTitle) model.Store.Rename(selected, t);
    }
}
