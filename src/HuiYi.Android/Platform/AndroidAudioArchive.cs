using System.Buffers.Binary;
using HuiYi.Speech;

namespace HuiYi.App.Platform;

/// Places local recordings on the merged wall-clock timeline as a 16 kHz mono 16-bit PCM WAV.
/// Already-canonical 16 kHz mono PCM16 WAV files stream directly from disk; compressed formats
/// (.m4a, .opus) or non-16 kHz WAVs are decoded via AndroidMediaDecoder into a temporary WAV first.
public sealed class AndroidMeetingAudioMerger : IMeetingAudioMerger
{
    private const int SampleRate = Recognizer.SampleRate;
    private const int FrameBytes = sizeof(short);
    private const int WavHeaderBytes = 44;

    public string Merge(IReadOnlyList<MeetingAudioPart> parts, double durationSeconds, string stagedBasePath)
    {
        ArgumentNullException.ThrowIfNull(parts);
        if (parts.Count == 0) throw new InvalidDataException("No audio parts to merge.");

        var wav = stagedBasePath + ".wav";
        var dir = Path.GetDirectoryName(wav);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        try
        {
            using var output = new FileStream(wav, FileMode.Create, FileAccess.ReadWrite, FileShare.None, 64 * 1024);
            WriteWavHeader(output, dataBytes: 0);
            var dataBytes = Stitch(parts, durationSeconds, output);
            PatchWavHeader(output, dataBytes);
            output.Flush();
            return wav;
        }
        catch
        {
            try { if (File.Exists(wav)) File.Delete(wav); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { Log.Debug($"merge: wav cleanup skipped ({ex.GetType().Name})"); }
            throw;
        }
    }

    private static long Stitch(IReadOnlyList<MeetingAudioPart> parts, double seconds, FileStream output)
    {
        const int blockFrames = SampleRate;
        var buffer = new byte[blockFrames * FrameBytes];
        var silence = new byte[buffer.Length];
        var mix = new int[blockFrames];
        var offsets = parts.Select(p => ToFrames(p.WallOffsetSeconds)).ToArray();
        var finalFrame = Math.Max(ToFrames(seconds), offsets[^1]);
        var playing = new List<Track>();
        var next = 0;
        long totalBytesWritten = 0;

        try
        {
            // Capture can finish shortly after EndedAt. Keep those samples without moving the meeting end.
            for (long position = 0; position < finalFrame || next < parts.Count || playing.Count > 0;)
            {
                while (next < parts.Count && offsets[next] == position)
                    playing.Add(OpenTrack(parts[next++].Path));

                var boundary = next < parts.Count ? offsets[next] : long.MaxValue;
                if (position < finalFrame) boundary = Math.Min(boundary, finalFrame);
                var frames = (int)Math.Min(blockFrames, boundary - position);
                var bytes = frames * FrameBytes;
                var framesToWrite = (int)Math.Clamp(finalFrame - position, 0, frames);

                if (playing.Count == 0)
                {
                    if (framesToWrite > 0)
                    {
                        var byteCount = framesToWrite * FrameBytes;
                        output.Write(silence, 0, byteCount);
                        totalBytesWritten += byteCount;
                    }
                }
                else
                {
                    Array.Clear(mix, 0, frames);
                    for (var i = playing.Count - 1; i >= 0; i--)
                    {
                        var track = playing[i];
                        var read = track.Read(buffer, bytes);
                        framesToWrite = Math.Max(framesToWrite, read / FrameBytes);
                        for (var j = 0; j < read / FrameBytes; j++)
                            mix[j] += BinaryPrimitives.ReadInt16LittleEndian(buffer.AsSpan(j * FrameBytes));
                        if (read == bytes) continue;
                        track.Dispose();
                        playing.RemoveAt(i);
                    }

                    for (var i = 0; i < framesToWrite; i++)
                    {
                        var sample = (short)Math.Clamp(mix[i], short.MinValue, short.MaxValue);
                        BinaryPrimitives.WriteInt16LittleEndian(buffer.AsSpan(i * FrameBytes), sample);
                    }

                    var byteCount = framesToWrite * FrameBytes;
                    if (byteCount > 0)
                    {
                        output.Write(buffer, 0, byteCount);
                        totalBytesWritten += byteCount;
                    }
                }

                position += frames;
            }
        }
        finally
        {
            foreach (var track in playing) track.Dispose();
        }

        return totalBytesWritten;
    }

    private static long ToFrames(double seconds) => (long)Math.Round(Math.Max(0, seconds) * SampleRate);

    private static Track OpenTrack(string path)
    {
        if (!File.Exists(path)) throw new FileNotFoundException("Recording not found.", path);

        // Fast path: stream canonical 16 kHz mono 16-bit PCM WAV directly without MediaCodec overhead.
        if (Path.GetExtension(path).Equals(".wav", StringComparison.OrdinalIgnoreCase)
            && TryOpenCanonicalPcm16Wav(path, out var directStream, out var directBytes))
        {
            return new Track(directStream, directBytes, tempPath: null);
        }

        // Fallback: decode any compressed format (.m4a, .opus) or non-16 kHz WAV through AndroidMediaDecoder.
        var tempDir = global::Android.App.Application.Context.CacheDir?.AbsolutePath ?? Path.GetTempPath();
        var tempWav = Path.Combine(tempDir, $"huiyi-merge-{Guid.NewGuid():N}.wav");
        try
        {
            AndroidMediaDecoder.DecodeToWav(path, "", tempWav, CancellationToken.None);
            if (!TryOpenCanonicalPcm16Wav(tempWav, out var decodedStream, out var decodedBytes))
                throw new InvalidDataException("Decoded recording is not canonical PCM16 WAV.");
            return new Track(decodedStream, decodedBytes, tempPath: tempWav);
        }
        catch
        {
            try { if (File.Exists(tempWav)) File.Delete(tempWav); } catch { }
            throw;
        }
    }

    /// Opens a RIFF/WAVE file when it is 16 kHz, 1 channel, 16-bit integer PCM and positions the stream
    /// at the start of its `data` payload, returning the payload byte length.
    private static bool TryOpenCanonicalPcm16Wav(string path, out FileStream stream, out long dataBytes)
    {
        stream = null!;
        dataBytes = 0;
        FileStream? fs = null;
        try
        {
            fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024);
            if (fs.Length < WavHeaderBytes) { fs.Dispose(); return false; }

            Span<byte> riff = stackalloc byte[12];
            if (fs.Read(riff) < 12 || !riff[0..4].SequenceEqual("RIFF"u8) || !riff[8..12].SequenceEqual("WAVE"u8))
            {
                fs.Dispose();
                return false;
            }

            var hasFmt = false;
            ushort audioFormat = 0;
            ushort channels = 0;
            uint sampleRate = 0;
            ushort bitsPerSample = 0;

            Span<byte> chunkHeader = stackalloc byte[8];
            Span<byte> fmt = stackalloc byte[16];
            while (fs.Position + 8 <= fs.Length)
            {
                if (fs.Read(chunkHeader) < 8) break;
                var size = BinaryPrimitives.ReadUInt32LittleEndian(chunkHeader[4..8]);
                var id = chunkHeader[0..4];

                if (id.SequenceEqual("fmt "u8))
                {
                    if (size < 16 || fs.Position + size > fs.Length) { fs.Dispose(); return false; }
                    if (fs.Read(fmt) < 16) { fs.Dispose(); return false; }
                    audioFormat = BinaryPrimitives.ReadUInt16LittleEndian(fmt[0..2]);
                    channels = BinaryPrimitives.ReadUInt16LittleEndian(fmt[2..4]);
                    sampleRate = BinaryPrimitives.ReadUInt32LittleEndian(fmt[4..8]);
                    bitsPerSample = BinaryPrimitives.ReadUInt16LittleEndian(fmt[14..16]);
                    hasFmt = true;
                    var extra = (long)size - 16 + (size & 1);
                    if (extra > 0) fs.Seek(extra, SeekOrigin.Current);
                }
                else if (id.SequenceEqual("data"u8))
                {
                    if (!hasFmt || audioFormat != 1 || channels != 1 || sampleRate != SampleRate || bitsPerSample != 16)
                    {
                        fs.Dispose();
                        return false;
                    }
                    var available = Math.Max(0, fs.Length - fs.Position);
                    dataBytes = size > 0 ? Math.Min(size, available) : available;
                    dataBytes -= dataBytes % FrameBytes;
                    if (dataBytes <= 0)
                    {
                        fs.Dispose();
                        throw new InvalidDataException("Missing audio track");
                    }
                    stream = fs;
                    return true;
                }
                else
                {
                    var skip = (long)size + (size & 1);
                    if (fs.Position + skip > fs.Length) break;
                    fs.Seek(skip, SeekOrigin.Current);
                }
            }

            fs.Dispose();
            return false;
        }
        catch (InvalidDataException)
        {
            fs?.Dispose();
            throw;
        }
        catch
        {
            fs?.Dispose();
            return false;
        }
    }

