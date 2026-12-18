using HuiYi.Localization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;

namespace HuiYi.App;

/// Non-modal AI Q&amp;A window for asking follow-up questions about a single meeting or all meetings in its group.
public sealed class AskMeetingWindow : Window
{
    private static Brush BgGround => Theme.Ground;
    private static Brush BgCardHover => Theme.SurfaceHover;
    private static Brush BorderSubtle => Theme.Line;
    private static Brush BorderFocus => Theme.Primary;
    private static Brush WarnBg => Theme.WarnSoft;
    private static Brush WarnBorder => Theme.WarnBorder;
    private static Brush WarnText => Theme.Warn;
    private static Brush DangerBg => Theme.DangerSoft;
    private static Brush DangerText => Theme.Danger;

    private readonly AppModel model;
    private readonly string sessionId;
    private readonly string? groupId;
    private readonly string? groupName;
    private readonly List<QaTurn> history = [];

    private readonly TextBlock metaText;
    private readonly Button clearBtn;
    private readonly Grid contentHost = new();
    private readonly ScrollViewer emptyScroll;
    private readonly Border noKeyBanner;
    private readonly ScrollViewer chatScroll;
    private readonly StackPanel chatPanel = new() { Margin = new Thickness(20, 16, 20, 12) };
    private readonly Border errorBar;
    private readonly TextBlock errorText;
    private readonly Border composerCard;
    private readonly TextBox inputBox;
    private readonly TextBlock placeholderText;
    private readonly Ellipse modelDot;
    private readonly TextBlock modelLabel;
    private readonly Button sendBtn;

    private Border? thinkingCard;
    private bool groupScope;
    private bool busy;

    public string SessionId => sessionId;

    public AskMeetingWindow(AppModel model, string sessionId, bool startInGroup = false)
    {
        this.model = model;
        this.sessionId = sessionId;

        var session = model.Store.Snapshot(sessionId);
        groupId = session != null ? model.Store.GroupOf(sessionId) : null;
        groupName = groupId != null ? model.Store.Groups.FirstOrDefault(g => g.Id == groupId)?.Name : null;
        groupScope = startInGroup && !string.IsNullOrEmpty(groupId);

        Title = L.T("AI 追问");
        Width = 620;
        Height = 700;
        MinWidth = 480;
        MinHeight = 520;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = BgGround;
        Foreground = Theme.Ink;
        FontFamily = new FontFamily("Microsoft YaHei UI, Segoe UI");

        var root = new DockPanel();

        // 1. Elevated White Header Bar
        var headerBar = new Border
        {
            Background = Theme.Surface,
            BorderBrush = BorderSubtle,
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(20, 14, 20, 14),
        };
        var headerDock = new DockPanel();

        // Right controls: scope toggle + clear chat
        var rightControls = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(12, 0, 0, 0),
        };

        if (!string.IsNullOrEmpty(groupId) && !string.IsNullOrEmpty(groupName))
        {
            var groupCount = GroupSessions().Count;
            var segBorder = new Border
            {
                Background = BgGround,
                BorderBrush = BorderSubtle,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(2),
            };
            var segStack = new StackPanel { Orientation = Orientation.Horizontal };
            var scopeSingle = new RadioButton
            {
                Content = L.T("仅本场"),
                GroupName = "qaScope",
                Style = (Style)Application.Current.FindResource("Seg"),
                IsChecked = !groupScope,
                Padding = new Thickness(10, 4, 10, 4),
            };
            var scopeGroup = new RadioButton
            {
                Content = L.F("同分组 ({0})", groupCount),
                GroupName = "qaScope",
                Style = (Style)Application.Current.FindResource("Seg"),
                IsChecked = groupScope,
                Padding = new Thickness(10, 4, 10, 4),
            };
            scopeSingle.Checked += (_, _) => { groupScope = false; RefreshMeta(); };
            scopeGroup.Checked += (_, _) => { groupScope = true; RefreshMeta(); };
            segStack.Children.Add(scopeSingle);
            segStack.Children.Add(scopeGroup);
            segBorder.Child = segStack;
            rightControls.Children.Add(segBorder);
        }

