using System.Collections.Concurrent;
using System.Text.Json;
using HuiYi.Audio;
using HuiYi.Speech;

namespace HuiYi.Tests;

public sealed partial class SonioxRealtimeTests
{
    [Fact]
    public async Task ContinuousDraftReplacesProvisionalWordsAndFinalRequiresAMarker()
    {
        using var listener = Listen(out var endpoint);
        using var recognizer = Soniox(endpoint);
        var vocabulary = new SpeechVocabulary([new() { Text = "会译" }], text => (text, []));
        const long origin = 3 * Rate;
        var stream = new SonioxStreamClient(recognizer, origin, () => vocabulary, () => ["上一句"]);
        try
        {
            using var wire = await Wire.Accept(listener);
            Assert.Equal("stt-rt-v6", wire.Config.GetProperty("model").GetString());
            Assert.Equal("pcm_s16le", wire.Config.GetProperty("audio_format").GetString());
            Assert.Equal(Rate, wire.Config.GetProperty("sample_rate").GetInt32());
            Assert.Equal(1, wire.Config.GetProperty("num_channels").GetInt32());
            Assert.Equal("en", wire.Config.GetProperty("language_hints")[0].GetString());
            Assert.False(wire.Config.TryGetProperty("api_key", out _));
            var context = wire.Config.GetProperty("context");
            Assert.Equal("会译", context.GetProperty("terms")[0].GetString());
            Assert.Equal("上一句", context.GetProperty("text").GetString());

            stream.Feed(origin, new float[Rate]);
            await wire.Send("""
                {"tokens":[{"text":"今天","is_final":true,"start_ms":100,"language":"zh"},
                 {"text":"开会","is_final":false,"start_ms":300,"language":"zh"},
                 {"text":"translation","is_final":false,"translation_status":"translation"}]}
                """);
            await Until(() => stream.Draft().Text == "今天开会");
            await wire.Draft("改期", "zh");
            await Until(() => stream.Draft().Text == "今天改期");
            Assert.Equal("zh-CN", stream.Draft().Language);

            var final = Task.Run(() => stream.ReadSegment(new(origin, origin + Rate), ReplyLimit, default));
            Assert.Equal("finalize", await wire.Control());
            Assert.Equal(2 * Rate, wire.AudioBytes);
            await wire.Send("""
                {"final_audio_proc_ms":1000,"tokens":[{"text":"改期","is_final":true,"start_ms":300,"language":"zh"}]}
                """);
            await Until(() => stream.Watermarks.Final == 1000);
            Assert.NotSame(final, await Task.WhenAny(final, Task.Delay(100)));
            await wire.Marker(1000);
            var recognized = Assert.IsType<Recognized>((await final.WaitAsync(Limit)).Result);
            Assert.Equal("今天改期", recognized.Text);
            Assert.Equal(new[] { 0.1f, 0.3f }, recognized.Times);
            Assert.Equal("", stream.Draft().Text);

            stream.Close();
            await wire.Finish();
            Assert.Null((await stream.Completion.WaitAsync(Limit)).Failure);
        }
        finally { stream.Abort(); await stream.Completion.WaitAsync(Limit); }
    }

