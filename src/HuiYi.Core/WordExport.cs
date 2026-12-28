using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using HuiYi.Localization;

namespace HuiYi;

public static class WordExport
{
    /// Skip saving a title-only document when the proofreading terms were its only content.
    public static bool CanExport(Session session) => session.Notes is not { Terms.Count: > 0 } ||
        session.Lines.Count > 0 || TranscriptExport.HasNotesBody(session.Notes);

    public static byte[] Create(Session session, SpeakerDisplayMode defaultDisplay = SpeakerDisplayMode.Name)
    {
        var mode = SpeakerLabels.DisplayModeOf(session, defaultDisplay);
        using var stream = new MemoryStream();
        using (var document = WordprocessingDocument.Create(stream, WordprocessingDocumentType.Document))
        {
            var main = document.AddMainDocumentPart();
            var body = new Body();
            main.Document = new Document(body);
            main.AddNewPart<StyleDefinitionsPart>().Styles = new Styles(
                new Style(new StyleName { Val = "Normal" },
                    new StyleParagraphProperties(new SpacingBetweenLines { After = "120", Line = "288", LineRule = LineSpacingRuleValues.Auto }),
                    new StyleRunProperties(new RunFonts { Ascii = "Calibri", HighAnsi = "Calibri", EastAsia = "Microsoft YaHei" }, new FontSize { Val = "22" }))
                { Type = StyleValues.Paragraph, StyleId = "Normal", Default = true },
                HeadingStyle("Title", "32", null), HeadingStyle("Heading1", "28", 0), HeadingStyle("Heading2", "24", 1), HeadingStyle("Heading3", "22", 2));
            main.AddNewPart<NumberingDefinitionsPart>().Numbering = new Numbering(
                new AbstractNum(new Level(new StartNumberingValue { Val = 1 },
                    new NumberingFormat { Val = NumberFormatValues.Bullet }, new LevelText { Val = "•" },
                    new ParagraphProperties(new Indentation { Left = "360", Hanging = "240" })) { LevelIndex = 0 }) { AbstractNumberId = 1 },
                new NumberingInstance(new AbstractNumId { Val = 1 }) { NumberID = 1 });

            body.Append(Paragraph(session.DisplayTitle, "Title"));
            var start = session.StartedAt.ToLocalTime();
            string At(double seconds) => NotesPrompt.ClockAt(start, seconds);
            body.Append(Paragraph($"{start:yyyy-MM-dd HH:mm} · {L.T("时长")} {TranscriptExport.Clock(session.Duration.TotalSeconds)}"));
            if (session.Notes is { } written && TranscriptExport.HasNotesBody(written))
            {
                var notes = SpeakerLabels.FormatNotes(written, SpeakerLabels.Names(session), mode, n => L.F("发言人 {0}", n));
                body.Append(Paragraph(L.T("纪要"), "Heading1"));
                if (notes.Summary.Length > 0) body.Append(Paragraph(notes.Summary));
                foreach (var topic in notes.Topics)
                {
                    body.Append(Paragraph($"{At(topic.Start)} {topic.Title}", "Heading2"));
                    if (!string.IsNullOrEmpty(topic.Summary)) body.Append(Paragraph(topic.Summary));
                    for (var i = 0; i < topic.Points.Count; i++)
                        body.Append(Bullet(topic.Points[i] + (topic.PointTime(i) is { } time ? $"（{At(time)}）" : "")));
                    if (topic.Fishbone is { } fishbone)
                    {
                        body.Append(Paragraph(L.T("原因分析") + " · " + fishbone.Question));
                        foreach (var branch in fishbone.Branches) body.Append(Bullet(branch.Label + " · " + branch.Detail));
                    }
                    WriteSections(topic.Sections ?? [], "Heading3");
                }
                void WriteSections(IEnumerable<NoteSection> sections, string heading)
                {
                    foreach (var section in sections.Where(p => p.Items.Count > 0))
                    {
                        body.Append(Paragraph(section.Title, heading));
                        string Evidence(NoteItem i) => section.Owner != null && i.T is { } t ? $"（{At(t)}）" : "";
                        if (section.Style == "todo") body.Append(TodoTable(section, Evidence));
                        else foreach (var item in section.Items)
                        {
                            var extra = new[] { item.Owner, item.Due }.Where(x => !string.IsNullOrEmpty(x)).ToList();
                            body.Append(Bullet(item.Text + (extra.Count > 0 ? $"（{string.Join("，", extra)}）" : "") + Evidence(item)));
                        }
                    }
                }
                WriteSections(notes.Parts(), "Heading2");
            }
            body.Append(Paragraph(L.T("逐字稿"), "Heading1"));
            var numbers = SpeakerLabels.Numbers(session);
            var names = SpeakerLabels.Names(session);
            foreach (var line in session.Lines)
            {
                var who = SpeakerLabels.Who(line, numbers, names, mode, n => L.F("发言人 {0}", n), L.T("我"), L.T("发言人"));
                var paragraph = new Paragraph(new ParagraphProperties(new ParagraphStyleId { Val = "Normal" }),
                    new Run(new RunProperties(new Bold()), Text($"{At(line.T)} {who}  ")),
                    TextRun(line.Src));
                if (!string.IsNullOrEmpty(line.Dst)) paragraph.ParagraphProperties!.Append(new KeepNext());
                body.Append(paragraph);
                if (!string.IsNullOrEmpty(line.Dst)) body.Append(Paragraph(line.Dst));
            }
            body.Append(new SectionProperties(new PageSize { Width = 11906, Height = 16838 },
                new PageMargin { Top = 1134, Right = 1134, Bottom = 1134, Left = 1134, Header = 567, Footer = 567, Gutter = 0 }));
        }
        return stream.ToArray();
    }

