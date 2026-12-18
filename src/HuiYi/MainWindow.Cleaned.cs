using HuiYi.Localization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace HuiYi.App;

/// 整理稿 (issue #61): the transcript cleaned by the AI, between the notes and the raw transcript.
/// Built in code like the notes, and only again when what it shows has changed.
public partial class MainWindow
{
    /// What the 整理稿 on show was built from: unchanged, it isn't built again (keeps selection and scroll).
    private string? cleanedKey;
    /// Paragraphs whose 原文 is open, by meeting: a rebuild (a new line, a theme switch) keeps them open.
    private readonly Dictionary<string, HashSet<int>> cleanedOpen = [];

    /// Shows the 整理稿 tab (snapshots; the search and the menus pick notes or lines through ShowTab).
    public void ShowCleanedTab() => TabCleaned.IsChecked = true;

    private void OnCleanupChanged() => RefreshSelectedDetails();

    private void RenderCleaned(Session s)
    {
        var engine = model.Cleanup;
        var working = engine.WorkingId == s.Id;
        var queued = !working && engine.IsQueued(s.Id);
        var error = !working && !queued && engine.LastFailedId == s.Id ? engine.LastError : null;
        var canReplay = currentAudioPath != null;
        var mode = model.SpeakerDisplayFor(s);
        var names = SpeakerLabels.Names(s);
        var key = string.Join("|", s.Id, L.Language, Theme.IsDark, model.Ai.HasKey, working, queued, engine.Done, engine.Total, error ?? "",
            canReplay, mode, s.Id == model.LiveSessionId, s.Cleaned is { } behind && behind.Covered < s.Lines.Count,
            // The 原文 boxes show the lines as they stand now: an edited line builds it again (not while live, where lines keep coming).
            s.Id == model.LiveSessionId ? 0 : s.Lines.Aggregate(17, (h, l) => HashCode.Combine(h, l.Id, l.Src)),
            string.Join(",", names.OrderBy(n => n.Key).Select(n => $"{n.Key}={n.Value}")),
            s.Cleaned is { } c ? System.Text.Json.JsonSerializer.Serialize(c) : "");
        if (key == cleanedKey && CleanedHost.Content != null) return;
        cleanedKey = key;
        CleanedHost.Content = BuildCleaned(s, working, queued, error, canReplay, mode, names);
    }

    private UIElement BuildCleaned(Session s, bool working, bool queued, string? error, bool canReplay,
        SpeakerDisplayMode mode, Dictionary<int, string> names)
    {
        var root = new StackPanel();
        var cleaned = s.Cleaned is { Paragraphs.Count: > 0 } c ? c : null;
        var busy = working || queued;

        // Top row: what this is, and the button (the empty state carries its own while there is none).
        var top = new DockPanel { Margin = new Thickness(0, 0, 0, 10), LastChildFill = true };
        if (cleaned != null || busy)
        {
            var btn = new Button
            {
                Content = cleaned != null ? L.T("重新生成整理稿") : L.T("生成整理稿"),
                Style = (Style)FindResource("PrimaryBtn"),
                Padding = new Thickness(14, 5, 14, 5),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(12, 0, 0, 0),
                IsEnabled = !busy && s.Id != model.LiveSessionId,
            };
            btn.Click += GenerateCleaned_Click;
            DockPanel.SetDock(btn, Dock.Right);
            top.Children.Add(btn);
        }
        top.Children.Add(new TextBlock
        {
            Style = (Style)FindResource("Helper"),
            Margin = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center,
            Text = L.T("基于词库 + AI 润色，未改变事实内容"),
        });
        root.Children.Add(top);

        if (busy)
        {
            root.Children.Add(new TextBlock
            {
                Text = working ? L.F("正在整理…（{0}/{1}）", model.Cleanup.Done, model.Cleanup.Total) : L.T("排队中…"),
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = Theme.Primary,
                Margin = new Thickness(0, 0, 0, 6),
            });
            root.Children.Add(new ProgressBar
            {
                IsIndeterminate = true,
                Height = 3,
                Margin = new Thickness(0, 0, 0, 12),
                Foreground = Theme.Primary,
                Background = Theme.PrimarySoft,
                BorderThickness = new Thickness(0),
            });
        }
        if (!string.IsNullOrEmpty(error))
            root.Children.Add(new TextBlock
            {
                Text = error,
                FontSize = 12.5,
                Foreground = Theme.Danger,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 12),
            });

