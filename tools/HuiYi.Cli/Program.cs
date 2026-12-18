using System.Diagnostics;
using System.Text;
using HuiYi;
using HuiYi.Audio;
using HuiYi.Speak;
using HuiYi.Speech;
using NAudio.Wave;

// Developer checks for the engines, without the UI:
//   huiyi-cli models                       download / verify the models
//   huiyi-cli transcribe <audio>           one decode of a whole file
//   huiyi-cli listen <audio> [target]      the live pipeline on a file (fast), with translation
//   huiyi-cli loopback <audio> [target]    play the file on the speakers and listen to the PC (real path)
//   huiyi-cli translate <text> <src> <dst>
//   huiyi-cli voices                       Windows voices and the virtual cable
//   huiyi-cli say <text> <lang>            speak with a Windows voice on the speakers
//   huiyi-cli micusers                     meeting apps using a mic now
Console.OutputEncoding = Encoding.UTF8;
Log.Echo = l => Console.Error.WriteLine("  · " + l);
// HUIYI_DATA=<dir>: settings and keys from there instead of the app's own (models stay shared), e.g.
// to point the AI service at a test server.
if (Environment.GetEnvironmentVariable("HUIYI_DATA") is { Length: > 0 } dataDir) Paths.Roaming = dataDir;
WindowsPlatform.EnsureRegistered();
var cmd = args.FirstOrDefault() ?? "help";
var models = new ModelStore();
var asrModel = AsrModels.Parse(Environment.GetEnvironmentVariable("HUIYI_ASR"));
var asrLang = Environment.GetEnvironmentVariable("HUIYI_ASR_LANG");
var asrThreads = int.TryParse(Environment.GetEnvironmentVariable("HUIYI_THREADS"), out var thr) && thr > 0 ? thr : 4;
TimeSpan? partialEvery = int.TryParse(Environment.GetEnvironmentVariable("HUIYI_PARTIAL_MS"), out var pms)
    ? TimeSpan.FromMilliseconds(Math.Max(0, pms))
    : null;
string[] sys = Windows.System.UserProfile.GlobalizationPreferences.Languages.ToArray();