    private static void WriteWavHeader(FileStream stream, long dataBytes)
    {
        Span<byte> header = stackalloc byte[WavHeaderBytes];
        "RIFF"u8.CopyTo(header[0..4]);
        BinaryPrimitives.WriteUInt32LittleEndian(header[4..8], (uint)Math.Min(uint.MaxValue, 36 + dataBytes));
        "WAVE"u8.CopyTo(header[8..12]);
        "fmt "u8.CopyTo(header[12..16]);
        BinaryPrimitives.WriteUInt32LittleEndian(header[16..20], 16);
        BinaryPrimitives.WriteUInt16LittleEndian(header[20..22], 1);
        BinaryPrimitives.WriteUInt16LittleEndian(header[22..24], 1);
        BinaryPrimitives.WriteUInt32LittleEndian(header[24..28], SampleRate);
        BinaryPrimitives.WriteUInt32LittleEndian(header[28..32], SampleRate * FrameBytes);
        BinaryPrimitives.WriteUInt16LittleEndian(header[32..34], FrameBytes);
        BinaryPrimitives.WriteUInt16LittleEndian(header[34..36], 16);
        "data"u8.CopyTo(header[36..40]);
        BinaryPrimitives.WriteUInt32LittleEndian(header[40..44], (uint)Math.Min(uint.MaxValue, dataBytes));
        stream.Write(header);
    }

