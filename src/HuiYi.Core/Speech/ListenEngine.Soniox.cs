using HuiYi.Localization;

namespace HuiYi.Speech;

public sealed partial class ListenEngine
{
    private static readonly TimeSpan StreamSegmentWait = TimeSpan.FromMilliseconds(850);
    private static readonly TimeSpan StreamTailWait = TimeSpan.FromMilliseconds(1500);
    private static readonly TimeSpan SonioxDraftEvery = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan SonioxDraftQuietLimit = TimeSpan.FromSeconds(6);
    internal TimeProvider SonioxDraftClock { get; init; } = TimeProvider.System;
    private static readonly TimeSpan[] StreamRetry = [TimeSpan.FromMilliseconds(500), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(5)];
    internal TimeSpan SonioxRollAge { get; init; } = TimeSpan.FromMinutes(299);
    internal TimeSpan SonioxCooldown { get; init; } = TimeSpan.FromMinutes(1);
    private bool sonioxWarned;

    private sealed class SonioxPath(SonioxRecognizer recognizer, Func<IReadOnlyList<string>>? recent)
    {
        internal readonly SonioxRecognizer Recognizer = recognizer;
        internal readonly Func<IReadOnlyList<string>>? Recent = recent;
        internal SonioxStreamClient? Stream;
        internal bool Disabled, VadIsQuiet, RecoveryScheduled, CooledDown, SourceUnavailable;
        internal int Timeouts, Retry, DiscardStreak;
        internal long LastSubmitted, LastDiscarded;
        internal long? PreviousEnd;
        internal int PreviousEpoch;
    }

    internal bool UsesSonioxContinuousStream { get; private set; }

    // All stream transitions take inputGate, the same lock that advances CapturedSamples. While
    // a socket is being retired no audio goes to it or to its successor; VAD still gets the audio.
    private void OpenSoniox(Channel c)
    {
        if (c.Soniox is not { Disabled: false, Stream: null, RecoveryScheduled: false, SourceUnavailable: false } path ||
            IsPaused || c.InputEnded || c.Queue.IsAddingCompleted) return;
        path.DiscardStreak = 0;
        path.LastDiscarded = 0;
        var stream = path.Stream = new SonioxStreamClient(path.Recognizer, c.CapturedSamples, c.Vocabulary, path.Recent);
        c.StreamWork = WatchSoniox(c, path, stream);
    }

    private async Task WatchSoniox(Channel c, SonioxPath path, SonioxStreamClient stream)
    {
        using (var timer = new CancellationTokenSource())
        {
            var rotate = Task.Delay(SonioxRollAge, timer.Token);
            if (await Task.WhenAny(stream.Completion, rotate).ConfigureAwait(false) == rotate)
            {
                while (!stream.Completion.IsCompleted)
                {
                    lock (inputGate)
                    {
                        var atGap = path.VadIsQuiet && Interlocked.Read(ref c.Fed) == c.CapturedSamples;
                        if (!IsPaused && (atGap || stream.Age >= SonioxRollAge + TimeSpan.FromSeconds(50))) stream.Close();
                    }
                    if (await Task.WhenAny(stream.Completion, Task.Delay(250)).ConfigureAwait(false) == stream.Completion) break;
                }
            }
            await timer.CancelAsync().ConfigureAwait(false);
        }

        var exit = await stream.Completion.ConfigureAwait(false);
        bool notify = false;
        lock (inputGate)
        {
            // The end-of-run worker can still take ownership of the buffered terminal tokens.
            if (c.InputEnded) return;
            if (stream.SubmittedThrough > stream.StartSample)
                path.LastSubmitted = stream.SubmittedThrough;
            path.Stream = null;
            if (exit.Failure is { } e && !path.Disabled && !path.SourceUnavailable)
            {
                if (stream.SawReply) path.Retry = 0;
                if (!e.Retryable) notify = DisableSoniox(path);
                else if (e.Quota != CloudQuotaFailure.None || path.Retry >= StreamRetry.Length)
                    notify = CoolSoniox(c, path);
                else ScheduleSoniox(c, path, StreamRetry[path.Retry++]);
            }
            else OpenSoniox(c);
        }
        if (exit.Failure is { } failure)
        {
            var (final, total) = stream.Watermarks;
            Log.Debug($"asr: soniox continuous [{c.Index}] failed ({failure.Kind}{(failure.Status is int code ? $", {code}" : "")}); watermarks {final}/{total} ms");
        }
        if (notify) OnFailed(L.T("Soniox 持续连接中断，暂时使用逐段或本地识别。"));
    }

