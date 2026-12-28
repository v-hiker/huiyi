using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using HuiYi.Localization;

namespace HuiYi.Mac;

// Ported from the Windows app's NotesRenderer.cs: keep the two in step.

/// Draws meeting notes. In the records window (`cards`): an overview card, the topics as a timeline,
/// then cards for decisions, to-dos and names. In the dark live panel: the same structure, compact.
public static class NotesRenderer
{
    private sealed class Look(bool cards, double size, DateTime start, IReadOnlyDictionary<int, string>? names)
    {
        public bool Cards = cards;
        /// Speaker number → the name given to it, so a named owner keeps their voice's colour.
        public IReadOnlyDictionary<int, string> Names = names ?? new Dictionary<int, string>();
        public double Size = size;
        /// The meeting's local start: every time shown is a real clock time.
        public DateTime Start = start;
        public string At(double seconds) => NotesPrompt.ClockAt(Start, seconds);
        public IBrush Ink = cards ? Palette.Ink : Palette.NightText;
        public IBrush Muted = cards ? Palette.Grey : Palette.NightMuted;
        public IBrush Faint = cards ? Palette.Grey2 : Palette.Solid(0x6E, 0x74, 0x88);
        public IBrush Rule = cards ? Palette.Line : Palette.Solid(0x33, 0x38, 0x4C);
        public IBrush Soft = cards ? Palette.PrimarySoft : Palette.Solid(0x2A, 0x2F, 0x45);
        public IBrush Accent = cards ? Palette.Primary : Palette.Solid(0x9C, 0xA5, 0xF2);
        public IBrush ChipBack = cards ? Palette.SurfaceHover : Palette.Solid(0x2A, 0x2E, 0x40);
    }

    /// `start`: when the meeting began (UTC or local), for real clock times.
    /// `names`: the meeting's speaker names (SpeakerLabels.Names): speaker references in the notes follow
    /// `displayMode`, and owners keep their voice's colour.
    public static Control Build(MeetingNotes n, DateTime start, double fontSize = 14, bool cards = false,
        IReadOnlyDictionary<int, string>? names = null, bool localizeHeadings = true, Func<NoteTerm, Control?>? termExtra = null,
        SpeakerDisplayMode displayMode = SpeakerDisplayMode.Name, Func<Control>? termAction = null, Func<NoteTerm, bool>? foldTerm = null)
    {
        n = SpeakerLabels.FormatNotes(n, names ?? new Dictionary<int, string>(), displayMode, num => L.F("发言人 {0}", num));
        var k = new Look(cards, fontSize, start.ToLocalTime(), names);
        var root = new StackPanel();
        if (n.IsEmpty) return root;

        if (n.TemplateLayout == null || n.Summary.Length > 0) Overview(root, n, k);
        if (n.Topics.Count > 0) Timeline(root, n, k);
        // The template's parts in its order; each style has its own mark.
        foreach (var part in n.Parts().Where(p => p.Items.Count > 0))
            Section(root, k, localizeHeadings && part.Owner == null ? L.T(part.Title) : part.Title, part.Items.Count,
                panel => AddItems(panel, k, part));
        if (n.Terms.Count > 0)
            Section(root, k, L.T("人名与术语"), n.Terms.Count, panel =>
            {
                if (termAction != null) panel.Children.Add(termAction());
                var wrap = new WrapPanel();
                var known = new WrapPanel();
                foreach (var t in NoteTerm.Ordered(n.Terms))
                    (foldTerm?.Invoke(t) == true ? known : wrap).Children.Add(Term(k, t, termExtra?.Invoke(t)));
                if (wrap.Children.Count > 0) panel.Children.Add(wrap);
                if (known.Children.Count > 0) panel.Children.Add(new Expander
                {
                    Header = L.F("已收录（{0}）", known.Children.Count), Content = known,
                    FontSize = 12, Margin = new Thickness(0, 4, 0, 0),
                });
            });
        return root;
    }

    // MARK: Parts

