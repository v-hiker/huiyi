using System.IO;
using System.Windows;
using System.Windows.Controls;
using HuiYi.Localization;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace HuiYi.App;

/// Developer switch --snapshot <folder>: renders every window to PNG off screen, then quits. For
/// checking the UI without taking over the desktop (and the capture-proof panels render too).
public static class Snapshot
{
    private static void SaveSpeakerMergeConfirmation(string folder)
    {
        var example = new Session
        {
            VoiceNames = new() { ["1"] = "Daniel" },
            Lines = Enumerable.Range(0, 18).Select(i => new TranscriptLine
            {
                Voice = i < 12 ? 1 : i < 16 ? 2 : i == 16 ? 3 : 4,
                Src = "演示句子", T = i * 10, End = i * 10 + 7,
            }).ToList(),
        };
        var speakers = SpeakerMergeWindow.Choices(example, SpeakerDisplayMode.Name);
        Save(new SpeakerMergeWindow(speakers.Single(s => s.Voice == 4), speakers.Where(s => s.Voice != 4), live: false),
            folder, "transcript-speaker-merge");
    }

    public static async Task Run(AppModel model, string folder)
    {
        Directory.CreateDirectory(folder);
        // Show what the app looks like set up: translation on, past the first-run wizard.
        model.Settings.TranslationOn = true;
        model.Settings.OnboardingDone = true;
        // HUIYI_SNAPSHOT_READING_SCALE=1.5 / HUIYI_SNAPSHOT_SUBTITLE_SIZE=48: render at another text size.
        if (double.TryParse(Environment.GetEnvironmentVariable("HUIYI_SNAPSHOT_READING_SCALE"), out var reading)) model.SetReadingScale(reading);
        if (double.TryParse(Environment.GetEnvironmentVariable("HUIYI_SNAPSHOT_SUBTITLE_SIZE"), out var subtitleSize)) model.Settings.SubtitleFontSize = subtitleSize;
        var latest = model.Store.All.FirstOrDefault(s => s.Lines.Count > 0);
        if (latest != null && latest.Notes == null) model.Store.SetNotes(latest.Id, Sample());
        // The glossary at work: a line it corrected (underlined), and a term the AI found misheard.
        if (latest != null)
            model.Store.Mutate(latest.Id, s =>
            {
                if (s.Lines.FirstOrDefault(l => l.Src.Contains("压测")) is { } line) line.Fixes = [new LineFix { From = "鸭测", To = "压测" }];
                if (s.Notes is { } n)
                {
                    n.Terms.RemoveAll(t => t.Name == "压测");
                    n.Terms.Insert(0, new NoteTerm { Name = "压测", Note = "压力测试", Heard = ["鸭测"] });
                }
            });

        if (latest != null) SaveRecordingActions(model, latest, folder);
        Save(VoiceRenameWindow.MergeConfirmationForSnapshot(), folder, "voice-merge-confirmation");
        SaveSpeakerMergeConfirmation(folder);
        Save(new SetupWindow(model), folder, "setup");
        var main = new MainWindow(model);
        Save(main, folder, "main-notes", keepOpen: true);
        SaveElement((FrameworkElement)main.NotesHost.Content, folder, "main-notes-terms", Theme.Ground);
        main.ShowCleanedTab();
        Save(main, folder, "main-cleaned", keepOpen: true);
        main.ShowTab(notes: false);
        Save(main, folder, "main-lines", keepOpen: true);
        SaveMultiSelection(model, main, folder);
        Save(TermFixWindow.ForSnapshot("网管", 2), folder, "term-fix");
        Save(LineEditWindow.ForSnapshot("发言人 1", "14:05", "超时的问题定位到了，是网关的配置不对。", "We found the timeout: the gateway was misconfigured."), folder, "line-edit");
        if (latest != null) Save(new SpeakersWindow(model, latest.Id), folder, "speakers");
        if (latest != null) Save(new AskMeetingWindow(model, latest.Id), folder, "ask-meeting");
        if (latest != null) Save(new ScratchpadWindow(latest, _ => { }), folder, "scratchpad");
        Save(StickyNotesWindow.ForSnapshot(preview: false), folder, "sticky-notes-edit");
        Save(StickyNotesWindow.ForSnapshot(preview: true), folder, "sticky-notes-preview");
        Save(new TodoCenterWindow(model, _ => { }), folder, "todos");
        Save(new GroupNameWindow(model.Store), folder, "group-new");
        Save(new MediaImportWindow(model), folder, "media-import");
        // The AI page needs a service to show (snapshots work on a copy of the settings too).
        if (model.Settings.Providers.Count == 0)
        {
            model.Settings.Providers.Add(ProviderPreset.Find("ucloud").Create());
            model.Settings.Providers.Add(ProviderPreset.Find("deepseek").Create());
        }
        var settings = new SettingsWindow(model);
        Save(settings, folder, "settings", keepOpen: true);
        SaveTranslationSource(model, settings, folder);
        settings.Pages.SelectedIndex = 4;
        Save(settings, folder, "settings-sync", keepOpen: true);
        settings.Pages.SelectedIndex = 5;
        Save(settings, folder, "settings-general", keepOpen: true);
        settings.Pages.SelectedIndex = 1;
        Save(settings, folder, "settings-ai", keepOpen: true);
        // An open drop-down lives in its own popup: render its list on its own.
        foreach (var (box, name) in new[] { (settings.PresetBox, "dropdown-platforms"), (settings.ModelBox, "dropdown-models") })
        {
            box.IsDropDownOpen = true;
            settings.UpdateLayout();
            settings.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            if (box.Template.FindName("PART_Popup", box) is System.Windows.Controls.Primitives.Popup { Child: FrameworkElement list })
                SaveElement(list, folder, name, Theme.Ground);
            box.IsDropDownOpen = false;
        }
        settings.Pages.SelectedIndex = 2;
        Save(settings, folder, "settings-speak", keepOpen: true);
        settings.CloneVoiceOn.IsChecked = true;
        settings.UpdateLayout();
        settings.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        if (settings.CloneVoicePanel.Parent is FrameworkElement { Parent: FrameworkElement voiceCard })
            SaveElement(voiceCard, folder, "settings-speak-clone", Theme.Ground);
        settings.CloneVoiceOn.IsChecked = false;
        settings.Close();
        var setup = new SetupWindow(model);
        setup.ShowStep(3);
        Save(setup, folder, "setup-speak");

        // The template center: a built-in template, then one of the user's being edited.
        var templates = new TemplateWindow(model, "weekly");
        Save(templates, folder, "templates", keepOpen: true);
        templates.CopyForSnapshot();
        Save(templates, folder, "templates-mine");

        // The glossary, with the demo meeting's words (a temp copy of the settings folder).
        model.Glossary.Import("Priya\t普丽雅|普利亚\t\t支付组，负责接口联调\n网关\t网管\tgateway\t支付请求的入口服务\t支付项目\n"
                              + "回归测试\t\tregression test\t\n压测\t鸭测\tload test\t压力测试\nKubernetes\t酷伯奈提斯\t\t\t支付项目\n");
        model.Glossary.SetTemplates("支付项目", ["weekly", "requirements"]);
        var glossary = new GlossaryWindow(model);
        glossary.TryBox.Text = "我周五前改好网管配置，跟普丽雅确认后跑一轮鸭测。";
        Save(glossary, folder, "glossary");
        Save(GroupScopeWindow.ForSnapshot("支付项目", model.Templates, model.Glossary.TemplatesOf("支付项目")), folder, "glossary-scope");
        if (Environment.GetCommandLineArgs().Contains("--demo")) VerifyGlossaryReview(model, folder);

        // Notes in a work template, with owners, deadlines and risks.
        // The open meeting's own notes when they use sections (the --demo one does), else a sample.
        var weekly = latest?.Notes is { Sections.Count: > 0 } own ? own
            : NotesPrompt.Parse(WeeklySample, [0, 65, 300, 420, 610, 900], 0, NoteTemplates.Find("weekly", []))!;
        var notesStart = latest?.Notes is { Sections.Count: > 0 } ? latest.StartedAt.ToLocalTime() : DateTime.Today.AddHours(14);
        // Laid out on its own, not in a window: a window can't be taller than the screen.
        var sheet = new System.Windows.Controls.Border
        {
            Width = 760, Padding = new Thickness(24), Background = Theme.Ground,
            Child = NotesRenderer.Build(weekly, notesStart, 14, cards: true),
        };
        sheet.Measure(new Size(760, double.PositiveInfinity));
        sheet.Arrange(new Rect(sheet.DesiredSize));
        sheet.UpdateLayout();
        SaveElement(sheet, folder, "notes-weekly", sheet.Background);
        // The same notes as the live panel draws them (dark, narrow): owners and deadlines under each to-do.
        var night = new System.Windows.Controls.Border
        {
            Width = 380, Padding = new Thickness(14), Background = new SolidColorBrush(Color.FromRgb(0x1B, 0x1E, 0x2B)),
            Child = NotesRenderer.Build(weekly, notesStart, 14),
        };
        night.Measure(new Size(380, double.PositiveInfinity));
        night.Arrange(new Rect(night.DesiredSize));
        night.UpdateLayout();
        SaveElement(night, folder, "panel-notes-full", night.Background);

        var panel = new NotesWindow(model);
        if (latest != null)
        {
            panel.Preview(latest.Id, notesTab: false);
            Save(panel, folder, "panel-lines", keepOpen: true);
            panel.Preview(latest.Id, notesTab: true);
            Save(panel, folder, "panel-notes", keepOpen: true);
            // The microphone closed from the panel: a red crossed-out mic.
            model.SetMic(false);
            Save(panel, folder, "panel-mic-off", keepOpen: true);
            model.SetMic(true);
            // Ended, hidden from captures: the longest header (已结束 · 正在整理纪要, 对方看不到, 开始新会议).
            panel.OnStopped();
            panel.PreviewShared();
            Save(panel, folder, "panel-ended-shared", keepOpen: true);
            panel.Width = panel.MinWidth;
            panel.PreviewShared();
            Save(panel, folder, "panel-ended-shared-narrow");
        }
        Save(SpeakerNameWindow.ForSnapshot(2, "Daniel"), folder, "speaker-name");
        // The tray menu's look: its items in a window (a real context menu needs the tray to open).
        var items = new System.Windows.Controls.StackPanel();
        foreach (var (text, on, enabled) in new[] { ("开始收听", false, true), ("打开实时面板", false, false), ("翻译字幕", true, true), ("-", false, true),
                     ("会议记录", false, true), ("纪要模板", false, true), ("设置", false, true), ("-", false, true), ("退出会译", false, true) })
            items.Children.Add(text == "-" ? new System.Windows.Controls.Separator()
                : new System.Windows.Controls.MenuItem { Header = text, IsChecked = on, IsEnabled = enabled });
        var menuHost = new Window
        {
            SizeToContent = SizeToContent.WidthAndHeight, Background = Theme.PopupBg,
            Content = new System.Windows.Controls.Border { Padding = new Thickness(4), Width = 160, Child = items },
        };
        Save(menuHost, folder, "tray-menu");
        var ready = new NotesWindow(model);
        Prepare(ready);
        ready.ShowReady();
        Save(ready, folder, "panel-ready");
        Save(UpdateWindow.ForSnapshot(model, App.Updates, "0.1.5",
            ["单击托盘图标先打开面板，点「开始会议」才开始录制", "在实时面板里点发言人的名字就能改名，纪要跟着变",
             "新的删除按钮和确认弹窗", "发现新版本时先问你，点「立即更新」才下载"]), folder, "update");
        Save(Dialog.ForSnapshot("删除「11月4日 支付项目周会」？", "逐字稿和纪要会一起删掉，删除后无法恢复。", "删除", true), folder, "dialog-delete");
        Save(EndMeetingPopover.ForSnapshot(), folder, "end-meeting-popover");

        var subs = new SubtitleWindow(model);
        subs.Width = 900;
        Prepare(subs);
        // Snapshots work on a copy of the settings: show the translation whatever the user chose.
        model.Settings.TranslationOn = true;
        subs.Show(new MeetingController.Subtitle("超时的问题定位到了，是网关的配置不对。",
            "We found the timeout: the gateway was misconfigured.", false));
        Save(subs, folder, "subtitle", keepOpen: true);
        model.SetMic(false);
        Save(subs, folder, "subtitle-mic-off", keepOpen: true);
        model.SetMic(true);
        // A long stream, as in a monologue: each box keeps its two lines and shows the end.
        subs.Show(new MeetingController.Subtitle(
            "那篇文章对我启发特别大。这一切之所以能够发生，就是因为我不知道为什么我在。去年到今年，我个人完成了某种神奇的改变。我不知道为什么发生了什么，可能就是一个时间到这一步了。对，量变完成了质变了。我从一个",
            "That article was incredibly inspiring to me. It can happen precisely because I don't know why I'm here. From last year to this year, I personally underwent some kind of magical change.",
            true));
        Save(subs, folder, "subtitle-long");
        await Task.Delay(100);
    }