    private bool DisableSoniox(SonioxPath path)
    {
        path.Disabled = true;
        path.Stream?.Close();
        if (sonioxWarned) return false;
        sonioxWarned = true;
        return true;
    }

    private bool CoolSoniox(Channel c, SonioxPath path)
    {
        var notify = DisableSoniox(path);
        if (!path.CooledDown)
        {
            path.CooledDown = true;
            ScheduleSoniox(c, path, SonioxCooldown, reenable: true);
        }
        return notify;
    }

    private void ScheduleSoniox(Channel c, SonioxPath path, TimeSpan delay, bool reenable = false)
    {
        path.RecoveryScheduled = true;
        _ = RecoverSoniox(c, path, delay, reenable);
    }

    private async Task RecoverSoniox(Channel c, SonioxPath path, TimeSpan delay, bool reenable)
    {
        try { await Task.Delay(delay, c.InputClosed).ConfigureAwait(false); }
        catch (OperationCanceledException) { return; }
        lock (inputGate)
        {
            path.RecoveryScheduled = false;
            if (c.InputEnded || c.Queue.IsAddingCompleted) return;
            if (reenable)
            {
                path.Disabled = false;
                path.Retry = path.Timeouts = 0;
            }
            OpenSoniox(c);
        }
    }

    private sealed class SonioxDraftState
    {
        public long? LastPoll;
        public long LastChangeOrSpeech;
        public bool Hidden;
        public SonioxStreamClient? Stream;
        public string Text = "";
        public string TranslationText = "";
        public string Language = "";
        public string CorrectedText = "";
        public string CorrectedTranslationText = "";
    }

    private void RefreshSonioxDraft(Channel c, SonioxDraftState state, bool speaking)
    {
        var now = SonioxDraftClock.GetTimestamp();
        if (speaking) state.LastChangeOrSpeech = now;
        if (state.LastPoll is { } last && SonioxDraftClock.GetElapsedTime(last, now) < SonioxDraftEvery) return;
        state.LastPoll = now;
        SonioxStreamClient? stream;
        lock (inputGate)
        {
            if (IsPaused || c.WorkerEpoch != InputEpoch) return;
            stream = c.Soniox is { Disabled: false, SourceUnavailable: false } path ? path.Stream : null;
        }
        try
        {
            var draft = stream?.Draft() ?? new("", "", null, 0);
            // The stream may have been replaced while we read its snapshot.
            lock (inputGate)
                if (c.Soniox is not { Disabled: false, SourceUnavailable: false } path || path.Stream != stream)
                {
                    stream = null;
                    draft = new("", "", null, 0);
                }
            var language = draft.Language ?? "";
            if (state.Stream != stream || state.Text != draft.Text || state.TranslationText != draft.TranslationText || state.Language != language)
            {
                (state.Stream, state.Text, state.TranslationText, state.Language) = (stream, draft.Text, draft.TranslationText, language);
                // Streaming drafts come straight from the token queue, unlike decoded drafts.
                var vocabulary = draft.Text.Length > 0 ? c.Vocabulary?.Invoke() : null;
                state.CorrectedText = vocabulary?.Fix(draft.Text).Text ?? draft.Text;
                state.CorrectedTranslationText = draft.TranslationText == draft.Text ? state.CorrectedText
                    : vocabulary?.Fix(draft.TranslationText).Text ?? draft.TranslationText;
                state.LastChangeOrSpeech = now;
                state.Hidden = false;
            }
            // A quiet, unchanged draft may have no VAD segment to retire it. Hide it without
            // dropping any tokens: the stream's sample ownership is independent of the display.
            if (!speaking && SonioxDraftClock.GetElapsedTime(state.LastChangeOrSpeech, now) >= SonioxDraftQuietLimit)
                state.Hidden = true;
            if (state.Hidden) SetSonioxDraft(c, "", "");
            else SetSonioxDraft(c, state.CorrectedText, language, state.CorrectedTranslationText);
        }
        catch (Exception e) { Log.Debug($"asr: soniox draft [{c.Index}] failed ({e.GetType().Name})"); }
    }