switch (cmd)
{
    case "models":
    {
        var last = -1;
        await models.Download(asrModel, new Progress<(long Done, long Total)>(p =>
        {
            var pct = (int)(p.Done * 100 / Math.Max(1, p.Total));
            if (pct != last) { last = pct; Console.Write($"\r[{AsrModels.IdOf(asrModel)}] {pct}%"); }
        }), CancellationToken.None);
        Console.WriteLine($"\n[{AsrModels.IdOf(asrModel)}] ready: {models.IsReady(asrModel)}");
        break;
    }
    case "transcribe":
    {
        using var rec = new Recognizer(models, threads: asrThreads, model: asrModel, language: asrLang) { Fix = GlossaryFix() };
        var samples = ReadAll(args[1]);
        var w = Stopwatch.StartNew();
        var r = rec.Recognize(samples);
        Console.WriteLine($"[{AsrModels.IdOf(asrModel)}:{r.Lang}] {r.Text}");
        Console.WriteLine($"{samples.Length / 16000.0:F1} s audio decoded in {w.ElapsedMilliseconds} ms (RTF {w.Elapsed.TotalSeconds / Math.Max(0.01, samples.Length / 16000.0):F2})");
        break;
    }
    case "listen":
    case "loopback":
    case "mic":
    case "both":
    {
        var target = args.Length > 2 ? args[2] : "auto";
        // HUIYI_SUBS=1: translation on with the app's AI service, the file played at its own pace, and
        // every subtitle the floating window would show printed with its time — for judging how the
        // subtitle reads while the AI's translations come in late.
        var subs = Environment.GetEnvironmentVariable("HUIYI_SUBS") == "1";
        // HUIYI_MACHINE=<engine id> or "ai": the translator for the line being said, as 翻译源 picks it.
        var settings = new AppSettings
        {
            Target = target, TranslationOn = subs,
            MachineTranslator = Environment.GetEnvironmentVariable("HUIYI_MACHINE") is { Length: > 0 } dm ? dm : MachineTranslators.Auto,
        };
        var tmp = Path.Combine(Path.GetTempPath(), "huiyi-cli-sessions");
        var store = new SessionStore(tmp);
        var ai = subs ? AppAi() : new AiClient();
        var translator = new TranslationService(ai) { Machine = () => settings.MachineTranslator };
        var notes = new NotesEngine(ai, store);
        using var rec = new Recognizer(models, model: asrModel, language: asrLang) { Fix = GlossaryFix() };
        var listen = new ListenEngine(rec, models, partialEvery: partialEvery);
        using var prints = new Voiceprints(models);
        var tagger = new SpeakerTagger(() => prints);
        // As the app does; HUIYI_TURNS=0 leaves long stretches whole, for comparing.
        if (Environment.GetEnvironmentVariable("HUIYI_TURNS") != "0")
            listen.Turns = (s, heard) => new TurnFinder(prints.Embed, tagger.Nearest).Points(s, heard.SentenceEnds());
        var meeting = new MeetingController(settings, store, translator, notes, listen, () => sys, tagger);
        // HUIYI_AICHECK=1 (with HUIYI_GLOSSARY): the glossary's AI check on each line, as the app does
        // when 疑似认错时让 AI 核对 is on, with the app's AI service.
        var aiChecks = 0;
        var aiPending = 0;
        if (Environment.GetEnvironmentVariable("HUIYI_AICHECK") == "1" && GlossaryFile() is { } checkGlossary)
        {
            var checkAi = AppAi();
            meeting.CheckLine = async (_, text) =>
            {
                var suspects = checkGlossary.Suspects(text, null);
                if (suspects.Count == 0) return null;
                Interlocked.Increment(ref aiChecks);
                Interlocked.Increment(ref aiPending);
                try {
                var reply = await checkAi.Chat(GlossaryAiCheck.Prompt(text, suspects, checkGlossary.ActiveTerms(null)), "Judge each word.",
                    AiClient.Priority.Notes, json: true, temperature: 0);
                var fixes = GlossaryAiCheck.Corrections(reply, suspects);
                Console.WriteLine($"  [AI 核对] {string.Join(", ", suspects.Select(s => s.Heard + "→" + s.Term))} → {(fixes == null ? "不改" : string.Join(", ", fixes.Select(f => f.From + "→" + f.To)))}");
                return fixes;
                } finally { Interlocked.Decrement(ref aiPending); }
            };
        }
        var w = Stopwatch.StartNew();
        string lastPartial = "";
        string lastShown = "";
        // HUIYI_PANEL=1 (with HUIYI_SUBS): what the live panel shows, as JSON lines — each line's text
        // and translation as listed, and the 正在说 box — for finding words on screen replaced by others.
        var panel = Environment.GetEnvironmentVariable("HUIYI_PANEL") == "1";
        string lastPanel = "";
        MeetingController.Subtitle? lastSub = null;
        void Panel()
        {
            if (meeting.SessionId is not { } sid || store.Snapshot(sid) is not { } snap) return;
            var view = new
            {
                t = Math.Round(w.Elapsed.TotalSeconds, 1),
                lines = snap.Lines.TakeLast(4).Select(l => new { id = l.Id, src = l.Src, dst = meeting.Shown(l.Id) ?? l.Dst ?? "" }),
                live = new { src = lastSub?.Partial ?? "", dst = lastSub?.PartialTranslation ?? "" },
            };
            var json = System.Text.Json.JsonSerializer.Serialize(view, new System.Text.Json.JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
            var key = json[(json.IndexOf(',') + 1)..];
            if (key == lastPanel) return;
            lastPanel = key;
            Console.WriteLine(json);
        }
        if (panel) meeting.LineChanged += _ => { lock (store) Panel(); };
        meeting.SubtitleChanged += s =>
        {
            if (panel)
            {
                lastSub = s;
                lock (store) Panel();
                return;
            }
            if (subs)
            {
                // The floating window's two lines, then (|) what the live panel's 正在说 shows.
                var shown = $"{(s.Live ? "~" : " ")} {s.Translation}\n           {s.Source}\n         | {s.Partial} || {s.PartialTranslation}";
                if (shown == lastShown) return;
                lastShown = shown;
                Console.WriteLine($"{w.Elapsed.TotalSeconds,6:F1}s {shown}");
                return;
            }
            if (s.Live && s.Source != lastPartial)
            {
                lastPartial = s.Source;
                Console.WriteLine($"{w.Elapsed.TotalSeconds,6:F1}s  ~ {Tail(s.Source)}  ⇒ {Tail(s.Translation)}");
            }
        };
        var done = new TaskCompletionSource();
        meeting.Error += e =>
        {
            Console.WriteLine("ERROR " + e);
            done.TrySetResult();
        };
        IAudioSource source;
        WaveOutEvent? player = null;
        if (cmd == "listen" && Environment.GetEnvironmentVariable("HUIYI_MICFILE") is { Length: > 0 } micFile)
        {
            // HUIYI_MICFILE=<audio>: the microphone channel from a file too (e.g. the PC's audio as a
            // microphone hears it from the speakers), both at their own pace, nothing played aloud.
            var pcFile = new FileSource(args[1], realTime: true);
            pcFile.Finished += () => Task.Delay(2500).ContinueWith(_ => done.TrySetResult());
            source = new BothEnds(pcFile, new FileSource(micFile, realTime: true));
        }
        else if (cmd == "listen")
        {
            var fs = new FileSource(args[1], realTime: subs);
            fs.Finished += () => done.TrySetResult();
            source = fs;
        }
        else if (cmd == "both")
        {
            // both <pc-audio> <mic-audio>: the app's real source, the PC and a microphone mixed. The
            // first file plays on the speakers (the other side), then the second goes into the
            // virtual cable, heard as a microphone (me), each starting while the other still plays.
            var cableIn = VirtualCable.Input() ?? throw new InvalidOperationException("VB-CABLE is not installed");
            source = new BothEnds(new SteadySource(new LoopbackSource()), new MicSource(VirtualCable.Output()!.ID));
            var speaker = new WaveOutEvent();
            speaker.Init(new MediaFoundationReader(args[1]));
            var mine = new NAudio.Wave.WasapiOut(cableIn, NAudio.CoreAudioApi.AudioClientShareMode.Shared, true, 100);
            var mineReader = new MediaFoundationReader(args[2]);
            mine.Init(mineReader);
            var left = 2;
            void Ended() { if (Interlocked.Decrement(ref left) == 0) Task.Delay(2500).ContinueWith(_ => done.TrySetResult()); }
            speaker.PlaybackStopped += (_, _) => Ended();
            mine.PlaybackStopped += (_, _) => Ended();
            meeting.Start(source);
            speaker.Play();
            // Mine starts 3 s before the speaker's file ends: a reply that overlaps a little.
            // HUIYI_BOTH_AT=<seconds>: start mine that far into the speaker's file instead — talking
            // over a video that keeps playing.
            var pcLength = new MediaFoundationReader(args[1]).TotalTime;
            await Task.Delay(double.TryParse(Environment.GetEnvironmentVariable("HUIYI_BOTH_AT"), out var at)
                ? TimeSpan.FromSeconds(at) : pcLength - TimeSpan.FromSeconds(3));
            mine.Play();
            await done.Task;
            speaker.Dispose();
            mine.Dispose();
            source = null!;
        }
        else if (cmd == "mic")
        {
            // The microphone path without a microphone: the file goes into CABLE Input and is
            // heard on CABLE Output, a capture device like any USB conference mic.
            var cableIn = VirtualCable.Input() ?? throw new InvalidOperationException("VB-CABLE is not installed");
            var cableOut = VirtualCable.Output()!;
            source = new MicSource(cableOut.ID);
            var wasapi = new NAudio.Wave.WasapiOut(cableIn, NAudio.CoreAudioApi.AudioClientShareMode.Shared, true, 100);
            wasapi.Init(new MediaFoundationReader(args[1]));
            wasapi.PlaybackStopped += (_, _) => Task.Delay(2500).ContinueWith(_ => done.TrySetResult());
            meeting.Start(source);
            wasapi.Play();
            await done.Task;
            wasapi.Dispose();
            source = null!;
        }
        else
        {
            source = new LoopbackSource();
            var reader = new MediaFoundationReader(args[1]);
            player = new WaveOutEvent();
            player.Init(reader);
            player.PlaybackStopped += (_, _) => Task.Delay(2500).ContinueWith(_ => done.TrySetResult());
        }
        if (source != null)
        {
            meeting.Start(source);
            player?.Play();
            await done.Task;
        }
        // Read faster than real time, the decoder is still behind: wait until it stops moving.
        double fed;
        do
        {
            fed = listen.FedSeconds;
            await Task.Delay(1500);
        } while (cmd == "listen" && listen.FedSeconds > fed);
        var id = meeting.SessionId!;
        // Let the last translations land.
        await Task.Delay(3000);
        // And the AI checks still out.
        for (var i = 0; i < 120 && Volatile.Read(ref aiPending) > 0; i++) await Task.Delay(500);
        Console.WriteLine("\n=== lines ===");
        var snap = store.Snapshot(id)!;
        var numbers = SpeakerLabels.Numbers(snap.Lines);
        var names = SpeakerLabels.Names(snap);
        foreach (var l in snap.Lines)
            Console.WriteLine($"{TranscriptExport.Clock(l.T)} {SpeakerLabels.Who(l, numbers, names),-6} (voice {l.Voice?.ToString() ?? "-"}) {l.Src}"
                              + (l.Fixes is { Count: > 0 } f ? "   [词库: " + string.Join(", ", f.Select(x => $"{x.From}→{x.To}")) + "]" : "")
                              + (l.Dst != null ? $"\n          {l.Dst}" : "")
                              + (meeting.Shown(l.Id) is { } shownNow && shownNow != l.Dst ? $"\n   panel: {shownNow}" : ""));
        Console.WriteLine($"speakers on show: {SpeakerLabels.ShownCount(snap.Lines)}");
        if (aiChecks > 0) Console.WriteLine($"AI checks: {aiChecks}");
        // HUIYI_DUMP=<file.json>: every line of the other side with its times, live voice and voiceprint,
        // for trying ways to group a whole meeting's voices offline.
        if (Environment.GetEnvironmentVariable("HUIYI_DUMP") is { Length: > 0 } dumpPath && cmd == "listen")
        {
            var whole = ReadAll(args[1]);
            var rows = new System.Text.Json.Nodes.JsonArray();
            foreach (var l in snap.Lines.Where(l => l.Speaker == "them" && l.End is { } e && e > l.T))
            {
                var a = Math.Clamp((int)(l.T * 16000), 0, whole.Length);
                var b = Math.Clamp((int)(l.End!.Value * 16000), a, whole.Length);
                var emb = prints.Embed(whole[a..b]);
                rows.Add(new System.Text.Json.Nodes.JsonObject
                {
                    ["t"] = l.T, ["end"] = l.End, ["voice"] = l.Voice, ["src"] = l.Src,
                    ["substantive"] = SpeakerLabels.Substantive(l.Src),
                    ["emb"] = emb == null ? null : new System.Text.Json.Nodes.JsonArray(emb.Select(x => (System.Text.Json.Nodes.JsonNode?)x).ToArray()),
                });
            }
            File.WriteAllText(dumpPath, rows.ToJsonString());
            Console.WriteLine($"dumped {rows.Count} lines to {dumpPath}");
        }
        // HUIYI_REDO=1: the after-meeting check over the whole file, line by line beside the live voice.
        if (Environment.GetEnvironmentVariable("HUIYI_REDO") == "1" && cmd == "listen")
        {
            var whole = ReadAll(args[1]);
            var rw = Stopwatch.StartNew();
            var plan = MeetingRedo.Run(whole, snap.Lines, prints.Embed, rec.Recognize);
            Console.WriteLine($"\n=== after the meeting ({rw.Elapsed.TotalSeconds:F0} s for {whole.Length / 16000.0:F0} s of audio): {plan.Relabelled} lines relabelled, {plan.Split} split ===");
            foreach (var l in snap.Lines)
            {
                if (!plan.Lines.TryGetValue(l.Id, out var ps)) continue;
                Console.WriteLine($"{TranscriptExport.Clock(l.T)} live {l.Voice?.ToString() ?? "-"}  {l.Src}");
                foreach (var p in ps) Console.WriteLine($"        -> {p.Voice?.ToString() ?? "-"}  {p.Text}");
            }
            // The transcript as the check leaves it, as the app applies it.
            var after = snap.Lines.SelectMany(l => plan.Lines.TryGetValue(l.Id, out var ps)
                ? ps.Select((p, k) => new TranscriptLine { Id = l.Id + "." + k, T = p.Start, End = p.End, Speaker = l.Speaker, Src = p.Text, SrcLang = p.Lang, Voice = p.Voice })
                : [l]).ToList();
            Console.WriteLine($"speakers on show after the check: {SpeakerLabels.ShownCount(after)}");
            if (Environment.GetEnvironmentVariable("HUIYI_REDO_DUMP") is { Length: > 0 } redoDump)
                File.WriteAllText(redoDump, new System.Text.Json.Nodes.JsonArray(after.Where(l => l.Speaker == "them" && l.End is { } e && e > l.T)
                    .Select(l => (System.Text.Json.Nodes.JsonNode?)new System.Text.Json.Nodes.JsonObject
                    {
                        ["t"] = l.T, ["end"] = l.End, ["voice"] = l.Voice, ["src"] = l.Src, ["substantive"] = SpeakerLabels.Substantive(l.Src),
                    }).ToArray()).ToJsonString());
        }
        meeting.Stop();
        player?.Dispose();
        try { Directory.Delete(tmp, true); } catch { }
        break;
    }
    case "redo":
    {
        // huiyi-cli redo <audio>: a meeting over the file the way the app runs one, recording kept,
        // then the after-meeting check applied to the record; prints the lines before and after.
        var settings = new AppSettings { Target = "zh-CN", TranslationOn = false };
        var store = new SessionStore(Path.Combine(Path.GetTempPath(), "huiyi-cli-redo"));
        Paths.Local = Path.Combine(Path.GetTempPath(), "huiyi-cli-redo-local");
        var ai = new AiClient();
        var notes = new NotesEngine(ai, store);
        using var rec = new Recognizer(models);
        var listen = new ListenEngine(rec, models);
        using var prints = new Voiceprints(models);
        var tagger = new SpeakerTagger(() => prints);
        listen.Turns = (s, heard) => new TurnFinder(prints.Embed, tagger.Nearest).Points(s, heard.SentenceEnds());
        var meeting = new MeetingController(settings, store, new TranslationService(ai), notes, listen, () => sys, tagger)
        {
            Redo = (slice, lines, step) => MeetingRedo.Run(slice, lines, prints.Embed, rec.Recognize, step),
        };
        var redone = new TaskCompletionSource<(int, int)>();
        meeting.Redone += (_, r, s) => redone.TrySetResult((r, s));
        var fs = new FileSource(args[1], realTime: false);
        var finished = new TaskCompletionSource();
        fs.Finished += () => finished.TrySetResult();
        meeting.Start(fs);
        var id = meeting.SessionId!;
        await finished.Task;
        double fed;
        do { fed = listen.FedSeconds; await Task.Delay(1500); } while (listen.FedSeconds > fed);
        void Print(string title)
        {
            var snap = store.Snapshot(id)!;
            Console.WriteLine($"\n=== {title}: {snap.Lines.Count} lines ===");
            foreach (var l in snap.Lines) Console.WriteLine($"{TranscriptExport.Clock(l.T)} voice {l.Voice?.ToString() ?? "-",-2} {l.Src}");
        }
        Print("live");
        var recording = Path.Combine(Paths.Recordings, id + ".wav");
        Console.WriteLine($"recording kept: {File.Exists(recording)} ({(File.Exists(recording) ? new FileInfo(recording).Length / 1024 : 0)} KB)");
        var w = Stopwatch.StartNew();
        meeting.Stop();
        var done = await Task.WhenAny(redone.Task, Task.Delay(TimeSpan.FromMinutes(10)));
        if (done != redone.Task) Console.WriteLine("\n(no change from the after-meeting check)");
        else Console.WriteLine($"\nafter-meeting check: {redone.Task.Result.Item1} relabelled, {redone.Task.Result.Item2} split, {w.Elapsed.TotalSeconds:F0} s");
        var me = Process.GetCurrentProcess();
        Console.WriteLine($"peak working set {me.PeakWorkingSet64 / 1048576} MB, peak private {me.PeakPagedMemorySize64 / 1048576} MB");
        await Task.Delay(500);
        Print("after the meeting");
        Console.WriteLine($"recording deleted: {!File.Exists(recording)}");
        break;
    }
    case "translate":
    {
        // translate <text> <source> <target>: the app's AI service (a free translator when
        // HUIYI_KIND=draft or no service; HUIYI_MACHINE=<engine id> picks it, else auto);
        // HUIYI_GLOSSARY=<glossary.json> adds the glossary as the app does.
        var ai = AppAi();
        var machine = Environment.GetEnvironmentVariable("HUIYI_MACHINE") is { Length: > 0 } m ? m : MachineTranslators.Auto;
        var t = new TranslationService(ai) { Terms = GlossaryFile(), Machine = () => machine };
        var kind = Environment.GetEnvironmentVariable("HUIYI_KIND") == "draft" ? TranslationService.Kind.Draft : TranslationService.Kind.Sentence;
        var w = Stopwatch.StartNew();
        var result = await t.Translate(args[1], args[2], args[3], kind);
        Console.WriteLine($"[{(kind == TranslationService.Kind.Draft || !ai.Usable ? machine : ai.Describe)} {w.ElapsedMilliseconds} ms] "
                          + (result ?? "(null)"));
        break;
    }
    case "aicheck":
    {
        // aicheck <glossary.json> <line>: the glossary's AI check on one line, with the app's AI service.
        var g = new Glossary(args[1]);
        var ai = AppAi();
        var line = args[2];
        var suspects = g.Suspects(line, null);
        Console.WriteLine("suspects: " + (suspects.Count == 0 ? "(none: no AI call)" : string.Join(", ", suspects.Select(x => $"{x.Heard}→{x.Term}"))));
        if (suspects.Count == 0) break;
        var terms = g.ActiveTerms(null);
        var reply = await ai.Chat(GlossaryAiCheck.Prompt(line, suspects, terms), "Judge each word.", AiClient.Priority.Notes, json: true, temperature: 0);
        Console.WriteLine("AI said:  " + reply.Replace("\n", " "));
        var fixes = GlossaryAiCheck.Corrections(reply, suspects);
        Console.WriteLine("taken:    " + (fixes == null ? "(nothing)" : string.Join(", ", fixes.Select(f => $"{f.From}→{f.To}"))));
        break;
    }
    case "notes":
    {
        // notes <text file> [template]: one line of transcript per file line, notes written by the
        // app's AI service; HUIYI_GLOSSARY adds the glossary. Prints the notes' summary and terms.
        var tmp = Path.Combine(Path.GetTempPath(), "huiyi-cli-notes-" + Guid.NewGuid().ToString("N")[..6]);
        var store = new SessionStore(tmp);
        var ai = AppAi();
        var engine = new NotesEngine(ai, store) { Terms = GlossaryFile(), Language = () => "Simplified Chinese" };
        if (args.Length > 2) engine.Template = _ => NoteTemplates.Find(args[2], []);
        var s = store.Begin();
        var tt = 0.0;
        foreach (var text in File.ReadAllLines(args[1]).Where(l => l.Trim().Length > 0))
        {
            var line = new TranscriptLine { Id = Guid.NewGuid().ToString("N")[..12], T = tt, End = tt + 5, Src = text.Trim(), SrcLang = "zh-CN" };
            store.Mutate(s.Id, x => x.Lines.Add(line));
            tt += 6;
        }
        store.End();
        engine.Begin(s.Id);
        await engine.Update(s.Id, final: true);
        var n = store.Get(s.Id)?.Notes;
        Console.WriteLine($"[{ai.Describe}] status {engine.Status}");
        Console.WriteLine("summary: " + n?.Summary);
        foreach (var t in n?.Terms ?? []) Console.WriteLine($"term:    {t.Name}  {t.Note}  heard: {string.Join("|", t.Heard)}");
        Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(n, Json.Options));
        try { Directory.Delete(tmp, true); } catch { }
        break;
    }
    case "voices":
        foreach (var v in Voices.All) Console.WriteLine($"{v.Language,-8} {v.DisplayName}");
        Console.WriteLine($"VB-CABLE: {(VirtualCable.Installed ? "installed" : "not installed")}");
        Console.WriteLine($"system languages: {string.Join(", ", sys)} → mine {Languages.MyLanguage(sys)}");
        break;
    case "say":
    {
        var settings = new AppSettings();
        using var rec = new Recognizer(models);
        var speak = new SpeakEngine(settings, rec, new TranslationService(new AiClient()), () => null, () => sys);
        speak.Problem += p => Console.WriteLine("PROBLEM " + p);
        await speak.SayIntoRoom(args[1], args[2], intoRoom: false);
        break;
    }
    case "dialog":
    {
        // Two Windows voices taking turns, 0.8 s apart, like a meeting (speaker tests).
        var a = Voices.All.First(v => v.DisplayName.Contains("Huihui"));
        var b = Voices.All.First(v => v.DisplayName.Contains("Kangkang"));
        string[] script =
        [
            "大家好，我们今天主要讨论新版本的上线计划。", "好的，我先说一下测试这边的进度。",
            "目前还有几个问题没有解决，你那边怎么看？", "登录模块上周已经修好了，回归测试也跑完了。",
            "那支付模块呢，我记得还有一个超时的问题。", "超时的问题定位到了，是网关的配置不对。",
            "什么时候能改好？我们需要一个明确的时间。", "我估计周三之前可以改完，周四再测一轮。",
            "好，那上线时间就定在下周一，大家没意见吧。", "没意见，不过发布说明需要市场部一起看一下。",
            "这个我来联系市场部，今天下午就发给他们。", "好的，那我这边把测试报告整理好发到群里。",
            "还有其他问题吗？没有的话今天就到这里。", "没有了，谢谢大家，我们周四再同步一次进度。",
        ];
        using var writer = new WaveFileWriter(args[1], WaveFormat.CreateIeeeFloatWaveFormat(16000, 1));
        for (var i = 0; i < script.Length; i++)
        {
            using var synth = new Windows.Media.SpeechSynthesis.SpeechSynthesizer { Voice = i % 2 == 0 ? a : b };
            using var stream = await synth.SynthesizeTextToStreamAsync(script[i]);
            var bytes = new byte[stream.Size];
            using (var dr = new Windows.Storage.Streams.DataReader(stream.GetInputStreamAt(0)))
            {
                await dr.LoadAsync((uint)stream.Size);
                dr.ReadBytes(bytes);
            }
            using var wav = new WaveFileReader(new MemoryStream(bytes));
            var raw = new byte[wav.Length];
            var n = wav.Read(raw, 0, raw.Length);
            var mono = new Resampler(wav.WaveFormat.SampleRate).Process(wav.WaveFormat.ToMonoFloat(raw, n));
            writer.WriteSamples(mono, 0, mono.Length);
            var gap = new float[(int)(0.8 * 16000)];
            writer.WriteSamples(gap, 0, gap.Length);
        }
        Console.WriteLine($"{script.Length} lines, {writer.TotalTime.TotalSeconds:F0} s -> {args[1]}");
        break;
    }
    case "clip":
    {
        // clip <audio> <from-minute> <minutes> <out.wav>: a stretch as 16 kHz mono WAV, for tests.
        var all = ReadAll(args[1]);
        var from = (int)(double.Parse(args[2]) * 60 * 16000);
        var len = (int)(double.Parse(args[3]) * 60 * 16000);
        var part = all.Skip(from).Take(len).ToArray();
        using var w = new WaveFileWriter(args[4], WaveFormat.CreateIeeeFloatWaveFormat(16000, 1));
        w.WriteSamples(part, 0, part.Length);
        Console.WriteLine($"{part.Length / 16000.0:F0} s -> {args[4]}");
        break;
    }
    case "ai-models":
    {
        // ai-models <preset> [base url]: the chat models a platform offers (keys come from the app's own store).
        var p = ProviderPreset.Find(args[1]).Create();
        if (args.Length > 2) p.BaseUrl = args[2];
        try
        {
            var list = await AiClient.ListModels(p);
            Console.WriteLine($"{p.Name} ({p.BaseUrl}): {list.Count} chat models");
            Console.WriteLine(string.Join(", ", list.Take(40)));
        }
        catch (AiException e)
        {
            Console.WriteLine($"{p.Name} ({p.BaseUrl}): {e.Failure} (a key is needed to list models)");
        }
        break;
    }
    case "speakers":
        SpeakerEval.Run(args, models);
        break;
    case "micusers":
        foreach (var (k, v) in MicUsers.InCall()) Console.WriteLine($"{v} ({k})");
        Console.WriteLine("done");
        break;
    case "tokens":
    {
        // huiyi-cli tokens <audio> <from s> <seconds>: one clip, each piece with its time, and the sentence ends.
        var all = ReadAll(args[1]);
        var from = (int)(double.Parse(args[2]) * 16000);
        var clip = all[from..Math.Min(all.Length, from + (int)(double.Parse(args[3]) * 16000))];
        using var rec = new Recognizer(models);
        var r = rec.Recognize(clip);
        Console.WriteLine(r.Text);
        Console.WriteLine(string.Join(" ", (r.Tokens ?? []).Select((t, i) => $"{t}@{r.Times![i]:F2}")));
        Console.WriteLine("sentence ends: " + string.Join(", ", r.SentenceEnds().Select(x => x.ToString("F2"))));
        break;
    }
    case "suspects":
    {
        // suspects <glossary.json> <text file>: how many lines would go to the AI check, with examples.
        var g = new Glossary(args[1]);
        var lines = File.ReadAllLines(args[2]).Where(l => l.Trim().Length > 0).ToList();
        var hits = lines.Select(l => (Line: l, S: g.Suspects(l, null))).Where(x => x.S.Count > 0).ToList();
        Console.WriteLine($"{hits.Count} of {lines.Count} lines have suspects ({100.0 * hits.Count / Math.Max(1, lines.Count):F1} %)");
        foreach (var (line, s) in hits.Take(25))
            Console.WriteLine($"  {string.Join(", ", s.Select(x => $"{x.Heard}→{x.Term}"))}   | {line.Trim()[..Math.Min(60, line.Trim().Length)]}");
        break;
    }
    case "mics":
    {
        var current = DefaultDevices.DefaultMicId();
        foreach (var (id, name) in DefaultDevices.Mics()) Console.WriteLine($"{(id == current ? "*" : " ")} {name}  {id}");
        Console.WriteLine($"cable: {(VirtualCable.Installed ? VirtualCable.Output()?.FriendlyName : "none")}");
        var speaker = new NAudio.CoreAudioApi.MMDeviceEnumerator().GetDefaultAudioEndpoint(NAudio.CoreAudioApi.DataFlow.Render, NAudio.CoreAudioApi.Role.Console);
        Console.WriteLine($"speaker: {speaker.FriendlyName}  {speaker.ID}");
        break;
    }
    case "setmic":
        // Switches the default mic and reports what Windows says afterwards.
        Console.WriteLine(DefaultDevices.SetDefault(args[1]) ? "set" : "failed");
        Console.WriteLine($"default now: {DefaultDevices.DefaultMicId()}");
        break;
    default:
        Console.WriteLine("usage: models | transcribe <f> | listen <f> [target] | loopback <f> [target] | translate <text> <src> <dst> | voices | say <text> <lang> | micusers");
        break;
}

