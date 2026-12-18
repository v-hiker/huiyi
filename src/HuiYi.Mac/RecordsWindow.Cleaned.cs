using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using HuiYi.Localization;

namespace HuiYi.Mac;

/// The records window's tabs, in the order the switch shows them.
public enum RecordsTab { Notes, Cleaned, Lines }

/// 整理稿 (issue #61) in the records window: the transcript made readable, paragraph by paragraph,
/// with the words the AI doubted marked for the user to check against what was said.
public partial class RecordsWindow
{
    /// What the 整理稿 on show was built from: unchanged, it isn't built again.
    private string? cleanedKey;
    /// Paragraphs whose original lines are open, for the meeting on show (kept across rebuilds).
    private readonly HashSet<int> cleanedOpen = [];

    private void OnCleanupChanged() => Dispatcher.UIThread.Post(RefreshSelectedDetails);

    private void RenderCleaned(string id, bool switched, SpeakerDisplayMode displayMode)
    {
        if (switched) cleanedOpen.Clear();
        if (model.Store.Snapshot(id) is not { } s) return;
        var engine = model.Cleanup;
        var working = engine.WorkingId == id;
        var queued = !working && engine.IsQueued(id);
        // The engine counts its requests only once it has started on this meeting.
        var counting = working && engine.Status == CleanupEngine.State.Working;
        var failed = !working && !queued && engine.LastFailedId == id ? engine.LastError : null;
        var live = id == model.LiveSessionId;
        // From the stored meeting: the store's Snapshot doesn't copy the 整理稿.
        var clean = model.Store.Get(id)?.Cleaned;

        UiText.Set(CleanedBtn, ContentControl.ContentProperty, () => clean != null ? L.T("重新生成整理稿") : L.T("生成整理稿"));
        CleanedBtn.IsEnabled = !working && !queued && !live;
        CleanedProgress.IsVisible = working || queued;
        if (working || queued)
        {
            var (done, total) = (engine.Done, engine.Total);
            UiText.Set(CleanedProgress, TextBlock.TextProperty, () => counting ? L.F("正在整理…（{0}/{1}）", done, total) : L.T("排队中…"));
        }

        var numbers = SpeakerLabels.Numbers(s);
        var names = SpeakerLabels.Names(s);
        var byId = s.Lines.ToDictionary(l => l.Id);
        var who = clean?.Paragraphs.Select(p => CleanedSpeaker(s, p, byId, numbers, names, displayMode)).ToList() ?? [];
        var canReplay = currentAudioPath != null;
        var stale = clean != null && clean.Covered < s.Lines.Count;
        var key = string.Join("|", id, L.Language, model.Ai.HasKey, working || queued, failed ?? "", live, canReplay, stale,
            clean?.UpdatedAt.Ticks ?? 0, clean?.Paragraphs.Count ?? 0, string.Join(",", who.Select(w => w.Label)));
        if (key == cleanedKey && CleanedHost.Content != null) return;
        cleanedKey = key;
        CleanedHost.Content = BuildCleanedContent(s, clean, who, working || queued, failed, live, canReplay, stale);
    }

    private (string Label, IBrush Brush) CleanedSpeaker(Session s, CleanParagraph p, Dictionary<string, TranscriptLine> byId,
        Dictionary<string, int> numbers, Dictionary<int, string> names, SpeakerDisplayMode mode)
    {
        // As the transcript's lines show their speaker: 我, the voice's name or number, else 发言人.
        var label = TranscriptExport.CleanedWho(s, p, numbers, names, mode, num => L.F("发言人 {0}", num), L.T("我"), L.T("发言人"));
        var first = p.Lines.Count > 0 && byId.TryGetValue(p.Lines[0], out var l) ? l : null;
        IBrush brush = first?.Speaker == "me" ? Palette.Primary
            : first != null && numbers.TryGetValue(first.Id, out var n) ? Palette.Speaker(n) : Palette.Grey2;
        return (label, brush);
    }