        clearBtn = new Button
        {
            Content = L.T("清空"),
            Style = (Style)Application.Current.FindResource("GhostBtn"),
            FontSize = 12,
            Padding = new Thickness(8, 4, 8, 4),
            Margin = new Thickness(8, 0, 0, 0),
            Visibility = Visibility.Collapsed,
            ToolTip = L.T("清空当前对话记录"),
        };
        clearBtn.Click += (_, _) => ClearConversation();
        rightControls.Children.Add(clearBtn);

        DockPanel.SetDock(rightControls, Dock.Right);
        headerDock.Children.Add(rightControls);

        // Left: Indigo sparkle icon + Meeting title + Meta subtitle
        var titleCluster = new DockPanel();
        var iconBadge = BuildSparkleBadge(34, 10, 16);
        iconBadge.Margin = new Thickness(0, 0, 12, 0);
        iconBadge.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(iconBadge, Dock.Left);
        titleCluster.Children.Add(iconBadge);

        var titleLines = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        titleLines.Children.Add(new TextBlock
        {
            Text = session?.DisplayTitle ?? L.T("AI 追问"),
            FontSize = 15,
            FontWeight = FontWeights.SemiBold,
            Foreground = Theme.Ink,
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        metaText = new TextBlock
        {
            FontSize = 12,
            Foreground = Theme.Grey,
            Margin = new Thickness(0, 2, 0, 0),
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        titleLines.Children.Add(metaText);
        titleCluster.Children.Add(titleLines);
        headerDock.Children.Add(titleCluster);

        headerBar.Child = headerDock;
        DockPanel.SetDock(headerBar, Dock.Top);
        root.Children.Add(headerBar);

        // 2. Bottom Floating Composer Dock
        var bottomWrap = new StackPanel
        {
            Background = BgGround,
            Margin = new Thickness(20, 8, 20, 16),
        };

        errorBar = new Border
        {
            Background = DangerBg,
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12, 7, 12, 7),
            Margin = new Thickness(0, 0, 0, 8),
            Visibility = Visibility.Collapsed,
        };
        errorText = new TextBlock
        {
            Foreground = DangerText,
            FontSize = 12.5,
            TextWrapping = TextWrapping.Wrap,
        };
        errorBar.Child = errorText;
        bottomWrap.Children.Add(errorBar);

        composerCard = new Border
        {
            Background = Theme.Surface,
            BorderBrush = BorderSubtle,
            BorderThickness = new Thickness(1.2),
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(14, 10, 12, 10),
            Effect = new DropShadowEffect
            {
                Color = Color.FromRgb(0x1E, 0x22, 0x35),
                Opacity = 0.05,
                BlurRadius = 14,
                ShadowDepth = 2,
            },
        };
        var composerStack = new StackPanel();

        // Multi-line borderless input + overlay placeholder
        var inputOverlay = new Grid { MinHeight = 36 };
        placeholderText = new TextBlock
        {
            Text = L.T("输入想追问的问题，例如：这次会议确定的核心结论是什么？"),
            Foreground = Theme.Grey2,
            FontSize = 13.5,
            IsHitTestVisible = false,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(2, 2, 2, 2),
            TextWrapping = TextWrapping.Wrap,
        };
        inputBox = new TextBox
        {
            BorderThickness = new Thickness(0),
            Background = Brushes.Transparent,
            Foreground = Theme.Ink,
            CaretBrush = Theme.Primary,
            FontSize = 13.5,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            MaxHeight = 110,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Padding = new Thickness(0, 1, 0, 2),
        };
        inputBox.TextChanged += (_, _) => UpdateInputState();
        inputBox.GotKeyboardFocus += (_, _) => composerCard.BorderBrush = BorderFocus;
        inputBox.LostKeyboardFocus += (_, _) => composerCard.BorderBrush = BorderSubtle;
        inputBox.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.None)
            {
                e.Handled = true;
                _ = SendAsync(inputBox.Text);
            }
        };
        inputOverlay.Children.Add(placeholderText);
        inputOverlay.Children.Add(inputBox);
        composerStack.Children.Add(inputOverlay);