static string Tail(string s) => s.Length > 60 ? "…" + s[^60..] : s;

// The app's own AI service (its settings and key store), for commands that call it.
static AiClient AppAi()
{
    var settings = AppSettings.Load();
    // HUIYI_MODEL=<model>: the app's service with another of its models (not saved), for trying the
    // model someone reports with.
    if (Environment.GetEnvironmentVariable("HUIYI_MODEL") is { Length: > 0 } model && settings.ActiveProvider() is { } p) p.Model = model;
    var ai = new AiClient { Provider = () => settings.ActiveProvider() };
    ai.Refresh();
    return ai;
}

static Glossary? GlossaryFile() =>
    Environment.GetEnvironmentVariable("HUIYI_GLOSSARY") is { Length: > 0 } g ? new Glossary(g) : null;

// HUIYI_GLOSSARY=<glossary.json>: recognition corrected against that glossary, as the app does.
static Func<string, (string, IReadOnlyList<TermFix>)>? GlossaryFix() =>
    Environment.GetEnvironmentVariable("HUIYI_GLOSSARY") is { Length: > 0 } g ? new Glossary(g).FixWithDetails : null;

static float[] ReadAll(string path)
{
    using var reader = new MediaFoundationReader(path);
    var resampler = new Resampler(reader.WaveFormat.SampleRate);
    var all = new List<float>();
    var buf = new byte[reader.WaveFormat.AverageBytesPerSecond];
    int n;
    while ((n = reader.Read(buf, 0, buf.Length)) > 0)
        all.AddRange(resampler.Process(reader.WaveFormat.ToMonoFloat(buf, n)));
    return all.ToArray();
}
