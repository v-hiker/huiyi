using System.Text;
using HuiYi.Speech;
using Xunit;

namespace HuiYi.Tests;

public sealed class RemoteAsrTests
{
    [Theory]
    [InlineData("https://api.deepseek.com", "deepseek", "https://api.deepseek.com/v1/tools/asr")]
    [InlineData("https://api.deepseek.com/v1", "deepseek", "https://api.deepseek.com/v1/tools/asr")]
    [InlineData("https://api.deepseek.com/v1/tools/asr", "deepseek", "https://api.deepseek.com/v1/tools/asr")]
    [InlineData("https://api.siliconflow.cn/v1", "openai", "https://api.siliconflow.cn/v1/audio/transcriptions")]
    [InlineData("http://127.0.0.1:8000", "openai", "http://127.0.0.1:8000/v1/audio/transcriptions")]
    [InlineData("http://127.0.0.1:8000/v1/audio/transcriptions", "openai", "http://127.0.0.1:8000/v1/audio/transcriptions")]
    public void ResolveEndpoint_NormalizesDeepSeekAndOpenAiPaths(string baseUrl, string protocol, string expected)
    {
        Assert.Equal(expected, RemoteAsrRecognizer.ResolveEndpoint(baseUrl, protocol));
    }

    [Fact]
    public void EncodePcm16Wav_ProducesValidHeaderAndSanitizesNonFiniteSamples()
    {
        float[] samples = [0f, 0.5f, -0.5f, float.NaN, float.PositiveInfinity];
        var wav = RemoteAsrRecognizer.EncodePcm16Wav(samples, 16000);
        Assert.Equal(44 + samples.Length * 2, wav.Length);
        Assert.Equal("RIFF", Encoding.ASCII.GetString(wav, 0, 4));
        Assert.Equal("WAVE", Encoding.ASCII.GetString(wav, 8, 4));
        Assert.Equal(16000, BitConverter.ToInt32(wav, 24));
        Assert.Equal((short)16, BitConverter.ToInt16(wav, 34));
        Assert.Equal((short)0, BitConverter.ToInt16(wav, 44 + 6)); // NaN -> 0
        Assert.Equal((short)0, BitConverter.ToInt16(wav, 44 + 8)); // Inf -> 0
    }

    [Theory]
    [InlineData("🎼三年内，团队就会丧失架构判断力。😊", "三年内，团队就会丧失架构判断力。")]
    [InlineData("<|zh|><|HAPPY|>你好世界", "你好世界")]
    [InlineData("  After about a month, he comes back.  ", "After about a month, he comes back.")]
    public void CleanRemoteText_RemovesSenseVoiceEmojisAndTags(string raw, string expected)
    {
        Assert.Equal(expected, RemoteAsrRecognizer.CleanRemoteText(raw));
    }

