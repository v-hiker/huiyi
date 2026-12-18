using System.Buffers;
using System.ComponentModel;
using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace HuiYi.Speech;

/// The local import fallback uses its own cache; it never runs a copy found on PATH.
internal sealed class WindowsFfmpeg(string cache, HttpClient http, WindowsFfmpeg.Package package)
{
    internal sealed record Package(string Url, long Size, string ArchiveSha256, string Entry, string ExeSha256);
    internal static readonly Package Pinned = new(
        "https://github.com/GyanD/codexffmpeg/releases/download/9.1/ffmpeg-9.1-essentials_build.zip",
        119_467_219, "b9bbbb3acece000cbeec994f856649354e52c773807841e78908374b24d658fd",
        "ffmpeg-9.1-essentials_build/bin/ffmpeg.exe", "ed8f66cb877087a96f5bbb40a2944f0e764f2ad8870d5cb647360d912e62bc07");
    private static readonly HttpClient Client = new() { Timeout = Timeout.InfiniteTimeSpan };
    private static readonly SemaphoreSlim InstallGate = new(1, 1);
    internal static WindowsFfmpeg Default => new(Path.Combine(Paths.Local, "tools", "ffmpeg-9.1"), Client, Pinned);

    internal async Task<VerifiedExecutable> EnsureAsync(Func<long, CancellationToken, Task<bool>>? consent,
        Action? downloading, IProgress<double>? progress, CancellationToken token)
    {
        await InstallGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var executable = Path.Combine(cache, "ffmpeg.exe");
            if (File.Exists(executable))
            {
                var verified = await OpenVerifiedExecutable(executable, token).ConfigureAwait(false);
                if (verified != null) return verified;
                File.Delete(executable);
            }
            var approved = consent != null && await consent(package.Size, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (!approved) throw new MediaImportException(MediaFailure.FfmpegDeclined);
            downloading?.Invoke();

            // Stage on the cache volume so publication is a single rename. Never publish the archive.
            var staging = Path.Combine(Path.GetDirectoryName(cache)!, ".install-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(staging);
            try
            {
                var archive = Path.Combine(staging, "ffmpeg.zip");
                await Download(archive, progress, token).ConfigureAwait(false);
                var stagedExe = Path.Combine(staging, "ffmpeg.exe");
                await using (var archiveFile = File.OpenRead(archive))
                {
                    if (!await MatchesHash(archiveFile, package.ArchiveSha256, token).ConfigureAwait(false))
                        throw new MediaImportException(MediaFailure.FfmpegIntegrity);
                    archiveFile.Position = 0;
                    using var zip = new ZipArchive(archiveFile, ZipArchiveMode.Read, leaveOpen: true);
                    var entry = zip.GetEntry(package.Entry) ?? throw new MediaImportException(MediaFailure.FfmpegIntegrity);
                    await using var input = entry.Open();
                    await using var output = File.Create(stagedExe);
                    await input.CopyToAsync(output, token).ConfigureAwait(false);
                }
                if (!await MatchesHash(stagedExe, package.ExeSha256, token).ConfigureAwait(false))
                    throw new MediaImportException(MediaFailure.FfmpegIntegrity);
                token.ThrowIfCancellationRequested();
                Directory.CreateDirectory(cache);
                File.Move(stagedExe, executable, overwrite: true);
            }
            finally { Directory.Delete(staging, recursive: true); }

            // Acquire the launch lock after cleanup so a cleanup failure cannot strand the handle.
            return await OpenVerifiedExecutable(executable, token).ConfigureAwait(false)
                ?? throw new MediaImportException(MediaFailure.FfmpegIntegrity);
        }
        finally { InstallGate.Release(); }
    }

    private async Task Download(string destination, IProgress<double>? progress, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromMinutes(15));
        var ct = timeout.Token;
        // Cap the stream even if the server omits Content-Length.
        var buffer = ArrayPool<byte>.Shared.Rent(128 * 1024);
        try
        {
            using var response = await http.GetAsync(package.Url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            await using var input = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            await using var output = File.Create(destination);
            long total = 0;
            var lastReported = -1.0;
            while (true)
            {
                int count;
                try { count = await input.ReadAsync(buffer.AsMemory(), ct).ConfigureAwait(false); }
                catch (IOException)
                {
                    token.ThrowIfCancellationRequested();
                    throw new MediaImportException(MediaFailure.FfmpegDownload);
                }
                if (count == 0) break;
                total += count;
                if (total > package.Size) throw new MediaImportException(MediaFailure.FfmpegIntegrity);
                await output.WriteAsync(buffer.AsMemory(0, count), ct).ConfigureAwait(false);
                var ratio = total / (double)package.Size;
                if (progress != null && (ratio - lastReported >= 0.005 || total == package.Size))
                {
                    lastReported = ratio;
                    progress.Report(ratio);
                }
            }
            if (total != package.Size) throw new MediaImportException(MediaFailure.FfmpegIntegrity);
        }
        catch (HttpRequestException)
        {
            token.ThrowIfCancellationRequested();
            throw new MediaImportException(MediaFailure.FfmpegDownload);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        { throw new MediaImportException(MediaFailure.FfmpegDownload); }
        finally { ArrayPool<byte>.Shared.Return(buffer); }
    }

    private async Task<VerifiedExecutable?> OpenVerifiedExecutable(string path, CancellationToken token)
    {
        // Read sharing permits CreateProcess but denies writes, deletion and replacement.
        var stream = File.OpenRead(path);
        try
        {
            if (await MatchesHash(stream, package.ExeSha256, token).ConfigureAwait(false))
                return new VerifiedExecutable(stream, ResolveLaunchPath(stream.SafeFileHandle));
        }
        catch
        {
            stream.Dispose();
            throw;
        }
        stream.Dispose();
        return null;
    }

    private static async Task<bool> MatchesHash(string path, string expected, CancellationToken token)
    {
        await using var stream = File.OpenRead(path);
        return await MatchesHash(stream, expected, token).ConfigureAwait(false);
    }

    private static async Task<bool> MatchesHash(Stream stream, string expected, CancellationToken token)
    {
        var hash = await SHA256.HashDataAsync(stream, token).ConfigureAwait(false);
        return Convert.ToHexString(hash).Equals(expected, StringComparison.OrdinalIgnoreCase);
    }

    // Use the path of the held file, not a mutable symlink or junction used to reach the cache.
    private static string ResolveLaunchPath(SafeFileHandle file)
    {
        var buffer = new StringBuilder(512);
        while (true)
        {
            var length = GetFinalPathNameByHandle(file, buffer, (uint)buffer.Capacity, 0);
            if (length == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
            if (length < buffer.Capacity) return buffer.ToString();
            buffer.EnsureCapacity(checked((int)length + 1));
        }
    }

    [DllImport("kernel32.dll", EntryPoint = "GetFinalPathNameByHandleW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandle(SafeFileHandle file, StringBuilder path, uint length, uint flags);

    internal sealed class VerifiedExecutable(FileStream lockedFile, string launchPath) : IDisposable
    {
        internal void CheckOpen() => ObjectDisposedException.ThrowIf(!lockedFile.CanRead, this);
        internal string Path => lockedFile.Name;
        internal string LaunchPath => launchPath;
        public void Dispose() => lockedFile.Dispose();
    }

    internal async Task<VerifiedExecutable?> TryOpenExistingAsync(CancellationToken token)
    {
        var executable = Path.Combine(cache, "ffmpeg.exe");
        if (!File.Exists(executable)) return null;
        return await OpenVerifiedExecutable(executable, token).ConfigureAwait(false);
    }

    internal static async Task<bool> TrimCopyAsync(VerifiedExecutable executable, string input, string output, double cutoffSeconds, CancellationToken token)
    {
        executable.CheckOpen();
        token.ThrowIfCancellationRequested();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(60));
        var start = new ProcessStartInfo(executable.LaunchPath)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true,
        };
        var duration = Math.Max(0.05, cutoffSeconds).ToString("F3", System.Globalization.CultureInfo.InvariantCulture);
        foreach (var arg in new[] { "-nostdin", "-y", "-hide_banner", "-loglevel", "error", "-protocol_whitelist", "file",
            "-i", Path.GetFullPath(input), "-t", duration, "-map", "0:a:0", "-vn", "-c:a", "copy", "-movflags", "+faststart", Path.GetFullPath(output) })
            start.ArgumentList.Add(arg);
        using var process = Process.Start(start);
        if (process == null) return false;
        // Do not keep stderr: it can contain the user's file name.
        var drain = process.StandardError.BaseStream.CopyToAsync(Stream.Null);
        try { await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false); }
        catch (OperationCanceledException)
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { }
            catch (Win32Exception) { }
            await process.WaitForExitAsync().ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            return false;
        }
        finally { await drain.ConfigureAwait(false); }
        token.ThrowIfCancellationRequested();
        return process.ExitCode == 0;
    }

    internal static async Task ExtractAsync(VerifiedExecutable executable, string input, string output, CancellationToken token)
    {
        executable.CheckOpen();
        token.ThrowIfCancellationRequested();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromMinutes(30));
        var start = new ProcessStartInfo(executable.LaunchPath)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true,
        };
        foreach (var arg in new[] { "-nostdin", "-n", "-hide_banner", "-loglevel", "error", "-protocol_whitelist", "file",
            "-i", Path.GetFullPath(input), "-map", "0:a:0", "-vn", "-ac", "1", "-ar", "16000", "-c:a", "pcm_s16le", "-f", "wav", output })
            start.ArgumentList.Add(arg);
        using var process = Process.Start(start) ?? throw new MediaImportException(MediaFailure.FfmpegExtraction);
        // Do not keep stderr: it can contain the user's file name.
        var drain = process.StandardError.BaseStream.CopyToAsync(Stream.Null);
        try { await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false); }
        catch (OperationCanceledException)
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { }
            catch (Win32Exception) { }
            await process.WaitForExitAsync().ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            throw new MediaImportException(MediaFailure.FfmpegExtractionTimeout);
        }
        finally { await drain.ConfigureAwait(false); }
        token.ThrowIfCancellationRequested();
        if (process.ExitCode != 0) throw new MediaImportException(MediaFailure.FfmpegExtraction);
    }
}