        // Composer utility bar: model indicator + shortcut hint + send pill
        var utilBar = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
        sendBtn = new Button
        {
            Content = L.T("发送 ↑"),
            Style = (Style)Application.Current.FindResource("PrimaryBtn"),
            Padding = new Thickness(16, 6, 16, 6),
            FontSize = 12.5,
            Cursor = Cursors.Hand,
        };
        sendBtn.Click += (_, _) => _ = SendAsync(inputBox.Text);
        DockPanel.SetDock(sendBtn, Dock.Right);
        utilBar.Children.Add(sendBtn);

        var leftMeta = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var modelChip = new Border
        {
            Background = BgGround,
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(8, 3, 9, 3),
            Cursor = Cursors.Hand,
        };
        var modelStack = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        modelDot = new Ellipse { Width = 6.5, Height = 6.5, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
        modelLabel = new TextBlock { FontSize = 11.5, Foreground = Theme.Grey, VerticalAlignment = VerticalAlignment.Center };
        modelStack.Children.Add(modelDot);
        modelStack.Children.Add(modelLabel);
        modelChip.Child = modelStack;
        modelChip.MouseLeftButtonUp += (_, _) => OpenAiSettings();
        leftMeta.Children.Add(modelChip);

        leftMeta.Children.Add(new TextBlock
        {
            Text = L.T("Enter 发送 · Shift+Enter 换行"),
            FontSize = 11,
            Foreground = Theme.Grey2,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(10, 0, 0, 0),
        });
        utilBar.Children.Add(leftMeta);

        composerStack.Children.Add(utilBar);
        composerCard.Child = composerStack;
        bottomWrap.Children.Add(composerCard);

        DockPanel.SetDock(bottomWrap, Dock.Bottom);
        root.Children.Add(bottomWrap);

        // 3. Center Canvas: Centered Empty Hero vs. Active Chat Thread
        var emptyInner = new StackPanel
        {
            MaxWidth = 540,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(24, 24, 24, 16),
        };

        var heroIcon = BuildSparkleBadge(52, 16, 24);
        heroIcon.HorizontalAlignment = HorizontalAlignment.Center;
        heroIcon.Margin = new Thickness(0, 0, 0, 14);
        emptyInner.Children.Add(heroIcon);

        emptyInner.Children.Add(new TextBlock
        {
            Text = L.T("想从这场会议里了解什么？"),
            FontSize = 19,
            FontWeight = FontWeights.SemiBold,
            Foreground = Theme.Ink,
            HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center,
        });
        emptyInner.Children.Add(new TextBlock
        {
            Text = L.T("基于完整双语逐字稿、标星重点与个人随手记作答，也可切换「同分组」跨多场对比"),
            FontSize = 12.5,
            Foreground = Theme.Grey,
            HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 6, 0, 22),
        });

        // 2x2 Prompt Starter Cards
        var grid = new UniformGrid { Columns = 2, Margin = new Thickness(-5, 0, -5, 0) };
        var starters = new (string Icon, string TitleKey, string DescKey, string PromptKey)[]
        {
            ("✉", "写跟进邮件", "整理核心结论与行动项，生成可直接发送的邮件", MeetingQa.QuickPrompts[0].PromptKey),
            ("⚠", "提炼争议与风险", "梳理分歧点、未决问题与潜在阻塞项", MeetingQa.QuickPrompts[1].PromptKey),
            ("◎", "按发言人总结", "逐一归纳每位参与者的核心观点与承诺", MeetingQa.QuickPrompts[2].PromptKey),
            ("#", "核对数字与时间", "列出所有日期、金额、比例与截止节点", MeetingQa.QuickPrompts[3].PromptKey),
        };
        foreach (var item in starters)
            grid.Children.Add(BuildPromptCard(item.Icon, item.TitleKey, item.DescKey, item.PromptKey));
        emptyInner.Children.Add(grid);

        // Actionable Unconfigured AI Callout (shown ONLY when no AI service is configured)
        noKeyBanner = new Border
        {
            Background = WarnBg,
            BorderBrush = WarnBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(16, 12, 14, 12),
            Margin = new Thickness(0, 18, 0, 0),
        };
        var bannerDock = new DockPanel();
        var setupAiBtn = new Button
        {
            Content = L.T("去配置 AI 服务 →"),
            Style = (Style)Application.Current.FindResource("PrimaryBtn"),
            Padding = new Thickness(14, 6, 14, 6),
            FontSize = 12.5,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(12, 0, 0, 0),
            Cursor = Cursors.Hand,
        };
        setupAiBtn.Click += (_, _) => OpenAiSettings();
        DockPanel.SetDock(setupAiBtn, Dock.Right);
        bannerDock.Children.Add(setupAiBtn);

