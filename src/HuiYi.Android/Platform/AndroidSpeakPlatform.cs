using Android.Content;
using Android.Media;
using Android.OS;
using Android.Speech.Tts;
using HuiYi.Audio;
using HuiYi.Localization;
using HuiYi.Speak;
using Locale = Java.Util.Locale;

namespace HuiYi.App.Platform;

/// 同声传译 on a phone, face to face: there is no virtual microphone a meeting app listens to (Android
/// lets no app feed another's microphone), so "into the room" is the phone's own speaker, for the
/// person across the table. My voice comes from the microphone (AndroidMicSource); system voices are
/// Android's text-to-speech; cloned and Ming voices stream in as 24 kHz PCM, as on the desktop.
public sealed class AndroidSpeakPlatform : ISpeakPlatform, IDisposable
{
    private const int StreamRate = 24000;

    private readonly Context context;
    private readonly TaskCompletionSource<bool> ttsReady = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly SemaphoreSlim ttsGate = new(1, 1);
    private TextToSpeech? tts;
    private string? lastLocaleTag;

    public AndroidSpeakPlatform(Context context)
    {
        this.context = context.ApplicationContext ?? context;
        // The engine starts up on its own; pre-configure Media/Speech attributes immediately so the first utterance streams without delay.
        new Handler(Looper.MainLooper!).Post(() =>
        {
            try
            {
                tts = new TextToSpeech(this.context, new InitListener(ok =>
                {
                    if (ok && tts != null)
                    {
                        try
                        {
                            tts.SetAudioAttributes(new AudioAttributes.Builder()
                                .SetUsage(AudioUsageKind.Media)!
                                .SetContentType(AudioContentType.Speech)!
                                .Build()!);
                        }
                        catch { }
                    }
                    ttsReady.TrySetResult(ok);
                }));
            }
            catch (Exception e)
            {
                Log.Debug($"speak: text-to-speech unavailable {e.Message}");
                ttsReady.TrySetResult(false);
            }
        });
    }

    /// Face to face needs nothing installed: the speaker is the room.
    public bool VirtualMicInstalled => true;
    public string MissingVirtualMic => "";

    public IAudioSource OpenMic(string? id)
    {
#if DEBUG
        // Developers (the emulator has no voice of its own): a 16 kHz mono speak-feed.wav in the app's
        // local folder stands in for the microphone, as --feed does on the desktop.
        var feed = Path.Combine(Paths.Local, "speak-feed.wav");
        if (File.Exists(feed)) return new Pcm16WavSource(feed);
#endif
        return new AndroidMicSource(context);
    }

    public Task PlayStream(IAsyncEnumerable<byte[]> pcm, bool intoRoom, bool monitor, CancellationToken ct) =>
        Task.Run(() => Play(pcm, StreamRate, 1, ct), ct);

    public Task PlayWav(byte[] wav, bool intoRoom, bool monitor)
    {
        if (!Wav.TryRead(wav, out var rate, out var channels, out var data)) return Task.CompletedTask;
        return Task.Run(() => Play(One(data), rate, channels, CancellationToken.None));
    }

    public bool HasVoice(string language, string? preferredVoice)
    {
        if (!ttsReady.Task.IsCompleted || !ttsReady.Task.Result || tts == null) return false;
        try { return tts.IsLanguageAvailable(LocaleOf(language)) >= LanguageAvailableResult.Available; }
        catch { return false; }
    }

    private bool EnsureTtsLanguage(Locale locale)
    {
        if (tts == null) return false;
        var tag = locale.ToLanguageTag();
        if (string.Equals(lastLocaleTag, tag, StringComparison.OrdinalIgnoreCase)) return true;
        if (tts.IsLanguageAvailable(locale) < LanguageAvailableResult.Available) return false;
        if (tts.SetLanguage(locale) < LanguageAvailableResult.Available) return false;
        lastLocaleTag = tag;
        return true;
    }