    [Fact]
    public async Task Recognize_And_TestConnection_WorkForDeepSeekAndOpenAiProtocols()
    {
        using var server = TestHttpListener.Start(out var prefix);
        var root = prefix.TrimEnd('/');
        var seenPaths = new List<string>();
        var seenAuths = new List<string>();
        var seenBodies = new List<string>();

        var serveTask = Task.Run(async () =>
        {
            for (var i = 0; i < 4; i++)
            {
                var ctx = await server.GetContextAsync();
                seenPaths.Add(ctx.Request.Url!.AbsolutePath);
                seenAuths.Add(ctx.Request.Headers["Authorization"] ?? "");
                using (var sr = new StreamReader(ctx.Request.InputStream, Encoding.Latin1))
                    seenBodies.Add(await sr.ReadToEndAsync());

                byte[] reply;
                var status = 200;
                if (i == 0)
                {
                    reply = Encoding.UTF8.GetBytes("""{"request_id":"r1","text":"测试远程识别","duration_ms":1000}""");
                }
                else if (i == 1)
                {
                    reply = Encoding.UTF8.GetBytes("""{"text":"🎼Hello remote world.😊","language":"English"}""");
                }
                else if (i == 2)
                {
                    reply = Encoding.UTF8.GetBytes("""{"request_id":"r2","text":""}""");
                }
                else
                {
                    status = 401;
                    reply = Encoding.UTF8.GetBytes("""{"error":{"message":"invalid key"}}""");
                }

                ctx.Response.StatusCode = status;
                ctx.Response.ContentType = "application/json";
                ctx.Response.ContentLength64 = reply.Length;
                await ctx.Response.OutputStream.WriteAsync(reply);
                ctx.Response.Close();
            }
        });

        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        var speech = new float[Recognizer.SampleRate / 2];
        for (var i = 0; i < speech.Length; i++) speech[i] = 0.1f * MathF.Sin(i * 0.1f);

        // 1. DeepSeek protocol + glossary Fix
        var dsCfg = new RemoteAsrSettings
        {
            Provider = RemoteAsrPresets.DeepSeek,
            Protocol = RemoteAsrProtocols.DeepSeek,
            BaseUrl = root,
            FallbackToLocal = false,
        };
        using (var dsRec = new RemoteAsrRecognizer(dsCfg, keyReader: () => "sk-ds-test", httpClient: http)
        {
            Fix = text => (text.Replace("远程", "云端"), [new TermFix("远程", "云端", 2)]),
        })
        {
            Assert.True(dsRec.IsRemote);
            var res = dsRec.Recognize(speech);
            Assert.Equal("测试云端识别", res.Text);
            Assert.Equal("zh-CN", res.Lang);
            Assert.Single(res.Fixes!);
        }

        // 2. OpenAI protocol (SiliconFlow SenseVoice emoji strip + language mapping)
        var sfCfg = new RemoteAsrSettings
        {
            Provider = RemoteAsrPresets.SiliconFlow,
            Protocol = RemoteAsrProtocols.OpenAi,
            BaseUrl = root + "/v1",
            Model = "FunAudioLLM/SenseVoiceSmall",
            Language = "en",
            FallbackToLocal = false,
        };
        using (var sfRec = new RemoteAsrRecognizer(sfCfg, keyReader: () => "sk-sf-test", httpClient: http))
        {
            var res = sfRec.Recognize(speech);
            Assert.Equal("Hello remote world.", res.Text);
            Assert.Equal("en", res.Lang);
        }

        // 3. TestConnectionAsync success
        var okTest = await RemoteAsrRecognizer.TestConnectionAsync(dsCfg, "sk-ds-test", httpClient: http);
        Assert.True(okTest.Ok);

        // 4. TestConnectionAsync 401 unauthorized
        var badTest = await RemoteAsrRecognizer.TestConnectionAsync(dsCfg, "sk-bad", httpClient: http);
        Assert.False(badTest.Ok);

        await serveTask;

        Assert.Equal("/v1/tools/asr", seenPaths[0]);
        Assert.Equal("Bearer sk-ds-test", seenAuths[0]);
        Assert.Contains("RIFF", seenBodies[0]);

        Assert.Equal("/v1/audio/transcriptions", seenPaths[1]);
        Assert.Equal("Bearer sk-sf-test", seenAuths[1]);
        Assert.Contains("FunAudioLLM/SenseVoiceSmall", seenBodies[1]);
    }

    [Fact]
    public void Presets_ProvideOfficialModelListsForOpenAiProviders()
    {
        var ds = RemoteAsrPresets.Find(RemoteAsrPresets.DeepSeek);
        Assert.Empty(ds.Models);

        var sf = RemoteAsrPresets.Find(RemoteAsrPresets.SiliconFlow);
        Assert.Contains(sf.Models, m => m.Id == "FunAudioLLM/SenseVoiceSmall");
        Assert.Contains(sf.Models, m => m.Id == "TeleAI/TeleSpeechASR");

        var groq = RemoteAsrPresets.Find(RemoteAsrPresets.Groq);
        Assert.Contains(groq.Models, m => m.Id == "whisper-large-v3-turbo");
        Assert.Contains(groq.Models, m => m.Id == "whisper-large-v3");

        var openai = RemoteAsrPresets.Find(RemoteAsrPresets.OpenAi);
        Assert.Contains(openai.Models, m => m.Id == "gpt-4o-mini-transcribe");
        Assert.Contains(openai.Models, m => m.Id == "gpt-4o-transcribe");
        Assert.Contains(openai.Models, m => m.Id == "gpt-transcribe");
        Assert.Contains(openai.Models, m => m.Id == "whisper-1");

        var bailian = RemoteAsrPresets.Find(RemoteAsrPresets.Bailian);
        Assert.Equal(RemoteAsrProtocols.Bailian, bailian.Protocol);
        Assert.Contains(bailian.Models, m => m.Id == "qwen3-asr-flash");
    }