        var bannerText = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        bannerText.Children.Add(new TextBlock
        {
            Text = L.T("尚未配置 AI 大模型"),
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            Foreground = WarnText,
        });
        bannerText.Children.Add(new TextBlock
        {
            Text = L.T("接入 DeepSeek、通义千问或豆包等任意模型后，即可随时追问会议细节。"),
            FontSize = 12,
            Foreground = WarnText,
            Opacity = 0.85,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 2, 0, 0),
        });
        bannerDock.Children.Add(bannerText);
        noKeyBanner.Child = bannerDock;
        emptyInner.Children.Add(noKeyBanner);

        emptyScroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = new Grid { Children = { emptyInner } },
        };

        chatScroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = chatPanel,
            Visibility = Visibility.Collapsed,
        };

        contentHost.Children.Add(emptyScroll);
        contentHost.Children.Add(chatScroll);
        root.Children.Add(contentHost);

        Content = root;
        RefreshMeta();
        RefreshAiState();
        UpdateInputState();

        model.Ai.Changed += OnAiChanged;
        Closed += (_, _) => model.Ai.Changed -= OnAiChanged;
        Loaded += (_, _) => inputBox.Focus();
    }

    private void OnAiChanged() => Dispatcher.BeginInvoke(RefreshAiState);

    private void OpenAiSettings()
    {
        if (Application.Current is App app)
            app.OpenSettingsTab(1);
    }

    private void RefreshMeta()
    {
        if (groupScope && !string.IsNullOrEmpty(groupId) && !string.IsNullOrEmpty(groupName))
        {
            var count = GroupSessions().Count;
            metaText.Text = L.F("分组「{0}」· 共 {1} 场会议跨会问答", groupName, count);
            return;
        }
        var s = model.Store.Snapshot(sessionId);
        if (s == null) { metaText.Text = ""; return; }
        var speakers = SpeakerLabels.VoiceNumbers(s.Lines).Count;
        var starred = s.Lines.Count(l => l.Starred == true);
        var parts = new List<string>
        {
            s.StartedAt.ToLocalTime().ToString("MM-dd HH:mm"),
            L.F("{0} 句逐字稿", s.Lines.Count),
        };
        if (speakers > 0) parts.Add(L.F("{0} 位发言人", speakers));
        if (starred > 0) parts.Add(L.F("{0} 句标星", starred));
        metaText.Text = string.Join(" · ", parts);
    }

    private void RefreshAiState()
    {
        var ready = model.Ai.HasKey;
        noKeyBanner.Visibility = ready ? Visibility.Collapsed : Visibility.Visible;
        modelDot.Fill = ready ? Theme.OnAir : Theme.Warn;
        modelLabel.Text = ready ? model.Ai.Describe : L.T("未配置 AI 服务 · 点击去设置");
        modelLabel.Foreground = ready ? Theme.Grey : WarnText;
        UpdateInputState();
    }

    private void UpdateInputState()
    {
        var hasText = !string.IsNullOrWhiteSpace(inputBox.Text);
        placeholderText.Visibility = inputBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        sendBtn.IsEnabled = !busy && hasText;
    }

    private Border BuildPromptCard(string iconGlyph, string titleKey, string descKey, string promptKey)
    {
        var card = new Border
        {
            Background = Theme.Surface,
            BorderBrush = BorderSubtle,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(14, 12, 14, 12),
            Margin = new Thickness(5),
            Cursor = Cursors.Hand,
        };
        var stack = new StackPanel();
        var topRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var glyphBadge = new Border
        {
            Width = 24,
            Height = 24,
            CornerRadius = new CornerRadius(7),
            Background = Theme.PrimarySoft,
            Margin = new Thickness(0, 0, 8, 0),
            Child = new TextBlock
            {
                Text = iconGlyph,
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Foreground = Theme.Primary,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };
        topRow.Children.Add(glyphBadge);
        topRow.Children.Add(new TextBlock
        {
            Text = L.T(titleKey),
            FontSize = 13.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = Theme.Ink,
            VerticalAlignment = VerticalAlignment.Center,
        });
        stack.Children.Add(topRow);
        stack.Children.Add(new TextBlock
        {
            Text = L.T(descKey),
            FontSize = 11.5,
            Foreground = Theme.Grey,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 6, 0, 0),
            LineHeight = 17,
        });
        card.Child = stack;

        card.MouseEnter += (_, _) =>
        {
            card.Background = BgCardHover;
            card.BorderBrush = BorderFocus;
        };
        card.MouseLeave += (_, _) =>
        {
            card.Background = Theme.Surface;
            card.BorderBrush = BorderSubtle;
        };
        card.MouseLeftButtonUp += (_, _) => _ = SendAsync(L.T(promptKey));
        return card;
    }

    private static Border BuildSparkleBadge(double size, double radius, double glyphSize) => new()
    {
        Width = size,
        Height = size,
        CornerRadius = new CornerRadius(radius),
        Background = Theme.PrimarySoft,
        Child = new TextBlock
        {
            Text = "✦",
            FontSize = glyphSize,
            Foreground = Theme.Primary,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        },
    };

    private List<Session> GroupSessions()
    {
        if (string.IsNullOrEmpty(groupId)) return [];
        return model.Store.All
            .Where(s => !model.Store.IsArchived(s.Id) && model.Store.GroupOf(s.Id) == groupId)
            .Select(s => model.Store.Snapshot(s.Id) ?? s)
            .ToList();
    }

    private void ClearConversation()
    {
        if (busy) return;
        history.Clear();
        chatPanel.Children.Clear();
        emptyScroll.Visibility = Visibility.Visible;
        chatScroll.Visibility = Visibility.Collapsed;
        clearBtn.Visibility = Visibility.Collapsed;
        errorBar.Visibility = Visibility.Collapsed;
        inputBox.Focus();
    }

    private async Task SendAsync(string raw)
    {
        var q = (raw ?? "").Trim();
        if (busy || q.Length == 0) return;
        if (!model.Ai.HasKey)
        {
            ShowError(L.T("请先配置 AI 大模型后再提问，点击下方「未配置 AI 服务」可直达设置。"));
            return;
        }

        busy = true;
        errorBar.Visibility = Visibility.Collapsed;
        inputBox.Text = "";
        UpdateInputState();

        // Transition smoothly from welcome hero into active conversation thread.
        emptyScroll.Visibility = Visibility.Collapsed;
        chatScroll.Visibility = Visibility.Visible;
        clearBtn.Visibility = Visibility.Visible;

        AppendUserBubble(q);
        ShowThinkingCard();

        try
        {
            string answer;
            if (groupScope && !string.IsNullOrEmpty(groupId))
            {
                var sessions = GroupSessions();
                if (sessions.Count == 0 && model.Store.Snapshot(sessionId) is { } single) sessions = [single];
                answer = await MeetingQa.AskGroupAsync(model.Ai, sessions, groupName ?? "", q, history, model.Settings.SpeakerDisplay);
            }
            else
            {
                var snap = model.Store.Snapshot(sessionId);
                if (snap == null)
                {
                    RemoveThinkingCard();
                    ShowError(L.T("会议不存在或已被删除"));
                    return;
                }
                answer = await MeetingQa.AskSessionAsync(model.Ai, snap, q, history, model.Settings.SpeakerDisplay);
            }

            RemoveThinkingCard();
            history.Add(new QaTurn(q, answer, DateTime.UtcNow));
            AppendAssistantCard(answer);
        }
        catch (AiException ex)
        {
            RemoveThinkingCard();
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
            RemoveThinkingCard();
            Log.Debug($"qa: failed ({ex.GetType().Name})");
            ShowError(L.T("回答失败，请稍后再试。"));
        }
        finally
        {
            busy = false;
            UpdateInputState();
            inputBox.Focus();
        }
    }

    private void ShowError(string message)
    {
        errorText.Text = message;
        errorBar.Visibility = Visibility.Visible;
    }

    private void AppendUserBubble(string text)
    {
        var bubble = new Border
        {
            Background = Theme.Primary,
            CornerRadius = new CornerRadius(16, 16, 4, 16),
            Padding = new Thickness(14, 9, 14, 9),
            Margin = new Thickness(72, 0, 0, 12),
            HorizontalAlignment = HorizontalAlignment.Right,
            Child = new TextBlock
            {
                Text = text,
                Foreground = Brushes.White,
                FontSize = 13.5,
                LineHeight = 20,
                TextWrapping = TextWrapping.Wrap,
            },
        };
        chatPanel.Children.Add(bubble);
        chatScroll.ScrollToEnd();
    }

    private void ShowThinkingCard()
    {
        RemoveThinkingCard();
        var stack = new StackPanel();
        var top = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var badge = BuildSparkleBadge(22, 6, 11);
        badge.Margin = new Thickness(0, 0, 8, 0);
        top.Children.Add(badge);
        top.Children.Add(new TextBlock
        {
            Text = L.T("AI 正在阅读会议内容并整理回答…"),
            FontSize = 12.5,
            Foreground = Theme.Grey,
            VerticalAlignment = VerticalAlignment.Center,
        });
        stack.Children.Add(top);
        stack.Children.Add(new ProgressBar
        {
            IsIndeterminate = true,
            Height = 3,
            BorderThickness = new Thickness(0),
            Background = Theme.PrimarySoft,
            Foreground = Theme.Primary,
            Margin = new Thickness(0, 10, 0, 2),
        });
        thinkingCard = new Border
        {
            Background = Theme.Surface,
            BorderBrush = BorderSubtle,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14, 14, 14, 4),
            Padding = new Thickness(14, 12, 14, 12),
            Margin = new Thickness(0, 0, 40, 12),
            Child = stack,
        };
        chatPanel.Children.Add(thinkingCard);
        chatScroll.ScrollToEnd();
    }

    private void RemoveThinkingCard()
    {
        if (thinkingCard == null) return;
        chatPanel.Children.Remove(thinkingCard);
        thinkingCard = null;
    }

    private void AppendAssistantCard(string answer)
    {
        var box = new StackPanel();

        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        var copyBtn = new Button
        {
            Content = L.T("复制"),
            Style = (Style)Application.Current.FindResource("GhostBtn"),
            Padding = new Thickness(8, 2, 8, 2),
            FontSize = 11.5,
            Cursor = Cursors.Hand,
        };
        copyBtn.Click += async (_, _) =>
        {
            copyBtn.Content = L.T("✓ 已复制");
            copyBtn.Foreground = Theme.OnAir;
            await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Render);
            try { Clipboard.SetDataObject(answer, true); } catch { }
            await Task.Delay(2000);
            if (IsLoaded)
            {
                copyBtn.Content = L.T("复制");
                copyBtn.ClearValue(ForegroundProperty);
            }
        };
        DockPanel.SetDock(copyBtn, Dock.Right);
        head.Children.Add(copyBtn);

        var left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var badge = BuildSparkleBadge(22, 6, 11);
        badge.Margin = new Thickness(0, 0, 8, 0);
        left.Children.Add(badge);
        left.Children.Add(new TextBlock
        {
            Text = model.Ai.Describe,
            FontSize = 12,
            FontWeight = FontWeights.Medium,
            Foreground = Theme.Grey,
            VerticalAlignment = VerticalAlignment.Center,
        });
        head.Children.Add(left);
        box.Children.Add(head);

        var body = new TextBox
        {
            Text = answer,
            IsReadOnly = true,
            BorderThickness = new Thickness(0),
            Background = Brushes.Transparent,
            Foreground = Theme.Ink,
            FontSize = 13.5,
            TextWrapping = TextWrapping.Wrap,
            Padding = new Thickness(0),
        };
        TextBlock.SetLineHeight(body, 22);
        box.Children.Add(body);

        var card = new Border
        {
            Background = Theme.Surface,
            BorderBrush = BorderSubtle,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14, 14, 14, 4),
            Padding = new Thickness(15, 12, 15, 13),
            Margin = new Thickness(0, 0, 32, 14),
            Child = box,
        };
        chatPanel.Children.Add(card);
        chatScroll.ScrollToEnd();
    }

    private static SolidColorBrush Frozen(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }
}
