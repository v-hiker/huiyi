#if WINDOWS
using System.IO.Compression;
using System.Net;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using HuiYi.Audio;
using HuiYi.Speech;
using NAudio.Wave;

namespace HuiYi.Tests;

public sealed class WindowsFfmpegTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("huiyi-ffmpeg-test-");
    private const string Entry = "pinned/bin/ffmpeg.exe";
    private const string Url = "https://example.test/pinned.zip";
    private static readonly byte[] ExecutableBytes = [1, 3, 5, 7, 9];
    private static string Digest(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));

    [Fact]
    public async Task NativeWavDoesNotRequestFfmpegEvenWhenNoSpeechIsRecognized()
    {
        var wav = Path.Combine(root.FullName, "有 空格.wav");
        using (var writer = new Pcm16WavWriter(wav)) writer.Write(new float[16_000]);
        var recognizer = (Recognizer)RuntimeHelpers.GetUninitializedObject(typeof(Recognizer));
        var models = new ModelStore(Path.Combine(root.FullName, "models"));
        var error = await Assert.ThrowsAsync<MediaImportException>(() => WindowsMediaImport.Recognize(wav, recognizer,
            models, false, null, CancellationToken.None, null,
            (_, _) => throw new InvalidOperationException("The native WAV asked for FFmpeg"), null));
        Assert.Equal(MediaFailure.NoSpeech, error.Failure);
    }

    [Theory]
    [InlineData(0, false, MediaFailure.FfmpegDeclined, 1)]
    [InlineData(1, false, MediaFailure.NativeDecodeInterrupted, 0)]
    [InlineData(10, true, MediaFailure.NoSpeech, 0)]
    public async Task FallsBackOnlyForDecoderFailureBeforeSubmittingAudio(int goodReads, bool unknownDuration,
        MediaFailure expected, int expectedPrompts)
    {
        var path = Path.Combine(root.FullName, "native.test");
        File.WriteAllBytes(path, []);
        var recognizer = (Recognizer)RuntimeHelpers.GetUninitializedObject(typeof(Recognizer));
        var models = new ModelStore(Path.Combine(root.FullName, "models"));
        using var http = new HttpClient(new Handler((_, _) => throw new InvalidOperationException("Unexpected download")));
        var prompts = 0;
        var opens = 0;
        var deliveredReads = 0;
        var audio = Path.Combine(root.FullName, "discarded.wav");
        var error = await Assert.ThrowsAsync<MediaImportException>(() => WindowsMediaImport.Recognize(path, recognizer,
            models, false, null, CancellationToken.None, audio, (_, _) =>
            {
                prompts++;
                return Task.FromResult(false);
            }, null, () =>
            {
                opens++;
                return new NativeReader(goodReads, unknownDuration, () => deliveredReads++);
            }, Installer(http)));
        Assert.Equal(expected, error.Failure);
        Assert.Equal(expectedPrompts, prompts);
        Assert.Equal(2, opens); // Probe plus exactly one native decode pass.
        Assert.Equal(goodReads, deliveredReads);
        Assert.False(File.Exists(audio));
    }

    private sealed class NativeReader(int goodReads, bool unknownDuration, Action read) : WaveStream
    {
        private int reads;
        public override WaveFormat WaveFormat { get; } = new(16000, 16, 1);
        public override long Length => unknownDuration ? 0 : 32000;
        public override long Position { get; set; }
        public override int Read(byte[] buffer, int offset, int count)
        {
            if (reads++ == goodReads)
                return unknownDuration ? 0 : throw new InvalidDataException("Native decoder stopped");
            Array.Clear(buffer, offset, count);
            read();
            return count;
        }
    }

    [Fact]
    public async Task RefusalMakesNoRequestAndLeavesNothing()
    {
        using var http = new HttpClient(new Handler((_, _) => throw new InvalidOperationException("Refusal reached network")));
        var installer = Installer(http);
        var error = await Assert.ThrowsAsync<MediaImportException>(() => installer.EnsureAsync((_, _) =>
            Task.FromResult(false), null, null, CancellationToken.None));
        Assert.Equal(MediaFailure.FfmpegDeclined, error.Failure);
        Assert.Empty(root.EnumerateFileSystemInfos());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OfflineOrWrongHashLeavesNoPartialFiles(bool offline)
    {
        var bytes = Archive();
        bytes[^1] ^= 1;
        using var http = new HttpClient(new Handler((_, _) => offline
            ? throw new HttpRequestException("offline") : Task.FromResult(Response(new ByteArrayContent(bytes)))));
        var installer = Installer(http);
        var error = await Assert.ThrowsAsync<MediaImportException>(() => installer.EnsureAsync(Approve, null, null, CancellationToken.None));
        Assert.Equal(offline ? MediaFailure.FfmpegDownload : MediaFailure.FfmpegIntegrity, error.Failure);
        Assert.Empty(root.EnumerateFileSystemInfos());
    }

    [Fact]
    public async Task CancellationAfterWritingBytesRemovesStaging()
    {
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var http = new HttpClient(new Handler((_, _) => Task.FromResult(Response(new ByteArrayContent(Archive())))));
        var wrote = false;
        var progress = new InlineProgress(_ => { wrote = true; cancel.Cancel(); });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Installer(http).EnsureAsync(Approve, null, progress, cancel.Token));
        Assert.True(wrote);
        Assert.Empty(root.EnumerateFileSystemInfos());
    }

    [Fact]
    public async Task FailedStagingCleanupDoesNotLeakThePublishedExecutableHandle()
    {
        using var http = new HttpClient(new Handler((_, _) => Task.FromResult(Response(new ByteArrayContent(Archive())))));
        var installer = Installer(http);
        FileStream? occupied = null;
        var progress = new InlineProgress(_ =>
        {
            var staging = Assert.Single(root.GetDirectories(".install-*"));
            occupied ??= File.Open(Path.Combine(staging.FullName, "occupied"), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
        });
        try
        {
            await Assert.ThrowsAnyAsync<IOException>(async () =>
            {
                using var verified = await installer.EnsureAsync(Approve, null, progress, CancellationToken.None);
            });
            Assert.NotNull(occupied);
            var path = Path.Combine(root.FullName, "cache", "ffmpeg.exe");
            using var exclusive = File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        }
        finally { occupied?.Dispose(); }
    }

    [Fact]
    public async Task PublishesOnlyTheVerifiedExecutableAndRechecksItOnReuse()
    {
        var requests = 0;
        using var http = new HttpClient(new Handler((request, _) =>
        {
            Assert.Equal(Url, request.RequestUri!.AbsoluteUri);
            requests++;
            return Task.FromResult(Response(new ByteArrayContent(Archive())));
        }));
        var installer = Installer(http);
        string path;
        using (var installed = await installer.EnsureAsync(Approve, null, null, CancellationToken.None))
        {
            path = installed.Path;
            Assert.Equal(ExecutableBytes, await File.ReadAllBytesAsync(path));
        }
        using (var cached = await installer.EnsureAsync(null, null, null, CancellationToken.None))
            Assert.Equal(path, cached.Path);
        Assert.Equal(1, requests);
        Assert.Equal(path, Assert.Single(root.GetFiles("*", SearchOption.AllDirectories)).FullName);
        await File.WriteAllBytesAsync(path, new byte[ExecutableBytes.Length]);
        var error = await Assert.ThrowsAsync<MediaImportException>(() => installer.EnsureAsync((_, _) =>
            Task.FromResult(false), null, null, CancellationToken.None));
        Assert.Equal(MediaFailure.FfmpegDeclined, error.Failure);
        Assert.False(File.Exists(path));
        Assert.Equal(1, requests);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task VerifiedExecutableCannotBeWrittenOrReplacedBeforeLaunch(bool reuseCache)
    {
        using var http = new HttpClient(new Handler((_, _) => Task.FromResult(Response(new ByteArrayContent(Archive())))));
        var installer = Installer(http);
        if (reuseCache)
            (await installer.EnsureAsync(Approve, null, null, CancellationToken.None)).Dispose();
        string path;
        var replacement = Path.Combine(root.FullName, "replacement.exe");
        await File.WriteAllBytesAsync(replacement, [8, 9]);
        using (var verified = await installer.EnsureAsync(Approve, null, null, CancellationToken.None))
        {
            path = verified.Path;
            Assert.Throws<IOException>(() => File.Open(path, FileMode.Open, FileAccess.Write).Dispose());
            Assert.Throws<UnauthorizedAccessException>(() => File.Move(replacement, path, overwrite: true));
            Assert.Throws<IOException>(() => Directory.Move(Path.GetDirectoryName(path)!, Path.Combine(root.FullName, "moved")));
            Assert.Equal(ExecutableBytes, await File.ReadAllBytesAsync(path));
        }
        File.Move(replacement, path, overwrite: true);
        Assert.Equal(new byte[] { 8, 9 }, await File.ReadAllBytesAsync(path));
    }

    private WindowsFfmpeg Installer(HttpClient http)
    {
        var archive = Archive();
        return new WindowsFfmpeg(Path.Combine(root.FullName, "cache"), http,
            new(Url, archive.LongLength, Digest(archive), Entry, Digest(ExecutableBytes)));
    }

    private static byte[] Archive()
    {
        using var bytes = new MemoryStream();
        using (var zip = new ZipArchive(bytes, ZipArchiveMode.Create, leaveOpen: true))
        {
            var entry = zip.CreateEntry(Entry);
            entry.LastWriteTime = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
            using var stream = entry.Open();
            stream.Write(ExecutableBytes);
        }
        return bytes.ToArray();
    }

    private static Task<bool> Approve(long _, CancellationToken __) => Task.FromResult(true);
    private static HttpResponseMessage Response(HttpContent content) => new(HttpStatusCode.OK) { Content = content };
    private sealed class InlineProgress(Action<double> report) : IProgress<double>
    {
        public void Report(double value) => report(value);
    }
    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) => send(request, token);
    }

    public void Dispose() => root.Delete(recursive: true);
}
#endif