    private static void SaveRecordingActions(AppModel model, Session session, string folder)
    {
        var recordings = AudioArchive.FindAudioFiles(model.Store.SessionFolder(session.Id)).ToArray();
        var created = recordings.Length == 0 ? Path.Combine(model.Store.SessionFolder(session.Id), "audio.wav") : null;
        if (created != null)
        {
            using var wav = new HuiYi.Audio.Pcm16WavWriter(created);
            wav.Write(new float[16_000]);
        }
        try
        {
            var main = new MainWindow(model);
            var menu = new System.Windows.Controls.ContextMenu();
            main.AddRecordingExport(menu, session.Id);
            if (menu.Items.Count != 2) throw new InvalidOperationException("Recording export was unavailable.");
            var items = new System.Windows.Controls.StackPanel();
            while (menu.Items.Count > 0)
            {
                var item = (UIElement)menu.Items[0];
                menu.Items.RemoveAt(0);
                items.Children.Add(item);
            }
            Save(new Window { SizeToContent = SizeToContent.WidthAndHeight, Background = Theme.PopupBg, Content = items }, folder, "export-recording");
            main.Close();
            Save(Dialog.MeetingDeletion(HuiYi.Localization.L.F("删除「{0}」？", session.DisplayTitle),
                HuiYi.Localization.L.F("逐字稿和纪要会被删除。这场会议有 {0} 个本地录音文件，可以先另存，或连同会议一起删除。",
                    Math.Max(1, recordings.Length))), folder, "delete-with-recording");
        }
        finally { if (created != null) File.Delete(created); }
    }

