using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using Avalonia.LogicalTree;
using HuiYi.Localization;

namespace HuiYi.Mac;

/// A transcript line's text in the records window: selectable, the words the glossary corrected
/// underlined with a dashed line (the tooltip says what was heard), and the search's hits marked.
public sealed class SelectableText : SelectableTextBlock
{
    public static readonly StyledProperty<string?> SourceProperty = AvaloniaProperty.Register<SelectableText, string?>(nameof(Source));
    public static readonly StyledProperty<IReadOnlyList<LineFix>?> MarksProperty = AvaloniaProperty.Register<SelectableText, IReadOnlyList<LineFix>?>(nameof(Marks));
    /// The search on show ("" or null: none); the window passes it down through the list's Tag.
    public static readonly StyledProperty<object?> QueryProperty = AvaloniaProperty.Register<SelectableText, object?>(nameof(Query));

    public string? Source { get => GetValue(SourceProperty); set => SetValue(SourceProperty, value); }
    public IReadOnlyList<LineFix>? Marks { get => GetValue(MarksProperty); set => SetValue(MarksProperty, value); }
    public object? Query { get => GetValue(QueryProperty); set => SetValue(QueryProperty, value); }

    protected override Type StyleKeyOverride => typeof(SelectableTextBlock);

    public SelectableText() => TextWrapping = TextWrapping.Wrap;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == SourceProperty || change.Property == MarksProperty || change.Property == QueryProperty) Render();
    }

    private static readonly TextDecorationCollection Dashed =
    [
        new TextDecoration
        {
            Location = TextDecorationLocation.Underline, Stroke = Palette.Primary, StrokeThickness = 1.2,
            StrokeDashArray = [2, 2], StrokeThicknessUnit = TextDecorationUnit.Pixel,
        },
    ];

    private void Render()
    {
        var text = Source ?? "";
        var pieces = new List<Run>();
        var marks = Marks?.Where(m => m.To.Length > 0).OrderByDescending(m => m.To.Length).ToList();
        var plain = new System.Text.StringBuilder();
        string? tip = null;
        for (var i = 0; i < text.Length;)
        {
            var hit = marks?.FirstOrDefault(m => string.CompareOrdinal(text, i, m.To, 0, m.To.Length) == 0);
            if (hit == null) { plain.Append(text[i++]); continue; }
            if (plain.Length > 0) { pieces.Add(new Run(plain.ToString())); plain.Clear(); }
            var froms = string.Join("、", marks!.Where(m => m.To == hit.To).Select(m => m.From).Distinct());
            pieces.Add(new Run(hit.To) { TextDecorations = Dashed });
            // A run can't carry a tooltip in Avalonia: the box tells it, for the first corrected word.
            tip ??= L.F("识别为「{0}」，已按词库改成「{1}」", froms, hit.To);
            i += hit.To.Length;
        }
        if (plain.Length > 0 || pieces.Count == 0) pieces.Add(new Run(plain.ToString()));
        ToolTip.SetTip(this, tip);
        var inlines = new InlineCollection();
        inlines.AddRange(TextHighlight.Split(pieces, Query as string ?? ""));
        Inlines = inlines;
    }
}

/// The search's yellow marks in any text of the notes: their runs split around each hit. The
/// unmarked runs are kept, so a new search (or none) starts from them.
public static class TextHighlight
{
    public static IBrush Hit => Palette.SearchHighlightBg;
    private static readonly ConditionalWeakTable<TextBlock, List<Run>> Original = new();

    /// Marks `query` in `box` (""/null clears); how many hits.
    public static int Apply(TextBlock box, string? query)
    {
        query ??= "";
        if (!Original.TryGetValue(box, out var runs))
        {
            if (query.Length == 0) return 0;
            runs = box.Inlines is { Count: > 0 } existing
                ? existing.OfType<Run>().Select(Copy).ToList()
                : [new Run(box.Text ?? "")];
            Original.Add(box, runs);
        }
        var split = Split(runs.Select(Copy).ToList(), query);
        var inlines = new InlineCollection();
        inlines.AddRange(split);
        box.Inlines = inlines;
        return query.Length == 0 ? 0 : Count(string.Concat(runs.Select(r => r.Text)), query);
    }

    public static int Count(string? text, string query)
    {
        if (string.IsNullOrEmpty(text) || query.Length == 0) return 0;
        var n = 0;
        for (var at = text.IndexOf(query, StringComparison.OrdinalIgnoreCase); at >= 0; at = text.IndexOf(query, at + query.Length, StringComparison.OrdinalIgnoreCase)) n++;
        return n;
    }