    /// The summary, with a coloured edge, and a line of counts under it.
    private static void Overview(StackPanel root, MeetingNotes n, Look k)
    {
        var inner = new StackPanel();
        if (n.Summary.Length > 0)
        {
            inner.Children.Add(Label(k, L.T("概要")));
            inner.Children.Add(Para(k, n.Summary, k.Size + (k.Cards ? 1 : 0), k.Ink));
        }
        var counts = new List<string>();
        if (n.Topics.Count > 0) counts.Add(L.F("{0} 个议题", n.Topics.Count));
        if (n.Conclusions.Count > 0) counts.Add(L.F("{0} 项结论", n.Conclusions.Count));
        if (n.Todos.Count > 0) counts.Add(L.F("{0} 项待办", n.Todos.Count));
        var dated = n.Todos.Count(t => t.Due != null);
        if (dated > 0) counts.Add(L.F("{0} 项有截止日期", dated));
        if (counts.Count > 0)
        {
            var row = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
            foreach (var c in counts) row.Children.Add(Chip(k, c, k.Accent, k.Cards ? Palette.Surface : k.ChipBack));
            inner.Children.Add(row);
        }
        root.Children.Add(new Border
        {
            Background = k.Soft,
            BorderBrush = k.Accent,
            BorderThickness = new Thickness(3, 0, 0, 0),
            CornerRadius = new CornerRadius(6),
            Padding = k.Cards ? new Thickness(18, 14, 18, 14) : new Thickness(12, 10, 12, 10),
            Margin = new Thickness(0, 0, 0, k.Cards ? 14 : 16),
            Child = inner,
        });
    }

    /// Topics in time order: a time pill and a line joining them, the topic beside it.
    private static void Timeline(StackPanel root, MeetingNotes n, Look k)
    {
        var list = new StackPanel();
        for (var i = 0; i < n.Topics.Count; i++)
        {
            var t = n.Topics[i];
            var last = i == n.Topics.Count - 1;
            var row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(k.Cards ? 64 : 58) });
            row.ColumnDefinitions.Add(new ColumnDefinition());

            // Left: time pill, then the line down to the next topic.
            var rail = new Grid();
            rail.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            rail.RowDefinitions.Add(new RowDefinition());
            var pill = Chip(k, k.At(t.Start), k.Accent, k.Soft, small: !k.Cards);
            pill.HorizontalAlignment = HorizontalAlignment.Left;
            rail.Children.Add(pill);
            if (!last)
            {
                var line = new Rectangle { Width = 1.5, Fill = k.Rule, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(18, 4, 0, 0) };
                Grid.SetRow(line, 1);
                rail.Children.Add(line);
            }
            row.Children.Add(rail);