        if (cleaned == null)
        {
            if (!busy) root.Children.Add(CleanedEmpty(s));
            return root;
        }

        if (cleaned.Covered < s.Lines.Count)
            root.Children.Add(new TextBlock
            {
                Text = L.T("逐字稿有更新，可重新生成整理稿"),
                FontSize = 12,
                Foreground = Theme.Warn,
                Margin = new Thickness(0, 0, 0, 10),
            });

        var start = s.StartedAt.ToLocalTime();
        var numbers = SpeakerLabels.Numbers(s);
        var byId = s.Lines.GroupBy(l => l.Id).ToDictionary(g => g.Key, g => g.First());
        if (!cleanedOpen.TryGetValue(s.Id, out var open)) cleanedOpen[s.Id] = open = [];
        var list = new StackPanel();
        for (var i = 0; i < cleaned.Paragraphs.Count; i++)
            list.Children.Add(CleanedParagraph(s, cleaned.Paragraphs[i], i, start, numbers, names, mode, byId, canReplay, open));
        root.Children.Add(new Border { Style = (Style)FindResource("Panel"), Padding = new Thickness(20, 16, 20, 2), Child = list });
        return root;
    }

    private Border CleanedEmpty(Session s)
    {
        var stack = new StackPanel();
        stack.Children.Add(new TextBlock
        {
            Style = (Style)FindResource("Helper"),
            FontSize = 13,
            Margin = new Thickness(0),
            Text = model.Ai.HasKey ? L.T("整理稿会去掉口头语、理顺断句，保留全部事实，方便通读和转发。")
                                   : L.T("在「设置 › AI 服务」里接入一个大模型后可以生成整理稿。"),
        });
        if (s.Id != model.LiveSessionId)
        {
            var btn = new Button
            {
                Content = model.Ai.HasKey ? L.T("生成整理稿") : L.T("去配置 AI 服务"),
                Style = (Style)FindResource("PrimaryBtn"),
                Padding = new Thickness(16, 6, 16, 6),
                HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(0, 12, 0, 0),
            };
            btn.Click += GenerateCleaned_Click;
            stack.Children.Add(btn);
        }
        return new Border { Style = (Style)FindResource("Panel"), Child = stack };
    }

    private FrameworkElement CleanedParagraph(Session s, CleanParagraph p, int index, DateTime start,
        IReadOnlyDictionary<string, int> numbers, IReadOnlyDictionary<int, string> names, SpeakerDisplayMode mode,
        IReadOnlyDictionary<string, TranscriptLine> byId, bool canReplay, HashSet<int> open)
    {
        var block = new StackPanel { Margin = new Thickness(0, 0, 0, 16) };

        // Header: speaker · time, then the tags and the 原文 switch.
        var header = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 4) };
        var who = TranscriptExport.CleanedWho(s, p, numbers, names, mode, num => L.F("发言人 {0}", num), L.T("我"), L.T("发言人"));
        var first = p.Lines.Count > 0 && byId.TryGetValue(p.Lines[0], out var fl) ? fl : null;
        var whoBrush = first == null ? Theme.Grey2
            : first.Speaker == "me" ? Theme.Primary
            : numbers.TryGetValue(first.Id, out var n) ? Theme.Speaker(n) : Theme.Grey2;
        header.Children.Add(new TextBlock
        {
            Text = who, Foreground = whoBrush, FontSize = 12, FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center, MaxWidth = 220, TextTrimming = TextTrimming.CharacterEllipsis,
        });
        header.Children.Add(new TextBlock { Text = " · ", Foreground = Theme.Faint, FontSize = 12, VerticalAlignment = VerticalAlignment.Center });
        header.Children.Add(CleanedTime(NotesPrompt.ClockAt(start, p.T), p.T, canReplay));
        if (p.Kept == true)
            header.Children.Add(new Border
            {
                BorderBrush = Theme.Line,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(5, 0, 5, 0),
                Margin = new Thickness(8, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                ToolTip = L.T("AI 未能在不改动事实的前提下整理这一段，保留原话"),
                Child = new TextBlock { Text = L.T("保留原话"), FontSize = 11, Foreground = Theme.Faint },
            });
        var originalLink = new TextBlock
        {
            Text = L.T("原文"),
            FontSize = 11.5,
            Foreground = Theme.Faint,
            Cursor = Cursors.Hand,
            Margin = new Thickness(10, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        originalLink.MouseEnter += (_, _) => originalLink.Foreground = Theme.Primary;
        originalLink.MouseLeave += (_, _) => originalLink.Foreground = Theme.Faint;
        header.Children.Add(originalLink);
        block.Children.Add(header);

        block.Children.Add(new SelectableText { Text = p.Text, FontSize = 14 });

        // The original lines, made on first opening: most paragraphs are never opened.
        var original = new Border
        {
            Background = Theme.SurfaceRaised,
            BorderBrush = Theme.Line,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(12, 8, 12, 8),
            Margin = new Thickness(0, 8, 0, 0),
            Visibility = Visibility.Collapsed,
        };
        void Toggle()
        {
            if (original.Child == null)
            {
                var rows = new StackPanel();
                foreach (var id in p.Lines)
                {
                    if (!byId.TryGetValue(id, out var l)) continue;
                    rows.Children.Add(new SelectableText
                    {
                        Text = $"{NotesPrompt.ClockAt(start, l.T)}  {l.Src}",
                        FontSize = 12.5,
                        Foreground = Theme.Muted,
                        Margin = new Thickness(0, 1, 0, 1),
                    });
                }
                original.Child = rows;
            }
            var show = original.Visibility != Visibility.Visible;
            original.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            if (show) open.Add(index); else open.Remove(index);
        }
        originalLink.MouseLeftButtonUp += (_, e) => { e.Handled = true; Toggle(); };

        if (p.Flags is { Count: > 0 } flags)
        {
            var chips = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
            foreach (var f in flags)
            {
                var chip = new Border
                {
                    Background = Theme.WarnSoft,
                    BorderBrush = Theme.WarnBorder,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(8),
                    Padding = new Thickness(8, 1, 8, 2),
                    Margin = new Thickness(0, 0, 6, 4),
                    Cursor = Cursors.Hand,
                    ToolTip = string.IsNullOrWhiteSpace(f.Note) ? null : f.Note,
                    Child = new TextBlock { Text = L.F("待确认：{0}", f.Text), FontSize = 11.5, Foreground = Theme.Warn },
                };
                chip.MouseLeftButtonUp += (_, e) => { e.Handled = true; Toggle(); };
                chips.Children.Add(chip);
            }
            block.Children.Add(chips);
        }
        block.Children.Add(original);
        if (open.Contains(index)) Toggle();
        return block;
    }

    /// The paragraph's time: with a recording, a chip that plays from there (as a transcript line's
    /// time does); without, plain text.
    private FrameworkElement CleanedTime(string clock, double t, bool canReplay)
    {
        if (!canReplay)
            return new TextBlock { Text = clock, FontSize = 11.5, Foreground = Theme.Faint, VerticalAlignment = VerticalAlignment.Center };
        var glyph = new TextBlock { Text = "▶", FontSize = 9, Foreground = Theme.Primary, Margin = new Thickness(0, 0, 3, 0), VerticalAlignment = VerticalAlignment.Center };
        var time = new TextBlock { Text = clock, FontSize = 11.5, Foreground = Theme.Faint, VerticalAlignment = VerticalAlignment.Center };
        var chip = new Border
        {
            Background = Brushes.Transparent,
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(3, 1, 4, 1),
            Cursor = Cursors.Hand,
            VerticalAlignment = VerticalAlignment.Center,
            ToolTip = L.T("点击从此句原声回听"),
            Child = new StackPanel { Orientation = Orientation.Horizontal, Children = { glyph, time } },
        };
        chip.MouseEnter += (_, _) => { chip.Background = Theme.PrimarySoft; time.Foreground = Theme.Primary; };
        chip.MouseLeave += (_, _) => { chip.Background = Brushes.Transparent; time.Foreground = Theme.Faint; };
        chip.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            PlayFrom(t);
        };
        return chip;
    }

    private void GenerateCleaned_Click(object sender, RoutedEventArgs e)
    {
        if (selected is not { } id || model.Store.Get(id) is not { } s) return;
        if (!model.Ai.HasKey)
        {
            model.Say(L.T("在「设置 › AI 服务」里接入一个大模型后可以生成整理稿。"));
            ((App)Application.Current).OpenSettings();
            return;
        }
        if (s.Lines.Count == 0)
        {
            model.Say(L.T("这场会议还没有对话内容"));
            return;
        }
        model.Cleanup.Generate(id);
        cleanedKey = null;
        ShowDetail(id, keepTab: true);
    }
}