    /// `runs` with every case-blind hit of `query` cut out into a run of its own on a yellow ground.
    public static List<Run> Split(List<Run> runs, string query)
    {
        if (query.Length == 0) return runs;
        var all = string.Concat(runs.Select(r => r.Text));
        var hits = new List<(int Start, int End)>();
        for (var at = all.IndexOf(query, StringComparison.OrdinalIgnoreCase); at >= 0; at = all.IndexOf(query, at + query.Length, StringComparison.OrdinalIgnoreCase))
            hits.Add((at, at + query.Length));
        if (hits.Count == 0) return runs;
        var result = new List<Run>();
        var offset = 0;
        foreach (var run in runs)
        {
            var text = run.Text ?? "";
            var start = offset;
            var end = offset + text.Length;
            var cut = start;
            foreach (var (hs, he) in hits)
            {
                var s = Math.Max(hs, start);
                var e = Math.Min(he, end);
                if (s >= e) continue;
                if (s > cut) result.Add(Piece(run, text[(cut - start)..(s - start)], false));
                result.Add(Piece(run, text[(s - start)..(e - start)], true));
                cut = e;
            }
            if (cut < end) result.Add(Piece(run, text[(cut - start)..], false));
            offset = end;
        }
        return result;
    }

    private static Run Piece(Run like, string text, bool hit)
    {
        var r = Copy(like);
        r.Text = text;
        if (hit) r.Background = Hit;
        return r;
    }

    private static Run Copy(Run r)
    {
        var c = new Run(r.Text) { TextDecorations = r.TextDecorations, Background = r.Background };
        if (r.IsSet(TextElement.ForegroundProperty)) c.Foreground = r.Foreground;
        if (r.IsSet(TextElement.FontWeightProperty)) c.FontWeight = r.FontWeight;
        if (r.IsSet(TextElement.FontSizeProperty)) c.FontSize = r.FontSize;
        if (r.IsSet(TextElement.FontStyleProperty)) c.FontStyle = r.FontStyle;
        return c;
    }

    /// The notes' text blocks made selectable (the Windows app's SelectableText.MakeSelectable): each
    /// plain TextBlock under `root` becomes a SelectableTextBlock that looks the same.
    public static Control MakeSelectable(Control root)
    {
        switch (root)
        {
            case Panel panel:
                for (var i = 0; i < panel.Children.Count; i++)
                {
                    var child = panel.Children[i];
                    var swap = MakeSelectable(child);
                    if (ReferenceEquals(child, swap)) continue;
                    panel.Children.RemoveAt(i);
                    panel.Children.Insert(i, swap);
                }
                break;
            case Decorator { Child: { } inner } d:
                d.Child = null;
                d.Child = MakeSelectable(inner);
                break;
            case ContentControl { Content: Control content } cc when root is not Button:
                cc.Content = null;
                cc.Content = MakeSelectable(content);
                break;
        }
        if (root.GetType() != typeof(TextBlock)) return root;
        var t = (TextBlock)root;
        var box = new SelectableTextBlock
        {
            FontSize = t.FontSize, FontWeight = t.FontWeight, FontStyle = t.FontStyle, Foreground = t.Foreground, Margin = t.Margin,
            MaxWidth = t.MaxWidth, TextWrapping = t.TextWrapping, TextTrimming = t.TextTrimming, LineHeight = t.LineHeight,
            TextAlignment = t.TextAlignment, HorizontalAlignment = t.HorizontalAlignment, VerticalAlignment = t.VerticalAlignment,
            IsVisible = t.IsVisible, Opacity = t.Opacity, Padding = t.Padding, Background = t.Background,
        };
        if (t.IsSet(TextBlock.FontFamilyProperty)) box.FontFamily = t.FontFamily;
        if (ToolTip.GetTip(t) is { } tip) ToolTip.SetTip(box, tip);
        Grid.SetColumn(box, Grid.GetColumn(t));
        Grid.SetRow(box, Grid.GetRow(t));
        Grid.SetColumnSpan(box, Grid.GetColumnSpan(t));
        DockPanel.SetDock(box, DockPanel.GetDock(t));
        if (t.Inlines is { Count: > 0 } inl)
        {
            var runs = inl.OfType<Run>().Select(Copy).ToList();
            var c = new InlineCollection();
            c.AddRange(runs);
            box.Inlines = c;
        }
        else box.Text = t.Text;
        return box;
    }

    /// Every text block under `root` that can be searched (the notes' selectable ones).
    /// The logical tree: the notes are searched as soon as they are built, before they are laid out.
    public static IEnumerable<SelectableTextBlock> Boxes(Control root) =>
        root.GetLogicalDescendants().OfType<SelectableTextBlock>().Where(b => b is not SelectableText);
}