    [Fact]
    public void Bailian_ResolveEndpointAndParseChatResponseWork()
    {
        Assert.Equal(
            "https://dashscope.aliyuncs.com/compatible-mode/v1/chat/completions",
            RemoteAsrRecognizer.ResolveEndpoint("https://dashscope.aliyuncs.com", RemoteAsrProtocols.Bailian));
        Assert.Equal(
            "https://dashscope.aliyuncs.com/compatible-mode/v1/chat/completions",
            RemoteAsrRecognizer.ResolveEndpoint("https://dashscope.aliyuncs.com/compatible-mode/v1/", RemoteAsrProtocols.Bailian));
        Assert.Equal(
            "https://dashscope-intl.aliyuncs.com/compatible-mode/v1/chat/completions",
            RemoteAsrRecognizer.ResolveEndpoint("https://dashscope-intl.aliyuncs.com/compatible-mode/v1/chat/completions", RemoteAsrProtocols.Bailian));

        var sample = """
            {
              "choices": [
                {
                  "message": {
                    "role": "assistant",
                    "content": "你好世界。",
                    "annotations": [
                      { "type": "audio_info", "language": "zh", "emotion": "neutral" }
                    ]
                  }
                }
              ]
            }
            """;
        var (text, lang) = RemoteAsrRecognizer.ParseBailianChatResponse(sample);
        Assert.Equal("你好世界。", text);
        Assert.Equal("zh", lang);
    }

    [Fact]
    public async Task Bailian_RecognizeSendsInputAudioJsonWithoutMaxTokens()
    {
        using var listener = TestHttpListener.Start(out var prefix);
        var root = prefix.TrimEnd('/');
        string? seenPath = null;
        string? seenAuth = null;
        string? seenBody = null;

        var serveTask = Task.Run(async () =>
        {
            var ctx = await listener.GetContextAsync();
            seenPath = ctx.Request.Url?.AbsolutePath;
            seenAuth = ctx.Request.Headers["Authorization"];
            using (var sr = new StreamReader(ctx.Request.InputStream, Encoding.UTF8))
                seenBody = await sr.ReadToEndAsync();
            var json = """{"choices":[{"message":{"role":"assistant","content":"测试百炼识别。","annotations":[{"type":"audio_info","language":"zh"}]}}]}""";
            var bytes = Encoding.UTF8.GetBytes(json);
            ctx.Response.StatusCode = 200;
            ctx.Response.ContentType = "application/json";
            await ctx.Response.OutputStream.WriteAsync(bytes);
            ctx.Response.Close();
        });

        var cfg = new RemoteAsrSettings
        {
            Provider = RemoteAsrPresets.Bailian,
            Protocol = RemoteAsrProtocols.Bailian,
            BaseUrl = root + "/compatible-mode/v1",
            Model = "qwen3-asr-flash",
            Language = "zh",
            FallbackToLocal = false,
        };
        var speech = Enumerable.Range(0, Recognizer.SampleRate / 2)
            .Select(i => 0.1f * MathF.Sin(2f * MathF.PI * 300f * i / Recognizer.SampleRate))
            .ToArray();

        using var http = new HttpClient();
        using var rec = new RemoteAsrRecognizer(cfg, keyReader: () => "sk-bailian-test", httpClient: http);
        var res = rec.Recognize(speech);

        await serveTask;

        Assert.Equal("测试百炼识别。", res.Text);
        Assert.Equal("zh-CN", res.Lang);
        Assert.Equal("/compatible-mode/v1/chat/completions", seenPath);
        Assert.Equal("Bearer sk-bailian-test", seenAuth);
        Assert.NotNull(seenBody);
        Assert.Contains("input_audio", seenBody);
        Assert.Contains("data:audio/wav;base64,", seenBody);
        Assert.Contains("\"language\":\"zh\"", seenBody);
        Assert.DoesNotContain("max_tokens", seenBody);
    }
}