    private static void PatchWavHeader(FileStream stream, long dataBytes)
    {
        Span<byte> size = stackalloc byte[4];
        stream.Seek(4, SeekOrigin.Begin);
        BinaryPrimitives.WriteUInt32LittleEndian(size, (uint)Math.Min(uint.MaxValue, 36 + dataBytes));
        stream.Write(size);
        stream.Seek(40, SeekOrigin.Begin);
        BinaryPrimitives.WriteUInt32LittleEndian(size, (uint)Math.Min(uint.MaxValue, dataBytes));
        stream.Write(size);
    }

    private sealed class Track(FileStream input, long remainingBytes, string? tempPath) : IDisposable
    {
        private long remaining = remainingBytes;
        private bool heard;

        public int Read(byte[] buffer, int count)
        {
            var target = (int)Math.Min(count, remaining);
            var total = 0;
            while (total < target)
            {
                var read = input.Read(buffer, total, target - total);
                if (read == 0) break;
                total += read;
            }
            if (total % FrameBytes != 0) throw new InvalidDataException("Incomplete PCM frame");
            remaining -= total;
            if (!heard && total == 0) throw new InvalidDataException("Missing audio track");
            heard = true;
            return total;
        }

        public void Dispose()
        {
            try { input.Dispose(); } catch { }
            if (tempPath != null)
            {
                try { if (File.Exists(tempPath)) File.Delete(tempPath); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                { Log.Debug($"merge: temp decode cleanup skipped ({ex.GetType().Name})"); }
            }
        }
    }
}