    private static Style HeadingStyle(string id, string size, int? level)
    {
        var properties = new StyleParagraphProperties(new KeepNext(), new SpacingBetweenLines { Before = "240", After = "120" });
        if (level is { } value) properties.Append(new OutlineLevel { Val = value });
        return new Style(new StyleName { Val = id }, new BasedOn { Val = "Normal" }, properties,
            new StyleRunProperties(new Bold(), new Color { Val = "1E2235" }, new FontSize { Val = size }))
        { Type = StyleValues.Paragraph, StyleId = id };
    }

    private static Text Text(string value) => new(value) { Space = SpaceProcessingModeValues.Preserve };

    private static Run TextRun(string value)
    {
        var run = new Run();
        var lines = value.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            if (i > 0) run.Append(new Break());
            run.Append(Text(lines[i]));
        }
        return run;
    }

    private static Paragraph Paragraph(string value, string style = "Normal") =>
        new(new ParagraphProperties(new ParagraphStyleId { Val = style }), TextRun(value));

    private static Paragraph Bullet(string value)
    {
        var paragraph = Paragraph(value);
        paragraph.ParagraphProperties!.Append(new NumberingProperties(new NumberingLevelReference { Val = 0 }, new NumberingId { Val = 1 }));
        return paragraph;
    }

    private static Table TodoTable(NoteSection section, Func<NoteItem, string> evidence)
    {
        var columns = new List<(string Title, string Width, Func<NoteItem, string> Value)>
        {
            (L.T("事项"), (9600 - (section.Owner != false ? 1600 : 0) - (section.Due != false ? 2800 : 0)).ToString(),
                i => (section.Owner != null && i.Done == true ? "✓ " : "") + i.Text + evidence(i)),
        };
        if (section.Owner != false) columns.Add((L.T("负责人"), "1600", i => i.Owner ?? "—"));
        if (section.Due != false) columns.Add((L.T("截止时间"), "2800", i => i.Due ?? "—"));
        var table = new Table(new TableProperties(new TableWidth { Width = "9600", Type = TableWidthUnitValues.Dxa },
            new TableBorders(new TopBorder { Val = BorderValues.Single, Size = 4, Color = "D5D9E3" },
                new LeftBorder { Val = BorderValues.Single, Size = 4, Color = "D5D9E3" },
                new BottomBorder { Val = BorderValues.Single, Size = 4, Color = "D5D9E3" },
                new RightBorder { Val = BorderValues.Single, Size = 4, Color = "D5D9E3" },
                new InsideHorizontalBorder { Val = BorderValues.Single, Size = 4, Color = "D5D9E3" },
                new InsideVerticalBorder { Val = BorderValues.Single, Size = 4, Color = "D5D9E3" })),
            new TableGrid(columns.Select(c => new GridColumn { Width = c.Width })));
        var header = TableRow(columns.Select(c => (c.Title, c.Width)));
        header.PrependChild(new TableRowProperties(new TableHeader()));
        foreach (var cell in header.Elements<TableCell>())
        {
            cell.TableCellProperties!.Append(new Shading { Fill = "ECEEFC", Val = ShadingPatternValues.Clear });
            cell.Descendants<Run>().First().PrependChild(new RunProperties(new Bold()));
        }
        table.Append(header);
        foreach (var item in section.Items) table.Append(TableRow(columns.Select(c => (c.Value(item), c.Width))));
        return table;
    }

    private static TableRow TableRow(IEnumerable<(string Value, string Width)> values) => new(values.Select(c =>
        new TableCell(new TableCellProperties(new TableCellWidth { Width = c.Width, Type = TableWidthUnitValues.Dxa }), Paragraph(c.Value))));
}