    private void SetSonioxDraft(Channel c, string text, string lang, string? translationSource = null)
    {
        if (text.Length == 0) translationSource = null;
        if (c.PartialEpoch != c.WorkerEpoch ? text.Length > 0 :
            c.Partial != text || c.PartialLang != lang || c.PartialTranslationSource != translationSource)
        {
            try { SetPartial(c, text, lang, translationSource); }
            catch (Exception e) { Log.Debug($"asr: soniox draft [{c.Index}] failed ({e.GetType().Name})"); }
        }
    }

    private Recognized? RecognizeSoniox(Channel c, long start, long end, long? nextStart, bool cut,
        SpeechVocabulary? vocabulary, CancellationToken token, out bool useLocal)
    {
        var path = c.Soniox!;
        var previousEnd = path.PreviousEpoch == c.WorkerEpoch ? path.PreviousEnd : null;
        path.PreviousEnd = end;
        path.PreviousEpoch = c.WorkerEpoch;
        var span = new SonioxStreamClient.Bounds(start, end, previousEnd, cut ? end : nextStart);
        SonioxStreamClient stream;
        bool tail;
        lock (inputGate)
        {
            tail = c.InputEnded;
            var candidate = path.Stream;
            // Never submit a span again if some of it was sent on a prior connection, or if the
            // current connection could still send it. Even a failed send may have been received.
            useLocal = path.LastSubmitted > start || candidate?.MayHaveAudio(start, end) == true;
            if (path.Disabled || path.SourceUnavailable || candidate == null || IsPaused || c.WorkerEpoch != InputEpoch && !tail)
            {
                candidate?.DiscardThrough(end);
                path.Timeouts = 0;
                return null;
            }
            stream = candidate;
            // A forced max-length cut can occur mid-word with no quiet audio to finalize.
            if (cut)
            {
                stream.DiscardThrough(end);
                path.Timeouts = 0;
                return null;
            }
        }
        var result = stream.ReadSegment(span, tail ? StreamTailWait : StreamSegmentWait, token);
        if (result.Result == null) stream.DiscardThrough(end);
        var notify = false;
        long discardedAtCooldown = 0;
        lock (inputGate)
        {
            if (ReferenceEquals(path.Stream, stream))
            {
                path.Timeouts = result.TimedOut ? path.Timeouts + 1 : 0;
                if (result.Result != null) path.Retry = 0;
                var discarded = stream.DiscardedTokens;
                path.DiscardStreak = discarded > path.LastDiscarded ? path.DiscardStreak + 1 : 0;
                path.LastDiscarded = discarded;
                if (!path.Disabled && !path.SourceUnavailable && !c.InputEnded && (path.Timeouts >= 3 || path.DiscardStreak >= 5))
                {
                    if (path.DiscardStreak >= 5) discardedAtCooldown = discarded;
                    notify = CoolSoniox(c, path);
                }
            }
        }
        if (discardedAtCooldown != 0)
            Log.Debug($"asr: soniox continuous [{c.Index}] entered cooldown with {discardedAtCooldown} discarded token(s)");
        if (result.Result is { } recognized) return path.Recognizer.ApplyVocabulary(recognized, vocabulary);
        if (result.TimedOut)
        {
            var (final, total) = stream.Watermarks;
            Log.Debug($"asr: soniox continuous [{c.Index}] finalize timed out; watermarks {final}/{total} ms");
        }
        if (notify) OnFailed(L.T("Soniox 持续连接中断，暂时使用逐段或本地识别。"));
        return null;
    }
}