    [Fact]
    public async Task TimedOutFinalizeDoesNotLoseTheNextSegmentsWordsOrRequestAnotherFence()
    {
        using var listener = Listen(out var endpoint);
        using var recognizer = Soniox(endpoint);
        var stream = new SonioxStreamClient(recognizer, 0, null, null);
        try
        {
            using var wire = await Wire.Accept(listener);
            stream.Feed(0, new float[2 * Rate]);
            var first = Task.Run(() => stream.ReadSegment(new(0, 12000, NextStart: Rate), TimeSpan.FromMilliseconds(500), default));
            Assert.Equal("finalize", await wire.Control());
            await wire.Send("""{"final_audio_proc_ms":2000,"total_audio_proc_ms":2000,"tokens":[]}""");
            Assert.True((await first.WaitAsync(Limit)).TimedOut);
            stream.DiscardThrough(12000);

            var next = Task.Run(() => stream.ReadSegment(new(Rate, 28000, PreviousEnd: 12000), ReplyLimit, default));
            await wire.Marker(2000, "next segment", 1200);
            Assert.Equal("next segment", (await next.WaitAsync(Limit)).Result?.Text);
            stream.Close();
            await wire.Finish(); // A duplicate live finalize would appear before the terminal EOF.
            Assert.Null((await stream.Completion.WaitAsync(Limit)).Failure);
        }
        finally { stream.Abort(); await stream.Completion.WaitAsync(Limit); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BilledClipTimeoutFallsBackOnceWithoutResending(bool serverReportsTimeout)
    {
        using var listener = Listen(out var endpoint);
        var fallback = new Local(); // Owned by the Soniox recognizer.
        using var recognizer = Soniox(endpoint, fallback, timeout: TimeSpan.FromSeconds(2));
        Assert.True(recognizer.Capabilities.HasFlag(SpeechCapabilities.Metered));
        Assert.True(recognizer.Capabilities.HasFlag(SpeechCapabilities.WordTimestamps));
        Assert.False(recognizer.Capabilities.HasFlag(SpeechCapabilities.RepeatedDecoding));
        var clip = Enumerable.Repeat(0.5f, Rate / 10).ToArray();
        var result = Task.Run(() => recognizer.Recognize(clip));
        using var wire = await Wire.Accept(listener);
        Assert.Equal("", await wire.Control());
        Assert.Equal(2 * clip.Length, wire.AudioBytes);
        var retry = listener.GetContextAsync();
        await wire.Send("""{"tokens":[{"text":"not finished","is_final":true,"start_ms":100}]}""");
        if (serverReportsTimeout) await wire.Send("""{"error_code":408}""");

        Assert.Same(result, await Task.WhenAny(result, retry).WaitAsync(Limit));
        Assert.Equal("local", (await result).Text);
        Assert.Equal(1, fallback.Count);
        Assert.False(retry.IsCompleted);
    }

    [Fact]
    public void ExistingSettingsKeepContinuousSonioxOff()
    {
        Assert.False(new AppSettings().SonioxContinuousStream);
        Assert.False(JsonSerializer.Deserialize<AppSettings>("{}")!.SonioxContinuousStream);
    }

    [SonioxVadFact]
    public async Task MeetingShowsALiveDraftAndSavesTheFinalTailBeforeMeetingEnded()
    {
        using var listener = Listen(out var endpoint);
        using var recognizer = Soniox(endpoint);
        var clock = new DraftClock();
        using var engine = new ListenEngine(recognizer, VadModels()) { SonioxDraftClock = clock };
        var root = Directory.CreateTempSubdirectory("huiyi-soniox-test-");
        var store = new SessionStore(root.FullName);
        var ai = new AiClient(); // No provider or key is read by this meeting.
        var notes = new NotesEngine(ai, store);
        var settings = new AppSettings { SonioxContinuousStream = true, TranslationOn = false, KeepAudio = false, SpeakerVoices = false };
        var meeting = new MeetingController(settings, store, new TranslationService(ai), notes, engine, () => ["en"]);
        var draft = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var ended = new TaskCompletionSource<(string Id, string[] Lines)>(TaskCreationOptions.RunContinuationsAsynchronously);
        meeting.SubtitleChanged += frame => { if (frame.Partial == "draft words") draft.TrySetResult(); };
        meeting.MeetingEnded += id => ended.TrySetResult((id, store.Snapshot(id)!.Lines.Select(line => line.Src).ToArray()));
        var source = new StreamSource();
        Task? stop = null;
        try
        {
            meeting.Start(source);
            var id = Assert.IsType<string>(meeting.SessionId);
            Assert.True(engine.UsesSonioxContinuousStream);
            using var wire = await Wire.Accept(listener);
            source.Speech(withSilence: false);
            await wire.Draft("draft words", "en");
            await UntilDraft(() => draft.Task.IsCompleted, source, clock);
            Assert.Empty(store.Snapshot(id)!.Lines);

            stop = Task.Run(() => meeting.Stop());
            Assert.Equal("finalize", await wire.Control());
            Assert.Equal("", await wire.Control());
            Assert.False(ended.Task.IsCompleted);
            await wire.Marker(wire.ReceivedMs, "final words.", 800, finished: true);

            var saved = await ended.Task.WaitAsync(Limit);
            Assert.Equal(id, saved.Id);
            Assert.Equal(new[] { "final words." }, saved.Lines);
            Assert.False(meeting.IsListening);
        }
        finally
        {
            await (stop ?? Task.Run(() => meeting.Stop())).WaitAsync(Limit);
            await meeting.WaitPostProcessAsync().WaitAsync(Limit);
            await notes.WaitIdleAsync().WaitAsync(Limit);
            store.Flush();
            root.Delete(recursive: true);
        }
    }

    [SonioxVadFact]
    public async Task RejectedUpgradeFallsBackDuringCooldownThenReconnectsWithRecentText()
    {
        using var listener = Listen(out var endpoint);
        using var recognizer = Soniox(endpoint);
        using var engine = new ListenEngine(recognizer, VadModels()) { SonioxCooldown = TimeSpan.FromSeconds(2) };
        var finals = new ConcurrentQueue<HeardSegment>();
        var notices = new ConcurrentQueue<string>();
        engine.Final += finals.Enqueue;
        engine.Failed += notices.Enqueue;
        var source = new StreamSource();
        engine.Start(source, null, continuousSoniox: true, recentTranscript: () => finals.Select(line => line.Text).ToArray());
        var rejected = await listener.GetContextAsync().WaitAsync(Limit);
        rejected.Response.StatusCode = 429;
        rejected.Response.Close();
        await Until(() => notices.Count == 1);
        var next = listener.GetContextAsync();
        Assert.NotSame(next, await Task.WhenAny(next, Task.Delay(150)));

        source.Speech();
        using (var clip = await Wire.Accept(await next.WaitAsync(Limit)))
        {
            Assert.Equal("", await clip.Control());
            await clip.ClipResult("from clip");
            await Until(() => finals.Count == 1);
        }
        using var recovered = await Wire.Accept(listener);
        Assert.Equal("from clip", recovered.Config.GetProperty("context").GetProperty("text").GetString());
        source.Silence(60);
        source.Speech();
        Assert.Equal("finalize", await recovered.Control());
        await recovered.Marker(recovered.ReceivedMs, "after cooldown", 1400);
        await Until(() => finals.Count == 2);
        Assert.Equal(new[] { "from clip", "after cooldown" }, finals.Select(line => line.Text));
        Assert.Single(notices);

        var stop = Task.Run(async () => await engine.StopAsync());
        await recovered.Finish();
        await stop.WaitAsync(Limit);
    }

    [SonioxVadFact]
    public async Task DisconnectAfterFinalizeClearsDraftAndUsesOnlyLocalFallback()
    {
        using var listener = Listen(out var endpoint);
        var fallback = new Local();
        using var recognizer = Soniox(endpoint, fallback);
        var clock = new DraftClock();
        using var engine = new ListenEngine(recognizer, VadModels()) { SonioxDraftClock = clock };
        var source = new StreamSource();
        var drafts = new ConcurrentQueue<string>();
        engine.Partial += (text, _) => drafts.Enqueue(text);
        var final = new TaskCompletionSource<HeardSegment>(TaskCreationOptions.RunContinuationsAsynchronously);
        engine.Final += line => final.TrySetResult(line);
        const string seed = "previous transcript";
        engine.Start(source, null, continuousSoniox: true, recentTranscript: () => [seed]);
        using var dead = await Wire.Accept(listener);
        source.Speech(withSilence: false);
        await dead.Draft("interrupted draft", "en");
        await UntilDraft(() => drafts.LastOrDefault() == "interrupted draft", source, clock);
        source.Silence(200);
        Assert.Equal("finalize", await dead.Control());
        Assert.True(dead.AudioBytes > 0);

        var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var wireCheck = CheckReconnect();
        dead.Abort();
        try
        {
            // Surface unexpected uploads even if they block the final event waiting for a reply.
            var first = await Task.WhenAny(final.Task, wireCheck).WaitAsync(Limit);
            await first;
            Assert.Equal("local", (await final.Task.WaitAsync(Limit)).Text);
        }
        finally
        {
            try { await Task.Run(async () => await engine.StopAsync()).WaitAsync(Limit); }
            finally { stopped.TrySetResult(); }
        }
        await wireCheck.WaitAsync(Limit);
        Assert.Equal(1, fallback.Count);
        Assert.Equal(new[] { "interrupted draft", "" }, drafts);

        async Task CheckReconnect()
        {
            var next = listener.GetContextAsync();
            await Task.WhenAny(next, stopped.Task);
            if (!next.IsCompletedSuccessfully) return;
            using var replacement = await Wire.Accept(await next);
            // Only a continuous stream gets recent transcript context. No new audio was captured.
            Assert.True(replacement.Config.TryGetProperty("context", out var context), "The interrupted clip was sent again.");
            Assert.Equal(seed, context.GetProperty("text").GetString());
            await replacement.Finish();
            Assert.Equal(0, replacement.AudioBytes);

            next = listener.GetContextAsync();
            await Task.WhenAny(next, stopped.Task);
            Assert.False(next.IsCompletedSuccessfully, "An extra Soniox connection was opened.");
        }
    }

    [SonioxVadFact]
    public async Task PcAndMicrophoneUseIndependentSocketsAndDeliverTheirOwnFinals()
    {
        using var listener = Listen(out var endpoint);
        using var recognizer = Soniox(endpoint);
        using var engine = new ListenEngine(recognizer, VadModels());
        var finals = new ConcurrentQueue<HeardSegment>();
        engine.Final += finals.Enqueue;
        var pc = new StreamSource();
        var mic = new StreamSource();
        engine.Start(new BothEnds(pc, mic), null, continuousSoniox: true);
        using var a = await Wire.Accept(listener);
        using var b = await Wire.Accept(listener);
        var aControl = a.Control();
        var bControl = b.Control();
        mic.Silence(400);
        pc.Speech();
        var pcFirst = await Task.WhenAny(aControl, bControl).WaitAsync(Limit) == aControl;
        var pcWire = pcFirst ? a : b;
        var micWire = pcFirst ? b : a;
        Assert.Equal("finalize", await (pcFirst ? aControl : bControl));
        // Hold both fences open; the leading mic silence keeps that utterance outside the PC echo window.
        mic.Speech();
        Assert.Equal("finalize", await (pcFirst ? bControl : aControl));
        await pcWire.Marker(pcWire.ReceivedMs, "computer", 800);
        pc.Silence(400);
        await micWire.Marker(micWire.ReceivedMs, "microphone", 4800);
        await Until(() => finals.Count == 2);
        Assert.Equal(new[] { (0, "computer"), (1, "microphone") }, finals.OrderBy(line => line.Channel).Select(line => (line.Channel, line.Text)));

        var stop = Task.Run(async () => await engine.StopAsync());
        await Task.WhenAll(a.Finish(), b.Finish());
        await stop.WaitAsync(Limit);
    }
}
