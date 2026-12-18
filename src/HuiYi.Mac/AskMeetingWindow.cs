using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using HuiYi.Localization;

namespace HuiYi.Mac;

/// AI 追问: follow-up questions about one meeting, or every meeting in its group.
public sealed class AskMeetingWindow : Window
{
    private static readonly IBrush Ground = Palette.Ground;
    private static readonly IBrush HoverBack = Palette.SurfaceHover;
    private static readonly IBrush WarnBack = Palette.WarnSoft;
    private static readonly IBrush WarnLine = Palette.WarnBorder;
    private static readonly IBrush WarnText = Palette.Warn;
    private static readonly IBrush DangerBack = Palette.DangerSoft;
    private static readonly IBrush DangerText = Palette.Danger;

    private readonly MacAppModel model;
    private readonly string? groupId;
    private readonly string? groupName;
    private readonly List<QaTurn> history = [];
    private readonly TextBlock metaText = new() { FontSize = 12, Foreground = Palette.Grey, Margin = new Thickness(0, 2, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly Button clearBtn;
    private readonly ScrollViewer emptyScroll;
    private readonly Border noKeyBanner;
    private readonly ScrollViewer chatScroll;
    private readonly StackPanel chatPanel = new() { Margin = new Thickness(20, 16, 20, 12) };
    private readonly Border errorBar;
    private readonly TextBlock errorText = new() { Foreground = DangerText, FontSize = 12.5, TextWrapping = TextWrapping.Wrap };
    private readonly Border composer;
    private readonly TextBox input;
    private readonly Ellipse modelDot = new() { Width = 6.5, Height = 6.5, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock modelLabel = new() { FontSize = 11.5, Foreground = Palette.Grey, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button sendBtn;
    private Border? thinking;
    private bool groupScope;
    private bool busy;

    public string SessionId { get; }

    public AskMeetingWindow() : this(null!, "") { }

    public AskMeetingWindow(MacAppModel model, string sessionId, bool startInGroup = false)
    {
        this.model = model;
        SessionId = sessionId;
        var session = model?.Store.Snapshot(sessionId);
        groupId = session != null ? model!.Store.GroupOf(sessionId) : null;
        groupName = groupId != null ? model!.Store.Groups.FirstOrDefault(g => g.Id == groupId)?.Name : null;
        groupScope = startInGroup && !string.IsNullOrEmpty(groupId);
        UiText.Set(this, TitleProperty, () => L.T("AI 追问"));
        Width = 620;
        Height = 700;
        MinWidth = 480;
        MinHeight = 520;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = Ground;
        Foreground = Palette.Ink;
        Icon = Icons.Window();
        var root = new DockPanel();

        // The header: the meeting, its numbers, 仅本场 / 同分组, 清空.
        var head = new DockPanel();
        var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
        if (!string.IsNullOrEmpty(groupId) && !string.IsNullOrEmpty(groupName))
        {
            var seg = new StackPanel { Orientation = Orientation.Horizontal };
            var single = UiText.Bind(new RadioButton { GroupName = "qaScope", IsChecked = !groupScope, Padding = new Thickness(10, 4) }, (ContentControl.ContentProperty, () => L.T("仅本场")));
            var count = GroupSessions().Count;
            var group = UiText.Bind(new RadioButton { GroupName = "qaScope", IsChecked = groupScope, Padding = new Thickness(10, 4) }, (ContentControl.ContentProperty, () => L.F("同分组 ({0})", count)));
            single.Classes.Add("tab");
            group.Classes.Add("tab");
            single.IsCheckedChanged += (_, _) => { if (single.IsChecked == true) { groupScope = false; RefreshMeta(); } };
            group.IsCheckedChanged += (_, _) => { if (group.IsChecked == true) { groupScope = true; RefreshMeta(); } };
            seg.Children.Add(single);
            seg.Children.Add(group);
            right.Children.Add(new Border { Background = Palette.SegTrack, CornerRadius = new CornerRadius(7), Padding = new Thickness(2), Child = seg });
        }
        clearBtn = UiText.Bind(new Button { FontSize = 12, Padding = new Thickness(8, 4), Margin = new Thickness(8, 0, 0, 0), IsVisible = false },
            (ContentControl.ContentProperty, () => L.T("清空")));
        clearBtn.Classes.Add("ghost");
        ToolTip.SetTip(clearBtn, L.T("清空当前对话记录"));
        clearBtn.Click += (_, _) => ClearConversation();
        right.Children.Add(clearBtn);
        DockPanel.SetDock(right, Dock.Right);
        head.Children.Add(right);
        var badge = Badges.Soft("✦", 34, 16);
        badge.Margin = new Thickness(0, 0, 12, 0);
        DockPanel.SetDock(badge, Dock.Left);
        head.Children.Add(badge);
        var titles = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        titles.Children.Add(new TextBlock { Text = session?.DisplayTitle ?? L.T("AI 追问"), FontSize = 15, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
        titles.Children.Add(metaText);
        head.Children.Add(titles);
        var headBar = Badges.Bar(head, top: true);
        headBar.Padding = new Thickness(20, 14);
        root.Children.Add(headBar);

        // The composer at the bottom.
        var bottom = new StackPanel { Margin = new Thickness(20, 8, 20, 16) };
        errorBar = new Border { Background = DangerBack, CornerRadius = new CornerRadius(8), Padding = new Thickness(12, 7), Margin = new Thickness(0, 0, 0, 8), IsVisible = false, Child = errorText };
        bottom.Children.Add(errorBar);
        input = UiText.Bind(new TextBox
        {
            FontSize = 13.5, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MaxHeight = 110, MinHeight = 36,
            VerticalContentAlignment = VerticalAlignment.Top,
        }, (TextBox.PlaceholderTextProperty, () => L.T("输入想追问的问题，例如：这次会议确定的核心结论是什么？")));
        input.Classes.Add("bare");
        input.TextChanged += (_, _) => UpdateInput();
        input.GotFocus += (_, _) => composer!.BorderBrush = Palette.Primary;
        input.LostFocus += (_, _) => composer!.BorderBrush = Badges.Subtle;
        // Enter sends, ⇧Enter starts a new line.
        input.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key != Key.Enter || e.KeyModifiers != KeyModifiers.None) return;
            e.Handled = true;
            _ = SendAsync(input.Text ?? "");
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        var util = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
        sendBtn = UiText.Bind(new Button { Padding = new Thickness(16, 6), FontSize = 12.5 }, (ContentControl.ContentProperty, () => L.T("发送 ↑")));
        sendBtn.Classes.Add("primary");
        sendBtn.Click += (_, _) => _ = SendAsync(input.Text ?? "");
        DockPanel.SetDock(sendBtn, Dock.Right);
        util.Children.Add(sendBtn);
        var chip = new Border { Background = Ground, CornerRadius = new CornerRadius(10), Padding = new Thickness(8, 3, 9, 3), Cursor = new Cursor(StandardCursorType.Hand),
            Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { modelDot, modelLabel } } };
        chip.PointerReleased += (_, _) => App.Instance.OpenSettings(1);
        var left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        left.Children.Add(chip);
        left.Children.Add(UiText.Bind(new TextBlock { FontSize = 11, Foreground = Palette.Grey2, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) },
            (TextBlock.TextProperty, () => L.T("Enter 发送 · Shift+Enter 换行"))));
        util.Children.Add(left);
        composer = new Border
        {
            Background = Palette.Surface, BorderBrush = Badges.Subtle, BorderThickness = new Thickness(1.2), CornerRadius = new CornerRadius(14),
            Padding = new Thickness(14, 10, 12, 10), BoxShadow = new BoxShadows(new BoxShadow { OffsetY = 2, Blur = 14, Color = Color.FromArgb(0x0D, 0x1E, 0x22, 0x35) }),
            Child = new StackPanel { Children = { input, util } },
        };
        bottom.Children.Add(composer);
        DockPanel.SetDock(bottom, Dock.Bottom);
        root.Children.Add(bottom);

        // The middle: what to ask (four starters), or the conversation.
        var hero = new StackPanel { MaxWidth = 540, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(24, 24, 24, 16) };
        var heroIcon = Badges.Soft("✦", 52, 24, 16);
        heroIcon.HorizontalAlignment = HorizontalAlignment.Center;
        heroIcon.Margin = new Thickness(0, 0, 0, 14);
        hero.Children.Add(heroIcon);
        hero.Children.Add(UiText.Bind(new TextBlock { FontSize = 19, FontWeight = FontWeight.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, TextAlignment = TextAlignment.Center },
            (TextBlock.TextProperty, () => L.T("想从这场会议里了解什么？"))));
        hero.Children.Add(UiText.Bind(new TextBlock { FontSize = 12.5, Foreground = Palette.Grey, HorizontalAlignment = HorizontalAlignment.Center, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 22) },
            (TextBlock.TextProperty, () => L.T("基于完整双语逐字稿、标星重点与个人随手记作答，也可切换「同分组」跨多场对比"))));
        var starters = new UniformGrid { Columns = 2, Margin = new Thickness(-5, 0) };
        (string Icon, string Title, string Desc, string Prompt)[] items =
        [
            ("✉", "写跟进邮件", "整理核心结论与行动项，生成可直接发送的邮件", MeetingQa.QuickPrompts[0].PromptKey),
            ("⚠", "提炼争议与风险", "梳理分歧点、未决问题与潜在阻塞项", MeetingQa.QuickPrompts[1].PromptKey),
            ("◎", "按发言人总结", "逐一归纳每位参与者的核心观点与承诺", MeetingQa.QuickPrompts[2].PromptKey),
            ("#", "核对数字与时间", "列出所有日期、金额、比例与截止节点", MeetingQa.QuickPrompts[3].PromptKey),
        ];
        foreach (var it in items) starters.Children.Add(Starter(it.Icon, it.Title, it.Desc, it.Prompt));
        hero.Children.Add(starters);
        var setup = UiText.Bind(new Button { Padding = new Thickness(14, 6), FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) },
            (ContentControl.ContentProperty, () => L.T("去配置 AI 服务 →")));
        setup.Classes.Add("primary");
        setup.Click += (_, _) => App.Instance.OpenSettings(1);
        DockPanel.SetDock(setup, Dock.Right);
        var bannerText = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        bannerText.Children.Add(UiText.Bind(new TextBlock { FontSize = 13, FontWeight = FontWeight.SemiBold, Foreground = WarnText }, (TextBlock.TextProperty, () => L.T("尚未配置 AI 大模型"))));
        bannerText.Children.Add(UiText.Bind(new TextBlock { FontSize = 12, Foreground = WarnText, Opacity = 0.85, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) },
            (TextBlock.TextProperty, () => L.T("接入 DeepSeek、通义千问或豆包等任意模型后，即可随时追问会议细节。"))));
        noKeyBanner = new Border
        {
            Background = WarnBack, BorderBrush = WarnLine, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12),
            Padding = new Thickness(16, 12, 14, 12), Margin = new Thickness(0, 18, 0, 0), Child = new DockPanel { Children = { setup, bannerText } },
        };
        hero.Children.Add(noKeyBanner);
        emptyScroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = hero };
        chatScroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = chatPanel, IsVisible = false };
        root.Children.Add(new Grid { Children = { emptyScroll, chatScroll } });
        Content = root;
        if (model == null) return;
        RefreshMeta();
        RefreshAi();
        model.Ai.Changed += OnAiChanged;
        Closed += (_, _) => model.Ai.Changed -= OnAiChanged;
        Opened += (_, _) => input.Focus();
    }

    private void OnAiChanged() => Dispatcher.UIThread.Post(RefreshAi);

    private void RefreshMeta()
    {
        if (groupScope && !string.IsNullOrEmpty(groupId) && !string.IsNullOrEmpty(groupName))
        {
            metaText.Text = L.F("分组「{0}」· 共 {1} 场会议跨会问答", groupName, GroupSessions().Count);
            return;
        }
        if (model.Store.Snapshot(SessionId) is not { } s) { metaText.Text = ""; return; }
        var speakers = SpeakerLabels.VoiceNumbers(s.Lines).Count;
        var starred = s.Lines.Count(l => l.Starred == true);
        var parts = new List<string> { s.StartedAt.ToLocalTime().ToString("MM-dd HH:mm"), L.F("{0} 句逐字稿", s.Lines.Count) };
        if (speakers > 0) parts.Add(L.F("{0} 位发言人", speakers));
        if (starred > 0) parts.Add(L.F("{0} 句标星", starred));
        metaText.Text = string.Join(" · ", parts);
    }

    private void RefreshAi()
    {
        var ready = model.Ai.HasKey;
        noKeyBanner.IsVisible = !ready;
        modelDot.Fill = ready ? Palette.OnAir : Palette.Warn;
        modelLabel.Text = ready ? model.Ai.Describe : L.T("未配置 AI 服务 · 点击去设置");
        modelLabel.Foreground = ready ? Palette.Grey : WarnText;
        UpdateInput();
    }

    private void UpdateInput() => sendBtn.IsEnabled = !busy && !string.IsNullOrWhiteSpace(input.Text);

    private Border Starter(string glyph, string title, string desc, string prompt)
    {
        var top = new StackPanel { Orientation = Orientation.Horizontal };
        var g = Badges.Soft(glyph, 24, 12, 7);
        g.Margin = new Thickness(0, 0, 8, 0);
        top.Children.Add(g);
        top.Children.Add(new TextBlock { Text = L.T(title), FontSize = 13.5, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        var card = new Border
        {
            Background = Palette.Surface, BorderBrush = Badges.Subtle, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12),
            Padding = new Thickness(14, 12), Margin = new Thickness(5), Cursor = new Cursor(StandardCursorType.Hand),
            Child = new StackPanel
            {
                Children = { top, new TextBlock { Text = L.T(desc), FontSize = 11.5, Foreground = Palette.Grey, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0), LineHeight = 17 } },
            },
        };
        card.PointerEntered += (_, _) => { card.Background = HoverBack; card.BorderBrush = Palette.Primary; };
        card.PointerExited += (_, _) => { card.Background = Palette.Surface; card.BorderBrush = Badges.Subtle; };
        card.PointerReleased += (_, _) => _ = SendAsync(L.T(prompt));
        return card;
    }

    private List<Session> GroupSessions() => string.IsNullOrEmpty(groupId) ? [] : model.Store.All
        .Where(s => !model.Store.IsArchived(s.Id) && model.Store.GroupOf(s.Id) == groupId)
        .Select(s => model.Store.Snapshot(s.Id) ?? s).ToList();

    private void ClearConversation()
    {
        if (busy) return;
        history.Clear();
        chatPanel.Children.Clear();
        emptyScroll.IsVisible = true;
        chatScroll.IsVisible = false;
        clearBtn.IsVisible = false;
        errorBar.IsVisible = false;
        input.Focus();
    }

    private async Task SendAsync(string raw)
    {
        var q = raw.Trim();
        if (busy || q.Length == 0) return;
        if (!model.Ai.HasKey)
        {
            ShowError(L.T("请先配置 AI 大模型后再提问，点击下方「未配置 AI 服务」可直达设置。"));
            return;
        }
        busy = true;
        errorBar.IsVisible = false;
        input.Text = "";
        UpdateInput();
        emptyScroll.IsVisible = false;
        chatScroll.IsVisible = true;
        clearBtn.IsVisible = true;
        AppendUser(q);
        ShowThinking();
        try
        {
            string answer;
            if (groupScope && !string.IsNullOrEmpty(groupId))
            {
                var sessions = GroupSessions();
                if (sessions.Count == 0 && model.Store.Snapshot(SessionId) is { } single) sessions = [single];
                answer = await MeetingQa.AskGroupAsync(model.Ai, sessions, groupName ?? "", q, history, model.Settings.SpeakerDisplay);
            }
            else
            {
                if (model.Store.Snapshot(SessionId) is not { } snap)
                {
                    RemoveThinking();
                    ShowError(L.T("会议不存在或已被删除"));
                    return;
                }
                answer = await MeetingQa.AskSessionAsync(model.Ai, snap, q, history, model.Settings.SpeakerDisplay);
            }
            RemoveThinking();
            history.Add(new QaTurn(q, answer, DateTime.UtcNow));
            AppendAnswer(answer);
        }
        catch (AiException ex)
        {
            RemoveThinking();
            ShowError(ex.Failure switch
            {
                AiFailure.InvalidKey => L.T("AI 服务的 key 不可用，请到设置里检查。"),
                AiFailure.Forbidden => AiClient.FormatForbiddenError(ex.Detail),
                AiFailure.RateLimited => L.T("请求有点频繁，稍等几秒再试。"),
                _ => L.T("这次没连上 AI 服务，请稍后再试。"),
            });
        }
        catch (Exception ex)
        {
            RemoveThinking();
            Log.Debug($"qa: failed ({ex.GetType().Name})");
            ShowError(L.T("回答失败，请稍后再试。"));
        }
        finally
        {
            busy = false;
            UpdateInput();
            input.Focus();
        }
    }

    private void ShowError(string message)
    {
        errorText.Text = message;
        errorBar.IsVisible = true;
    }

    private void AppendUser(string text)
    {
        chatPanel.Children.Add(new Border
        {
            Background = Palette.Primary, CornerRadius = new CornerRadius(16, 16, 4, 16), Padding = new Thickness(14, 9), Margin = new Thickness(72, 0, 0, 12),
            HorizontalAlignment = HorizontalAlignment.Right,
            Child = new SelectableTextBlock { Text = text, Foreground = Brushes.White, FontSize = 13.5, LineHeight = 20, TextWrapping = TextWrapping.Wrap, SelectionBrush = Palette.Solid(0x7E, 0x8B, 0xFF) },
        });
        Dispatcher.UIThread.Post(chatScroll.ScrollToEnd, DispatcherPriority.Background);
    }

    private void ShowThinking()
    {
        RemoveThinking();
        var top = new StackPanel { Orientation = Orientation.Horizontal };
        var b = Badges.Soft("✦", 22, 11, 6);
        b.Margin = new Thickness(0, 0, 8, 0);
        top.Children.Add(b);
        top.Children.Add(new TextBlock { Text = L.T("AI 正在阅读会议内容并整理回答…"), FontSize = 12.5, Foreground = Palette.Grey, VerticalAlignment = VerticalAlignment.Center });
        thinking = new Border
        {
            Background = Palette.Surface, BorderBrush = Badges.Subtle, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(14, 14, 14, 4),
            Padding = new Thickness(14, 12), Margin = new Thickness(0, 0, 40, 12),
            Child = new StackPanel { Children = { top, new ProgressBar { IsIndeterminate = true, Height = 3, Margin = new Thickness(0, 10, 0, 2) } } },
        };
        chatPanel.Children.Add(thinking);
        Dispatcher.UIThread.Post(chatScroll.ScrollToEnd, DispatcherPriority.Background);
    }

    private void RemoveThinking()
    {
        if (thinking == null) return;
        chatPanel.Children.Remove(thinking);
        thinking = null;
    }

    private void AppendAnswer(string answer)
    {
        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        var copy = UiText.Bind(new Button { Padding = new Thickness(8, 2), FontSize = 11.5 }, (ContentControl.ContentProperty, () => L.T("复制")));
        copy.Classes.Add("ghost");
        copy.Click += async (_, _) =>
        {
            if (Clipboard is { } clip) await clip.SetTextAsync(answer);
            UiText.Set(copy, ContentControl.ContentProperty, () => L.T("✓ 已复制"));
            copy.Foreground = Palette.OnAir;
            await Task.Delay(2000);
            UiText.Set(copy, ContentControl.ContentProperty, () => L.T("复制"));
            copy.ClearValue(ForegroundProperty);
        };
        DockPanel.SetDock(copy, Dock.Right);
        head.Children.Add(copy);
        var left = new StackPanel { Orientation = Orientation.Horizontal };
        var b = Badges.Soft("✦", 22, 11, 6);
        b.Margin = new Thickness(0, 0, 8, 0);
        left.Children.Add(b);
        left.Children.Add(new TextBlock { Text = model.Ai.Describe, FontSize = 12, FontWeight = FontWeight.Medium, Foreground = Palette.Grey, VerticalAlignment = VerticalAlignment.Center });
        head.Children.Add(left);
        chatPanel.Children.Add(new Border
        {
            Background = Palette.Surface, BorderBrush = Badges.Subtle, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(14, 14, 14, 4),
            Padding = new Thickness(15, 12, 15, 13), Margin = new Thickness(0, 0, 32, 14),
            Child = new StackPanel { Children = { head, new SelectableTextBlock { Text = answer, FontSize = 13.5, LineHeight = 22, TextWrapping = TextWrapping.Wrap } } },
        });
        Dispatcher.UIThread.Post(chatScroll.ScrollToEnd, DispatcherPriority.Background);
    }
}