    /// Streams speech straight through Android's TextToSpeech engine instead of synthesizing a full WAV file
    /// to disk first, cutting 0.6–2.0 s of latency on OEM TTS engines while honoring the configured speech rate.
    public async Task<bool> SpeakDirectAsync(string text, string language, string? preferredVoice, double speed,
        bool intoRoom, bool monitor, CancellationToken ct = default)
    {
        if (!await ttsReady.Task.WaitAsync(TimeSpan.FromSeconds(8), ct).ConfigureAwait(false) || tts == null) return false;
        await ttsGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var locale = LocaleOf(language);
            if (!EnsureTtsLanguage(locale)) return false;
            tts.SetSpeechRate((float)Math.Clamp(speed, 0.5, 2.0));
            var id = Guid.NewGuid().ToString("N");
            var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            tts.SetOnUtteranceProgressListener(new Progress(id, ok => done.TrySetResult(ok)));
            using var cancelReg = ct.Register(() =>
            {
                try { tts?.Stop(); } catch { }
                done.TrySetCanceled(ct);
            });
            if (tts.Speak(text, QueueMode.Flush, null, id) != OperationResult.Success) return false;
            return await done.Task.WaitAsync(TimeSpan.FromSeconds(60), ct).ConfigureAwait(false);
        }
        catch (System.OperationCanceledException)
        {
            throw;
        }
        catch (Exception e)
        {
            Log.Debug($"speak: direct text-to-speech failed {e.GetType().Name}");
            return false;
        }
        finally
        {
            ttsGate.Release();
        }
    }

    public async Task<byte[]?> Synthesize(string text, string language, string? preferredVoice, double speed = 1.0)
    {
        if (!await ttsReady.Task.WaitAsync(TimeSpan.FromSeconds(8)).ConfigureAwait(false) || tts == null) return null;
        await ttsGate.WaitAsync().ConfigureAwait(false);
        var file = new Java.IO.File(context.CacheDir, "speak-tts.wav");
        try
        {
            var locale = LocaleOf(language);
            if (!EnsureTtsLanguage(locale)) return null;
            tts.SetSpeechRate((float)Math.Clamp(speed, 0.5, 2.0));
            var id = Guid.NewGuid().ToString("N");
            var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            tts.SetOnUtteranceProgressListener(new Progress(id, ok => done.TrySetResult(ok)));
            if (tts.SynthesizeToFile(text, null, file, id) != OperationResult.Success) return null;
            if (!await done.Task.WaitAsync(TimeSpan.FromSeconds(30)).ConfigureAwait(false)) return null;
            return File.ReadAllBytes(file.AbsolutePath);
        }
        catch (Exception e)
        {
            Log.Debug($"speak: text-to-speech failed {e.GetType().Name}");
            return null;
        }
        finally
        {
            try { file.Delete(); } catch { }
            ttsGate.Release();
        }
    }

    public string MissingVoice(string language) =>
        L.F("手机里没有{0}语音，这句没有播报：在系统设置的「文字转语音」里安装这种语言的语音数据", Languages.ChineseName(language));

    private static Locale LocaleOf(string code) => code switch
    {
        "zh-CN" => Locale.SimplifiedChinese!,
        "zh-TW" => Locale.TraditionalChinese!,
        "yue" => Locale.ForLanguageTag("zh-HK")!,
        _ => Locale.ForLanguageTag(code)!,
    };

    private static async IAsyncEnumerable<byte[]> One(byte[] data)
    {
        yield return data;
        await Task.CompletedTask;
    }

    /// 16-bit PCM to the speaker (headphones when plugged in), returning once it has been heard.
    private static async Task Play(IAsyncEnumerable<byte[]> pcm, int rate, int channels, CancellationToken ct)
    {
        var mask = channels == 2 ? ChannelOut.Stereo : ChannelOut.Mono;
        var min = AudioTrack.GetMinBufferSize(rate, mask, Encoding.Pcm16bit);
        using var track = new AudioTrack.Builder()
            .SetAudioAttributes(new AudioAttributes.Builder()
                .SetUsage(AudioUsageKind.Media)!
                .SetContentType(AudioContentType.Speech)!
                .Build()!)!
            .SetAudioFormat(new AudioFormat.Builder()
                .SetSampleRate(rate)!
                .SetChannelMask(mask)!
                .SetEncoding(Encoding.Pcm16bit)!
                .Build()!)!
            .SetBufferSizeInBytes(Math.Max(min, rate * channels * 2 / 4))!
            .SetTransferMode(AudioTrackMode.Stream)!
            .Build()!;
        long frames = 0;
        var started = false;
        try
        {
            await foreach (var chunk in pcm.WithCancellation(ct).ConfigureAwait(false))
            {
                if (chunk.Length == 0) continue;
                if (!started)
                {
                    track.Play();
                    started = true;
                }
                var even = chunk.Length - chunk.Length % (2 * channels);
                for (var off = 0; off < even;)
                {
                    var n = track.Write(chunk, off, even - off);
                    if (n <= 0) return;
                    off += n;
                }
                frames += even / (2 * channels);
            }
            if (!started) return;
            // Let the last of it play out before returning (the engine then goes back to idle).
            track.Stop();
            var deadline = DateTime.UtcNow + TimeSpan.FromMilliseconds(frames * 1000.0 / rate + 1500);
            while (track.PlaybackHeadPosition < frames && DateTime.UtcNow < deadline && !ct.IsCancellationRequested)
                await Task.Delay(40, CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            try { if (track.PlayState != PlayState.Stopped) track.Stop(); } catch { }
            track.Release();
        }
    }

    public void Dispose()
    {
        try { tts?.Shutdown(); } catch { }
        tts = null;
    }

    private sealed class InitListener(Action<bool> done) : Java.Lang.Object, TextToSpeech.IOnInitListener
    {
        public void OnInit(OperationResult status) => done(status == OperationResult.Success);
    }

    private sealed class Progress(string expectedId, Action<bool> done) : UtteranceProgressListener
    {
        public override void OnStart(string? utteranceId) { }
        public override void OnDone(string? utteranceId)
        {
            if (utteranceId == null || utteranceId == expectedId) done(true);
        }
        public override void OnStop(string? utteranceId, bool interrupted)
        {
            if (utteranceId == null || utteranceId == expectedId) done(true);
        }
        [Obsolete("Required override")]
        public override void OnError(string? utteranceId)
        {
            if (utteranceId == null || utteranceId == expectedId) done(false);
        }
        public override void OnError(string? utteranceId, TextToSpeechError errorCode)
        {
            if (utteranceId == null || utteranceId == expectedId) done(false);
        }
    }

    /// The format and samples of a RIFF/WAVE file (what Android's text-to-speech writes).
    private static class Wav
    {
        public static bool TryRead(byte[] wav, out int rate, out int channels, out byte[] data)
        {
            rate = 0; channels = 0; data = [];
            if (wav.Length < 44 || System.Text.Encoding.ASCII.GetString(wav, 0, 4) != "RIFF") return false;
            var bits = 16;
            for (var pos = 12; pos + 8 <= wav.Length;)
            {
                var id = System.Text.Encoding.ASCII.GetString(wav, pos, 4);
                var size = BitConverter.ToInt32(wav, pos + 4);
                var body = pos + 8;
                if (size < 0 || body + size > wav.Length) size = wav.Length - body;
                if (id == "fmt ")
                {
                    channels = BitConverter.ToInt16(wav, body + 2);
                    rate = BitConverter.ToInt32(wav, body + 4);
                    bits = BitConverter.ToInt16(wav, body + 14);
                }
                else if (id == "data")
                {
                    data = wav.AsSpan(body, size).ToArray();
                    break;
                }
                pos = body + size + (size & 1);
            }
            return rate > 0 && channels is 1 or 2 && bits == 16 && data.Length > 0;
        }
    }
}