            // Right: title, one line, the points.
            var body = new StackPanel { Margin = new Thickness(0, 0, 0, last ? 0 : (k.Cards ? 22 : 18)) };
            body.Children.Add(new TextBlock
            {
                Text = t.Title, FontSize = k.Size + 2, FontWeight = FontWeight.SemiBold, Foreground = k.Ink,
                TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 1, 0, 0),
            });
            if (t.Summary.Length > 0) body.Children.Add(Para(k, t.Summary, k.Size - 1, k.Muted, top: 3));
            for (var p = 0; p < t.Points.Count; p++)
                body.Children.Add(Item(k, Dot(k), t.Points[p], null, t.PointTime(p), top: p == 0 ? 8 : 4));
            if (t.Fishbone is { } f) body.Children.Add(Causes(k, f));
            foreach (var part in (t.Sections ?? []).Where(s => s.Items.Count > 0))
            {
                var heading = Label(k, part.Title);
                heading.TextWrapping = TextWrapping.Wrap;
                heading.Margin = new Thickness(0, 10, 0, 4);
                body.Children.Add(heading);
                AddItems(body, k, part);
            }
            Grid.SetColumn(body, 1);
            row.Children.Add(body);
            list.Children.Add(row);
        }
        Section(root, k, L.T("议题"), n.Topics.Count, panel => panel.Children.Add(list));
    }

    private static void AddItems(StackPanel panel, Look k, NoteSection part)
    {
        for (var i = 0; i < part.Items.Count; i++)
        {
            var it = part.Items[i];
            var mark = part.Style switch
            {
                "check" => Check(k),
                "todo" => Box(k),
                "warn" => Warn(k),
                _ => Dot(k),
            };
            panel.Children.Add(Item(k, mark, it.Text, it.Owner, it.T, top: i == 0 ? 0 : 7, due: it.Due));
        }
    }

    /// "Why": the question, then each cause; weakly supported ones fade.
    private static Control Causes(Look k, Fishbone f)
    {
        var box = new StackPanel();
        box.Children.Add(UiText.Bind(new TextBlock
        {
            Text = L.T("原因分析 · ") + f.Question, FontSize = k.Size - 1, FontWeight = FontWeight.SemiBold, Foreground = k.Ink,
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 4),
        }, (TextBlock.TextProperty, () => L.T("原因分析 · ") + f.Question)));
        foreach (var b in f.Branches)
        {
            var tb = Para(k, "", k.Size - 1, b.Support == 0 ? k.Faint : k.Ink, top: 3);
            tb.Text = null;
            tb.Inlines = [];
            tb.Inlines.Add(new Run(b.Label) { FontWeight = FontWeight.SemiBold });
            if (b.Detail.Length > 0) tb.Inlines.Add(new Run("　" + b.Detail) { Foreground = b.Support == 0 ? k.Faint : k.Muted });
            box.Children.Add(tb);
        }
        return new Border
        {
            Background = k.ChipBack, CornerRadius = new CornerRadius(6), Padding = new Thickness(12, 9, 12, 10),
            Margin = new Thickness(0, 10, 0, 0), Child = box,
        };
    }

    /// A section: a small heading with its count, then its content (a card in the records window).
    private static void Section(StackPanel root, Look k, string title, int count, Action<StackPanel> fill)
    {
        var inner = new StackPanel();
        var head = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, k.Cards ? 12 : 8) };
        head.Children.Add(Label(k, title, bottom: 0));
        head.Children.Add(new TextBlock { Text = count.ToString(), FontSize = 11, Foreground = k.Faint, Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
        inner.Children.Add(head);
        fill(inner);
        if (k.Cards)
            root.Children.Add(new Border
            {
                Background = Palette.Surface, BorderBrush = Palette.Line, BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6), Padding = new Thickness(18, 14, 18, 16), Margin = new Thickness(0, 0, 0, 12), Child = inner,
            });
        else
        {
            inner.Margin = new Thickness(0, 4, 0, 18);
            root.Children.Add(inner);
        }
    }

    /// One line of a list: a mark, the text, owner and deadline chips, and when it was said on the right.
    private static Control Item(Look k, Control mark, string text, string? owner, double? t, double top = 6, string? due = null)
    {
        var g = new Grid { Margin = new Thickness(0, top, 0, 0) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(22) });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        {
            var fe = mark;
            fe.VerticalAlignment = VerticalAlignment.Top;
            fe.Margin = new Thickness(0, (k.Size * 1.6 - fe.Height) / 2, 0, 0);
        }
        g.Children.Add(mark);
        Control body = Para(k, text, k.Size, k.Ink);
        // Who and by when sit on their own row under the item: set inside the text they rode below
        // its baseline and, in the narrow live panel, wrapped onto a line of their own.
        if (owner != null || due != null)
        {
            var meta = new WrapPanel { Margin = new Thickness(0, 3, 0, 1) };
            if (owner != null) meta.Children.Add(Tag(k, owner, OwnerBrush(owner, k)));
            if (due != null) meta.Children.Add(Tag(k, L.T("截止 ") + due, Palette.Warn));
            var stack = new StackPanel();
            stack.Children.Add(body);
            stack.Children.Add(meta);
            body = stack;
        }
        Grid.SetColumn(body, 1);
        g.Children.Add(body);
        if (t is { } time)
        {
            var when = UiText.Bind(new TextBlock
            {
                Text = k.At(time), FontSize = 11, Foreground = k.Faint,
                Margin = new Thickness(12, (k.Size * 1.6 - 14) / 2, 0, 0), VerticalAlignment = VerticalAlignment.Top,
            }, (ToolTip.TipProperty, () => L.T("会上提到的时间")));
            Grid.SetColumn(when, 2);
            g.Children.Add(when);
        }
        return g;
    }

    /// A name or term: bold name, what it is, and how recognition misheard it.
    private static Control Term(Look k, NoteTerm t, Control? extra = null)
    {
        var tb = new TextBlock { FontSize = k.Size - 1, TextWrapping = TextWrapping.Wrap, MaxWidth = 360, Inlines = [] };
        tb.Inlines.Add(new Run(t.Name) { FontWeight = FontWeight.SemiBold, Foreground = k.Ink });
        if (t.Note.Length > 0) tb.Inlines.Add(new Run("  " + t.Note) { Foreground = k.Muted });
        if (t.Heard.Count > 0) tb.Inlines.Add(new Run(L.T("\n识别成 ") + string.Join("、", t.Heard)) { Foreground = k.Faint, FontSize = 11 });
        Control child = tb;
        if (extra != null)
        {
            var stack = new StackPanel();
            stack.Children.Add(tb);
            stack.Children.Add(extra);
            child = stack;
        }
        return new Border
        {
            Background = k.ChipBack, CornerRadius = new CornerRadius(6), Padding = new Thickness(10, 6, 10, 6),
            Margin = new Thickness(0, 0, 8, 8), Child = child,
        };
    }

    // MARK: Small pieces

    private static TextBlock Label(Look k, string text, double bottom = 6) => new()
    {
        Text = text, FontSize = 12, FontWeight = FontWeight.SemiBold, Foreground = k.Accent, Margin = new Thickness(0, 0, 0, bottom),
    };

    /// Body text with room between lines (CJK reads better at ~1.6).
    private static TextBlock Para(Look k, string text, double size, IBrush brush, double top = 0) => new()
    {
        Text = text, FontSize = size, Foreground = brush, TextWrapping = TextWrapping.Wrap,
        LineHeight = Math.Round(size * 1.6),
        Margin = new Thickness(0, top, 0, 0),
    };

    private static Border Chip(Look k, string text, IBrush fore, IBrush back, bool small = false) => new()
    {
        Background = back, CornerRadius = new CornerRadius(10), Padding = small ? new Thickness(7, 0, 7, 1) : new Thickness(9, 2, 9, 2),
        Margin = small ? new Thickness(0) : new Thickness(0, 0, 6, 0),
        Child = new TextBlock { Text = text, FontSize = small ? 11 : 12, Foreground = fore, FontWeight = FontWeight.SemiBold },
    };

    /// A small tag in its own colour on a faint wash of it: an item's owner or deadline.
    private static Border Tag(Look k, string text, IBrush fore)
    {
        var c = fore is ISolidColorBrush sc ? sc.Color : Colors.Gray;
        var wash = Palette.Solid(c.R, c.G, c.B, k.Cards ? (byte)0x1F : (byte)0x2E);
        return new Border
        {
            Background = wash, CornerRadius = new CornerRadius(4), Padding = new Thickness(6, 1, 6, 2), Margin = new Thickness(0, 0, 6, 0),
            Child = new TextBlock { Text = text, FontSize = 11.5, Foreground = fore, FontWeight = FontWeight.SemiBold },
        };
    }

    private static Control Dot(Look k) => new Ellipse
    {
        Width = 6, Height = 6, Fill = k.Accent, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(2, 0, 0, 0),
    };

    private static Control Check(Look k)
    {
        var g = new Grid { Width = 16, Height = 16, HorizontalAlignment = HorizontalAlignment.Left };
        g.Children.Add(new Ellipse { Fill = Palette.OnAir });
        g.Children.Add(new Avalonia.Controls.Shapes.Path
        {
            Data = Geometry.Parse("M 4.5 8.2 L 7 10.6 L 11.6 5.6"), Stroke = Brushes.White, StrokeThickness = 1.7,
            StrokeLineCap = PenLineCap.Round, StrokeJoin = PenLineJoin.Round,
        });
        return g;
    }

    /// Risks and open questions: an amber exclamation.
    private static Control Warn(Look k)
    {
        var g = new Grid { Width = 16, Height = 16, HorizontalAlignment = HorizontalAlignment.Left };
        g.Children.Add(new Ellipse { Fill = Palette.Warn });
        g.Children.Add(new TextBlock
        {
            Text = "!", Foreground = Brushes.White, FontSize = 11, FontWeight = FontWeight.Bold,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, -1, 0, 0),
        });
        return g;
    }

    private static Control Box(Look k) => new Border
    {
        Width = 15, Height = 15, CornerRadius = new CornerRadius(4), BorderThickness = new Thickness(1.6),
        BorderBrush = k.Accent, HorizontalAlignment = HorizontalAlignment.Left,
    };

    /// An owner reads in the colour their voice has in the transcript.
    private static IBrush OwnerBrush(string owner, Look k)
    {
        var m = Regex.Match(owner, @"(?:发言人|發言人|说话人|Speaker|発言者|発言人|발언자)\s*(\d+)", RegexOptions.IgnoreCase);
        if (m.Success) return Palette.Speaker(int.Parse(m.Groups[1].Value));
        foreach (var (number, name) in k.Names)
            if (name.Length > 0 && name == owner) return Palette.Speaker(number);
        return owner is "你" or "我" ? Palette.OnAir : k.Accent;
    }
}