    /// The meeting list with two meetings Ctrl-selected (the batch actions' highlight).
    private static void SaveMultiSelection(AppModel model, MainWindow main, string folder)
    {
        var groups = main.SessionList.Items.OfType<SessionGroupNode>().ToList();
        var rows = groups.SelectMany(g => g.Children).Where(r => r.Id != model.Store.LiveId).Take(2).ToList();
        if (rows.Count == 2)
        {
            main.ApplyMeetingSelection(rows[0], System.Windows.Input.ModifierKeys.Control);
            main.ApplyMeetingSelection(rows[1], System.Windows.Input.ModifierKeys.Control);
            foreach (var group in groups.Where(group => group.Children.Any(rows.Contains)))
                group.IsExpanded = true;
        }
        Save(main, folder, "records-multiselect");
    }

    private static void SaveTranslationSource(AppModel model, SettingsWindow window, string folder)
    {
        var box = window.MachineBox;
        var selected = box.Items.OfType<System.Windows.Controls.ComboBoxItem>().Last();
        var source = (string)selected.Tag;
        var provider = MachineTranslators.AiSourceServiceId(source);
        box.SelectedItem = selected;
        if (provider == null || model.Settings.SelectedTranslationProvider()?.Id != provider || AppSettings.Load().MachineTranslator != source)
            throw new InvalidOperationException("Selecting an AI translation model did not persist it.");
        box.BringIntoView();
        Save(window, folder, "settings-translation-source", keepOpen: true);
        box.IsDropDownOpen = true;
        window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        if (box.Template.FindName("PART_Popup", box) is System.Windows.Controls.Primitives.Popup { Child: FrameworkElement list })
            SaveElement(list, folder, "dropdown-translation-source", Theme.PopupBg);
        box.IsDropDownOpen = false;

        window.Pages.SelectedIndex = 1;
        window.ActiveBox.SelectedItem = window.ActiveBox.Items.OfType<System.Windows.Controls.ComboBoxItem>().Single(item => Equals(item.Tag, provider));
        window.Dispatcher.BeginInvoke(() =>
        {
            var dialog = Application.Current.Windows.OfType<Dialog>().Single(w => w.Owner == window);
            var button = LogicalChildren(dialog).OfType<System.Windows.Controls.Button>().Single(b => Equals(b.Content, HuiYi.Localization.L.T("删除")));
            button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent, button));
        });
        window.DeleteBtn.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent, window.DeleteBtn));
        window.Pages.SelectedIndex = 0;
        if (model.Settings.MachineTranslator != MachineTranslators.Auto || AppSettings.Load().MachineTranslator != MachineTranslators.Auto
            || window.MachineFallbackHint.Visibility != Visibility.Visible)
            throw new InvalidOperationException("Deleting the selected model did not restore automatic translation.");
        window.MachineFallbackHint.BringIntoView();
        Save(window, folder, "settings-translation-fallback", keepOpen: true);
    }

    private static IEnumerable<DependencyObject> LogicalChildren(DependencyObject root)
    {
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            yield return child;
            foreach (var descendant in LogicalChildren(child)) yield return descendant;
        }
    }

    private static void VerifyGlossaryReview(AppModel model, string folder)
    {
        var term = new NoteTerm { Name = "灯塔网关", Heard = ["灯塔网管"] };
        var start = DateTime.UtcNow;
        var id = model.Store.Import(new Session
        {
            StartedAt = start, EndedAt = start.AddMinutes(1),
            Lines = [new() { Src = "灯塔网管" }], Notes = new() { Terms = [term] },
        });
        TermReviewItem Resolve() => model.GlossaryReview.Resolve(id, term, model.GlossaryFor(id), model.Glossary)!;
        var review = new GlossaryCandidatesWindow(model, [Resolve()], meetingId: id);
        Save(review, folder, "glossary-review", keepOpen: true);
        var entry = new GlossaryTerm { Text = term.Name, Misheard = [.. term.Heard] };
        if (model.Glossary.SaveIn(null, entry) != GlossaryWriteResult.Saved)
            throw new InvalidOperationException("Could not seed the glossary review recheck.");
        var submit = Children<Button>(review).Single(b => Equals(b.Content, L.F("加入所选（{0}）", 1)));
        submit.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (review.SavedCount != 0 || !Children<TextBlock>(review).Any(t => t.Text == L.F("已收录到{0}", L.T("全局词库"))))
            throw new InvalidOperationException("The stale review did not show the refreshed glossary match.");
        Save(review, folder, "glossary-review-rechecked");

        var editor = new GlossaryWindow(model, termId: entry.Id, reviewItem: Resolve());
        Prepare(editor);
        editor.TextBox.Text = "我确认的旧草稿";
        model.Store.SetNotes(id, new MeetingNotes { Terms = [new() { Name = term.Name, Heard = ["灯塔望关"] }] });
        editor.SaveBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (editor.SaveBtn.IsEnabled || model.Glossary.Original(null, entry.Id)?.Text != term.Name)
            throw new InvalidOperationException("The stale glossary editor did not block the write.");
        Save(editor, folder, "glossary-editor-rechecked");
    }

    private static IEnumerable<T> Children<T>(DependencyObject root) where T : DependencyObject
    {
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            if (child is T match) yield return match;
            foreach (var descendant in Children<T>(child)) yield return descendant;
        }
    }

    private static void Prepare(Window w)
    {
        w.ShowActivated = false;
        w.WindowStartupLocation = WindowStartupLocation.Manual;
        w.Left = -30000;
        w.Top = -30000;
        if (!w.IsVisible) w.Show();
        w.UpdateLayout();
    }

    private static void Save(Window w, string folder, string name, bool keepOpen = false)
    {
        Prepare(w);
        w.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        // A transparent window shows on the desktop: give it a neutral backdrop.
        var back = w.AllowsTransparency ? new SolidColorBrush(Color.FromRgb(0x6B, 0x70, 0x80)) : w.Background;
        SaveElement((FrameworkElement)w.Content, folder, name, back);
        if (!keepOpen) w.Close();
    }

    private static void SaveElement(FrameworkElement root, string folder, string name, Brush back)
    {
        var width = (int)Math.Ceiling(root.ActualWidth);
        var height = (int)Math.Ceiling(root.ActualHeight);
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(back, null, new Rect(0, 0, width + 40, height + 40));
            dc.DrawRectangle(new VisualBrush(root), null, new Rect(20, 20, width, height));
        }
        // HUIYI_SNAPSHOT_SCALE=2: sharp captures for a 1080p film or a retina README.
        var scale = double.TryParse(Environment.GetEnvironmentVariable("HUIYI_SNAPSHOT_SCALE"), out var s) && s > 0 ? s : 1;
        var bmp = new RenderTargetBitmap((int)Math.Ceiling((width + 40) * scale), (int)Math.Ceiling((height + 40) * scale),
            96 * scale, 96 * scale, PixelFormats.Pbgra32);
        bmp.Render(visual);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        using (var f = File.Create(Path.Combine(folder, name + ".png"))) enc.Save(f);
    }

    private const string WeeklySample = """
        {"title": "支付项目周会", "summary": "支付网关改造按计划推进，登录模块回归通过；超时问题定位到网关配置，需在周五前修复。上线日期维持 11月10日（周一）。",
         "topics": [
           {"start": 0, "title": "本周进展", "summary": "各模块进度回顾。", "points": [{"text": "登录模块回归测试全部通过", "evidence": ["L1"]}, {"text": "支付接口联调完成 80%", "evidence": ["L2"]}]},
           {"start": 420, "title": "超时问题", "summary": "定位到网关配置。", "points": [{"text": "网关超时阈值配置过低", "evidence": ["L4"]}, {"text": "改完后需要压测一轮", "evidence": ["L5"]}]}],
         "progress": [{"text": "登录模块回归测试全部通过", "evidence": ["L1"]}, {"text": "支付接口联调完成 80%", "evidence": ["L2"]}],
         "next": [{"text": "完成支付接口联调", "evidence": ["L3"]}, {"text": "准备上线检查清单", "evidence": ["L5"]}],
         "risks": [{"text": "测试环境不稳定，可能拖慢压测", "owner": "发言人2", "evidence": ["L4"]}],
         "conclusions": [{"text": "上线日期维持 11月10日（周一）", "evidence": ["L6"]}],
         "todos": [{"text": "修改网关超时配置", "owner": "发言人2", "due": "11月6日（周五）", "evidence": ["L4"]},
                   {"text": "组织一轮压测并出报告", "owner": "你", "due": "11月9日（周日）", "evidence": ["L5"]},
                   {"text": "同步市场部发布说明", "owner": "发言人1", "evidence": ["L6"]}]}
        """;

    /// Notes for the snapshot meeting, so the notes views have something to show.
    private static MeetingNotes Sample() => new()
    {
        Title = "新版本上线计划",
        Summary = "确认登录模块已修复、支付超时问题定位到网关配置；上线时间定在下周一，发布说明需市场部共同审阅。",
        Topics =
        [
            new NoteTopic { Start = 0, Title = "测试进度", Summary = "回顾各模块的修复情况。", Points = ["登录模块已修复并完成回归", "支付模块超时问题已定位"] },
            new NoteTopic { Start = 33, Title = "上线安排", Summary = "确定时间与分工。", Points = ["周三前改完网关配置", "周四再测一轮", "下周一上线"] },
        ],
        Conclusions = [new NoteItem { Text = "上线时间定在下周一", Support = 2 }],
        Todos =
        [
            new NoteItem { Text = "联系市场部审阅发布说明", Owner = "发言人 1", Support = 1 },
            new NoteItem { Text = "整理测试报告发到群里", Owner = "发言人 2", Support = 1 },
        ],
        Terms = [new NoteTerm { Name = "网关", Note = "支付请求的入口服务" }],
        Covered = 16,
        UpdatedAt = DateTime.UtcNow,
        Final = true,
    };
}