    private Control BuildCleanedContent(Session s, CleanTranscript? cleaned, List<(string Label, IBrush Brush)> who, bool busy, string? failed, bool live, bool canReplay, bool stale)
    {
        var root = new StackPanel();
        if (!string.IsNullOrEmpty(failed))
            root.Children.Add(new TextBlock { Text = failed, Foreground = Palette.Danger, FontSize = 12.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12) });
        if (cleaned is not { } clean)
        {
            var empty = new StackPanel { Margin = new Thickness(0, 4, 0, 0), MaxWidth = 520, HorizontalAlignment = HorizontalAlignment.Left };
            empty.Children.Add(UiText.Bind(new TextBlock { Classes = { "helper" }, FontSize = 13, TextWrapping = TextWrapping.Wrap },
                (TextBlock.TextProperty, () => model.Ai.HasKey ? L.T("整理稿会去掉口头语、理顺断句，保留全部事实，方便通读和转发。")
                    : L.T("在「设置 › AI 服务」里接入一个大模型后可以生成整理稿。"))));
            if (busy)
                empty.Children.Add(new ProgressBar { IsIndeterminate = true, Height = 4, Margin = new Thickness(0, 12, 0, 0) });
            else if (!live)
            {
                var btn = new Button { Content = model.Ai.HasKey ? L.T("生成整理稿") : L.T("去配置 AI 服务"), Classes = { "primary" }, Padding = new Thickness(16, 6), Margin = new Thickness(0, 12, 0, 0) };
                btn.Click += GenerateCleaned_Click;
                empty.Children.Add(btn);
            }
            root.Children.Add(empty);
            return root;
        }
        if (stale)
            root.Children.Add(new TextBlock { Text = L.T("逐字稿有更新，可重新生成整理稿"), Foreground = Palette.Warn, FontSize = 12, Margin = new Thickness(0, 0, 0, 12) });
        var start = s.StartedAt.ToLocalTime();
        for (var i = 0; i < clean.Paragraphs.Count; i++)
            root.Children.Add(CleanedParagraph(s.Id, clean.Paragraphs[i], i, who[i], start, canReplay));
        return root;
    }

    private Control CleanedParagraph(string id, CleanParagraph p, int index, (string Label, IBrush Brush) who, DateTime start, bool canReplay)
    {
        var block = new StackPanel { Margin = new Thickness(0, 0, 0, 18) };
        var original = new Border
        {
            Background = Palette.SurfaceRaised, BorderBrush = Palette.Line, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6),
            Padding = new Thickness(10, 8), Margin = new Thickness(0, 8, 0, 0), IsVisible = false,
        };
        void Toggle()
        {
            var open = !original.IsVisible;
            if (open) cleanedOpen.Add(index); else cleanedOpen.Remove(index);
            ShowOriginal(original, id, p, start, open);
        }

        var header = new WrapPanel { Orientation = Orientation.Horizontal };
        header.Children.Add(new TextBlock { Text = who.Label, Foreground = who.Brush, FontSize = 12, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        header.Children.Add(new TextBlock { Text = " · ", Foreground = Palette.Grey2, FontSize = 12, VerticalAlignment = VerticalAlignment.Center });
        var clock = NotesPrompt.ClockAt(start, p.T);
        if (canReplay)
        {
            // As a transcript line's time: a click plays the recording from there.
            var time = new Border
            {
                Classes = { "replay", "can" }, CornerRadius = new CornerRadius(4), Padding = new Thickness(3, 1, 4, 1), Margin = new Thickness(-3, -1, 0, -1),
                Background = Brushes.Transparent, Cursor = new Cursor(StandardCursorType.Hand), VerticalAlignment = VerticalAlignment.Center,
                Child = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Children =
                    {
                        new TextBlock { Text = "▶", Foreground = Palette.Primary, FontSize = 9, Margin = new Thickness(0, 0, 3, 0), VerticalAlignment = VerticalAlignment.Center },
                        new TextBlock { Text = clock, Foreground = Palette.Grey2, FontSize = 12, VerticalAlignment = VerticalAlignment.Center },
                    },
                },
            };
            ToolTip.SetTip(time, L.T("点击从此句原声回听"));
            time.PointerReleased += (_, e) =>
            {
                if (e.InitialPressMouseButton != MouseButton.Left) return;
                e.Handled = true;
                PlayFrom(id, p.T);
            };
            header.Children.Add(time);
        }
        else header.Children.Add(new TextBlock { Text = clock, Foreground = Palette.Grey2, FontSize = 12, VerticalAlignment = VerticalAlignment.Center });
        if (p.Kept == true)
        {
            var kept = new Border
            {
                BorderBrush = Palette.Line, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), Padding = new Thickness(5, 0),
                Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock { Text = L.T("保留原话"), Foreground = Palette.Grey2, FontSize = 10.5 },
            };
            ToolTip.SetTip(kept, L.T("AI 未能在不改动事实的前提下整理这一段，保留原话"));
            header.Children.Add(kept);
        }
        var source = new Button { Content = L.T("原文"), Classes = { "ghost", "muted" }, FontSize = 11, Padding = new Thickness(6, 1), Margin = new Thickness(6, -2, 0, -2), VerticalAlignment = VerticalAlignment.Center };
        source.Click += (_, _) => Toggle();
        header.Children.Add(source);
        block.Children.Add(header);

        block.Children.Add(new SelectableText { Source = p.Text, FontSize = 14, Margin = new Thickness(0, 4, 0, 0) });

        if (p.Flags is { Count: > 0 } flags)
        {
            var chips = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
            foreach (var f in flags)
            {
                var chip = new Border
                {
                    Background = Palette.WarnSoft, BorderBrush = Palette.WarnBorder, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8),
                    Padding = new Thickness(7, 1), Margin = new Thickness(0, 0, 6, 4), Cursor = new Cursor(StandardCursorType.Hand),
                    Child = new TextBlock { Text = L.F("待确认：{0}", f.Text), Foreground = Palette.Warn, FontSize = 11.5 },
                };
                if (f.Note.Length > 0) ToolTip.SetTip(chip, f.Note);
                chip.PointerReleased += (_, e) =>
                {
                    if (e.InitialPressMouseButton != MouseButton.Left) return;
                    e.Handled = true;
                    Toggle();
                };
                chips.Children.Add(chip);
            }
            block.Children.Add(chips);
        }
        block.Children.Add(original);
        if (cleanedOpen.Contains(index)) ShowOriginal(original, id, p, start, true);
        return block;
    }

    /// The transcript lines a paragraph was written from, as they stand now (an edit since shows).
    private void ShowOriginal(Border box, string id, CleanParagraph p, DateTime start, bool open)
    {
        box.IsVisible = open;
        if (!open) return;
        var lines = model.Store.Snapshot(id)?.Lines.ToDictionary(l => l.Id) ?? [];
        var list = new StackPanel { Spacing = 4 };
        foreach (var lineId in p.Lines)
            if (lines.TryGetValue(lineId, out var l))
                list.Children.Add(new SelectableTextBlock
                {
                    Text = $"{NotesPrompt.ClockAt(start, l.T)}  {l.Src}", Foreground = Palette.Grey, FontSize = 12.5, TextWrapping = TextWrapping.Wrap,
                });
        box.Child = list;
    }

    private void GenerateCleaned_Click(object? sender, RoutedEventArgs e)
    {
        if (selected is not { } id || model.Store.Get(id) is not { } s) return;
        if (!model.Ai.HasKey)
        {
            model.Say(L.T("在「设置 › AI 服务」里接入一个大模型后可以生成整理稿。"));
            App.Instance.OpenSettings(1);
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

    /// 整理稿（Markdown / 纯文本） in the export menu, when the meeting has one.
    private void AddCleanedExport(ContextMenu menu, string id)
    {
        if (model.Store.Get(id)?.Cleaned is not { Paragraphs.Count: > 0 }) return;
        menu.Items.Add(new Separator());
        foreach (var (label, format) in new[] { ("整理稿（Markdown）", "cleaned-md"), ("整理稿（纯文本）", "cleaned-txt") })
        {
            var item = new MenuItem { Header = L.T(label) };
            item.Click += (_, _) => _ = ExportTo(format);
            menu.Items.Add(item);
        }
    }
}
