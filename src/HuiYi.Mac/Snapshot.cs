using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace HuiYi.Mac;

/// `HuiYi --snapshot <folder>`: renders every window off screen to PNG and quits, for checking the
/// interface without a desktop, permissions or a meeting (the Windows app's Snapshot.cs). Works on a
/// copy of the meetings: it must never touch the user's records. `--demo` uses made-up meetings.
public static class Snapshot
{
    /// The headless session builds the app from here: rendered with Skia, as on screen.
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>()
        .UseSkia()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });

    public static int Run(string folder, string[] args)
    {
        Directory.CreateDirectory(folder);
        var copy = Path.Combine(Path.GetTempPath(), "HuiYi-snapshot");
        if (Directory.Exists(copy)) Directory.Delete(copy, true);
        // --demo: made-up meetings (for the README's screenshots) instead of a copy of the real ones.
        if (args.Contains("--demo")) HuiYi.App.Demo.Write(Path.Combine(copy, "Sessions"));
        else CopyFolder(Path.Combine(Paths.Roaming, "Sessions"), Path.Combine(copy, "Sessions"));
        foreach (var file in new[] { "settings.json", "templates.json", "glossary.json" })
        {
            var from = Path.Combine(Paths.Roaming, file);
            if (File.Exists(from)) File.Copy(from, Path.Combine(copy, file), true);
        }
        Paths.Roaming = copy;

        using var session = HeadlessUnitTestSession.StartNew(typeof(Snapshot), AvaloniaTestIsolationLevel.PerTest);
        var count = session.Dispatch(() =>
        {
            var model = new MacAppModel(preview: true);
            // HUIYI_SNAPSHOT_READING_SCALE=1.5 / HUIYI_SNAPSHOT_SUBTITLE_SIZE=48: render at another text size (as on Windows).
            if (double.TryParse(Environment.GetEnvironmentVariable("HUIYI_SNAPSHOT_READING_SCALE"), System.Globalization.CultureInfo.InvariantCulture, out var reading)) ReadingScale.Factor = reading;
            if (double.TryParse(Environment.GetEnvironmentVariable("HUIYI_SNAPSHOT_SUBTITLE_SIZE"), System.Globalization.CultureInfo.InvariantCulture, out var subtitleSize)) model.Settings.SubtitleFontSize = subtitleSize;
            if (Array.IndexOf(args, "--ui-language") is var i and >= 0 && i + 1 < args.Length) Localization.L.SetLanguage(args[i + 1]);
            // --theme dark|light: render in that theme (default: light).
            if (Array.IndexOf(args, "--theme") is var t and >= 0 && t + 1 < args.Length && args[t + 1] == "dark")
            {
                Avalonia.Application.Current!.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Dark;
                Palette.ApplyTheme(true);
            }
            var shots = 0;
            void Shot(Window w, string name)
            {
                w.Show();
                Dispatcher.UIThread.RunJobs();
                using var frame = w.CaptureRenderedFrame();
                frame?.Save(Path.Combine(folder, name + ".png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
                Console.WriteLine($"snapshot: {name}.png");
                w.Close();
                shots++;
            }

            var panel = new LivePanel(model);
            panel.ShowReady(show: false);
            Shot(panel, "panel-ready");

            var last = model.Store.All.FirstOrDefault(s => s.Lines.Count > 0);
            if (last != null)
            {
                foreach (var notes in new[] { false, true })
                {
                    var p = new LivePanel(model);
                    p.Preview(last.Id, notes);
                    Shot(p, notes ? "panel-notes" : "panel-lines");
                }
            }

            var subtitles = new SubtitleWindow(model);
            Shot(subtitles, "subtitles");
            // A sentence on screen, at the chosen size (HUIYI_SNAPSHOT_SUBTITLE_SIZE).
            var live = new SubtitleWindow(model);
            live.Show();
            live.Show(new MeetingController.Subtitle("我们先过一下登录模块，回归测试昨天全部通过了。",
                "Let's start with the login module: the regression tests all passed yesterday.", false));
            Shot(live, "subtitles-live");

            // The meeting records, on the meeting with the most to show.
            var full = model.Store.All.OrderByDescending(s => (s.Notes is { IsEmpty: false } ? 1000 : 0) + s.Lines.Count).FirstOrDefault();
            foreach (var (tab, shot) in new[] { (RecordsTab.Notes, "main-notes"), (RecordsTab.Cleaned, "main-cleaned"), (RecordsTab.Lines, "main-lines") })
            {
                var records = new RecordsWindow(model);
                if (full != null) records.ShowSession(full.Id, tab);
                Shot(records, shot);
            }
            var searched = new RecordsWindow(model);
            searched.SearchFor("网关");
            Dispatcher.UIThread.RunJobs();
            Shot(searched, "main-search");
            Shot(TermFixWindow.ForSnapshot("网管", 2), "term-fix");
            Shot(LineEditWindow.ForSnapshot("发言人 1", "14:05", "超时的问题定位到了，是网关的配置不对。", "We found the timeout: the gateway was misconfigured."), "line-edit");
            Shot(SpeakerNameWindow.ForSnapshot(2, "Daniel"), "speaker-name");
            Shot(GroupNameWindow.ForSnapshot(model.Store), "group-name");
            Shot(Dialog.ForSnapshot("删除「11月4日 支付项目周会」？", "逐字稿和纪要会一起删掉，删除后无法恢复。", "删除", true), "dialog-delete");
            Shot(Dialog.EndMeeting(() => { }, compact: true), "end-meeting-popover");
            if (full != null)
            {
                Shot(InsertLinesWindow.ForSnapshot(full), "insert-lines");
                var two = model.Store.All.Take(2).Select(s => s.Id).ToList();
                if (two.Count == 2) Shot(MergeSessionsWindow.ForSnapshot(model.Store.ComputeMergePreview(two)), "merge");
                Shot(new SpeakersWindow(model, full.Id), "speakers");
                Shot(new AskMeetingWindow(model, full.Id), "ask");
            }
            Shot(new TodoCenterWindow(model, _ => { }), "todos");
            Shot(new TemplateWindow(model), "templates");
            var mine = new TemplateWindow(model);
            mine.CopyForSnapshot();
            Shot(mine, "templates-mine");
            Shot(new GlossaryWindow(model), "glossary");
            Shot(GroupScopeWindow.ForSnapshot("支付项目", model.Templates, ["weekly"]), "glossary-scope");
            Shot(new GlossaryCandidatesWindow(model), "glossary-candidates");
            if (full != null) Shot(new ScratchpadWindow(full, _ => { }), "scratchpad");
            foreach (var (tab, name) in new[] { (SettingsWindow.Subtitles, "subtitles"), (SettingsWindow.AiServices, "ai"), (SettingsWindow.Interpreting, "interpreting"), (SettingsWindow.Meetings, "meetings"), (SettingsWindow.Sync, "sync"), (SettingsWindow.General, "general") })
            {
                var settings = new SettingsWindow(model) { Height = 1500 };
                settings.ShowPage(tab);
                Shot(settings, "settings-" + name);
            }
            // 同声传译 with 我的声音 open, and the live panel's 同传 strip (in memory only: a copied settings file).
            var speakWas = (model.Settings.SpeakEnabled, model.Settings.VoiceClone.Enabled);
            model.Settings.SpeakEnabled = true;
            model.Settings.VoiceClone.Enabled = true;
            var clone = new SettingsWindow(model) { Height = 1700 };
            clone.ShowPage(SettingsWindow.Interpreting);
            Shot(clone, "settings-interpreting-clone");
            if (last != null)
            {
                var p = new LivePanel(model);
                p.Preview(last.Id, false);
                Shot(p, "panel-speak");
                // While it speaks: the typed-text box is disabled and must still be readable.
                var speaking = new LivePanel(model);
                speaking.Preview(last.Id, false);
                speaking.Show();
                speaking.FindControl<TextBox>("SpeakInput")!.IsEnabled = false;
                Shot(speaking, "panel-speak-disabled");
            }
            (model.Settings.SpeakEnabled, model.Settings.VoiceClone.Enabled) = speakWas;
            Shot(MeetingPromptWindow.ForSnapshot(model), "meeting-prompt");
            Shot(new MediaImportWindow(model), "media-import");
            Shot(UpdateWindow.ForSnapshot(model, App.Updates, "0.6.19",
                ["Mac 版支持自动更新：发现新版本时先问你，点「立即更新」才下载", "开会检测、导入音视频和会中截图"]), "update");
            Shot(KeywordsWindow.ForSnapshot(SpeakerNameGuess.DefaultKeywords.ToList()), "keywords");
            Shot(new PairingWindow(model), "pairing");
            Shot(new VoiceLibraryWindow(model), "voice-library");

            for (var step = 0; step < 5; step++)
            {
                var setup = new SetupWindow(model);
                setup.ShowStep(step);
                Shot(setup, $"setup-{step + 1}");
            }
            ContributedFeatureShots(model, full, Shot);
            return shots;
        }, CancellationToken.None).GetAwaiter().GetResult();
        return count > 0 ? 0 : 1;
    }

    /// The voice rename, recording copies, batch organising and translation source pieces (the Windows
    /// app's contributed features), each as it would open. Last: they add voices and AI services.
    private static void ContributedFeatureShots(MacAppModel model, Session? full, Action<Window, string> shot)
    {
        // 声纹库 with voices in it, the rename dialog and the merge question.
        if (model.Voices.Profiles.Count == 0)
        {
            model.Voices.Enroll("Daniel", [1f, 0f, 0f, 0f]);
            model.Voices.Enroll("李娜", [0f, 1f, 0f, 0f]);
        }
        shot(new VoiceLibraryWindow(model), "voice-library-rename");
        shot(VoiceRenameWindow.ForSnapshot(model.Voices, model.Voices.Profiles[0]), "voice-rename");
        shot(VoiceRenameWindow.MergeConfirmationForSnapshot(), "voice-merge-confirmation");

        if (full != null)
        {
            // A recording to save: the export menu's 另存录音… and the three-way delete.
            var folder = model.Store.SessionFolder(full.Id);
            var created = AudioArchive.FindAudioFile(folder) == null ? Path.Combine(folder, "audio.wav") : null;
            if (created != null)
            {
                using var wav = new HuiYi.Audio.Pcm16WavWriter(created);
                wav.Write(new float[16_000]);
            }
            var records = new RecordsWindow(model);
            records.ShowSession(full.Id, notes: false);
            if (records.ExportMenuForSnapshot() is { } export) shot(MenuWindow(export.Items), "export-recording");
            records.Close();
            var count = AudioArchive.FindAudioFiles(folder).Count();
            shot(MeetingDeletionDialog.ForSnapshot(Localization.L.F("删除「{0}」？", full.DisplayTitle),
                Localization.L.F("逐字稿和纪要会被删除。这场会议有 {0} 个本地录音文件，可以先另存，或连同会议一起删除。", count)), "delete-with-recording");
        }

        // ⌘-click two meetings (the one open joins them), through the real pointer handling.
        var list = new RecordsWindow(model);
        if (full != null) list.ShowSession(full.Id, notes: false);
        list.Show();
        Dispatcher.UIThread.RunJobs();
        var rows = list.GetVisualDescendants().OfType<TreeViewItem>()
            .Where(i => i.DataContext is SessionRow r && r.Id != full?.Id && r.Id != model.Store.LiveId).Take(2).ToList();
        foreach (var item in rows)
        {
            if (item.TranslatePoint(new Point(80, 12), list) is not { } at) continue;
            list.MouseDown(at, MouseButton.Left, RawInputModifiers.Meta);
            list.MouseUp(at, MouseButton.Left, RawInputModifiers.Meta);
        }
        Dispatcher.UIThread.RunJobs();
        if (rows.Count > 0 && rows[0].DataContext is SessionRow first)
        {
            var (menu, picked) = list.TreeMenuForSnapshot(first);
            Console.WriteLine($"snapshot: {picked.Count} meetings picked");
            shot(list, "records-multiselect");
            if (menu != null)
            {
                var move = menu.Items.OfType<MenuItem>().FirstOrDefault(m => m.Items.Count > 0);
                var moveItems = move?.Items.Cast<object?>().ToList() ?? [];
                move?.Items.Clear();
                shot(MenuWindow(menu.Items), "records-batch-menu");
                if (moveItems.Count > 0) shot(MenuWindow(moveItems), "records-batch-move");
            }
        }
        else list.Close();

        // 翻译源 with two AI services, one picked; then that one deleted.
        if (model.Settings.Providers.Count == 0)
            foreach (var preset in new[] { "deepseek", "ucloud" }) model.Settings.Providers.Add(ProviderPreset.Find(preset).Create());
        var chosen = model.Settings.Providers[^1];
        model.Settings.MachineTranslator = MachineTranslators.AiSource(chosen.Id);
        var settings = new SettingsWindow(model) { Height = 1250 };
        settings.ShowPage(SettingsWindow.Subtitles);
        settings.Show();
        Dispatcher.UIThread.RunJobs();
        if (settings.MachineForSnapshot.Box is { } box)
        {
            Console.WriteLine($"snapshot: translation sources {string.Join(" | ", box.Items.Cast<object>())}; picked {box.SelectedItem}");
            var sources = new StackPanel { Margin = new Thickness(8) };
            foreach (var choice in box.Items) sources.Children.Add(new TextBlock { Text = choice?.ToString(), FontSize = 13, Margin = new Thickness(10, 5) });
            shot(Plain(sources), "settings-translation-source-list");
        }
        shot(settings, "settings-translation-source");
        var detail = Localization.L.T("这个 AI 服务和它的 API key 会一起删除。") + Environment.NewLine + Environment.NewLine
            + Localization.L.T("删除后，翻译源将切换为自动。");
        shot(Dialog.ForSnapshot(Localization.L.F("删除「{0}」？", chosen.Name), detail, Localization.L.T("删除"), true), "dialog-delete-ai-source");
        model.Settings.Providers.Remove(chosen);
        model.TranslationSourceWasRemoved = model.Settings.ResetMissingTranslationService();
        var fallback = new SettingsWindow(model) { Height = 1250 };
        fallback.ShowPage(SettingsWindow.Subtitles);
        fallback.Show();
        Dispatcher.UIThread.RunJobs();
        Console.WriteLine($"snapshot: source after delete {model.Settings.MachineTranslator}, note shown {fallback.MachineForSnapshot.HintShown}");
        shot(fallback, "settings-translation-fallback");
    }

    /// A menu's items laid out in a plain window: a popup isn't part of a window's rendered frame.
    private static Window MenuWindow(IEnumerable<object?> items)
    {
        var all = items.ToList();
        var panel = new StackPanel { Width = 260, Margin = new Thickness(4) };
        foreach (var item in all)
        {
            if (item is not Control control) continue;
            if (control.Parent is ItemsControl owner) owner.Items.Remove(control);
            panel.Children.Add(control);
        }
        return Plain(panel);
    }

    private static Window Plain(Control content) => new()
    {
        SizeToContent = SizeToContent.WidthAndHeight, Background = Palette.Surface,
        Content = new Border { Padding = new Thickness(6), Child = content },
    };

    /// `HuiYi --export-iconset <folder.iconset>`: the mark at every size an .icns holds, for iconutil
    /// (scripts/mac-app.sh builds the app icon from it).
    public static int ExportIconset(string folder)
    {
        Directory.CreateDirectory(folder);
        using var session = HeadlessUnitTestSession.StartNew(typeof(Snapshot), AvaloniaTestIsolationLevel.PerTest);
        session.Dispatch(() =>
        {
            foreach (var size in new[] { 16, 32, 128, 256, 512 })
            {
                using (var one = Icons.Mark(size, false)) one.Save(Path.Combine(folder, $"icon_{size}x{size}.png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
                using var two = Icons.Mark(size * 2, false);
                two.Save(Path.Combine(folder, $"icon_{size}x{size}@2x.png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
            }
        }, CancellationToken.None).GetAwaiter().GetResult();
        return 0;
    }

    private static void CopyFolder(string from, string to)
    {
        if (!Directory.Exists(from)) return;
        foreach (var dir in Directory.EnumerateDirectories(from, "*", SearchOption.AllDirectories))
            Directory.CreateDirectory(dir.Replace(from, to));
        Directory.CreateDirectory(to);
        foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
            File.Copy(file, file.Replace(from, to), true);
    }
}
