using System.Buffers.Binary;
using System.Diagnostics;

namespace HuiYi.Audio;

/// The meeting's own recording kept on this Mac (never synced): the channels mixed and compressed to
/// AAC `.m4a` at 48 kbps (~21 MB an hour), as on Windows. macOS's own afconvert does the encoding.
public static class MacAudioArchive
{
    private const int SampleRate = 16_000;
    private const int FrameBytes = sizeof(short);

    /// Mixes channel WAVs into `<sessionFolder>/audio.m4a` (`audio.wav` when encoding fails).
    public static string? CompressToLocalArchive(string sessionFolder, string?[] wavPaths)
    {
        Directory.CreateDirectory(sessionFolder);
        var tempWav = Path.Combine(sessionFolder, "audio.tmp.wav");
        try
        {
            if (!AudioArchive.MixWavsToMonoPcm16(wavPaths, tempWav)) return null;
            var m4a = Path.Combine(sessionFolder, "audio.m4a");
            if (Encode(tempWav, m4a)) return m4a;
            var wav = Path.Combine(sessionFolder, "audio.wav");
            File.Move(tempWav, wav, overwrite: true);
            return wav;
        }
        finally
        {
            try { if (File.Exists(tempWav)) File.Delete(tempWav); } catch { }
        }
    }

    /// Places local recordings on the merged wall-clock timeline and encodes the archive once.
    public sealed class MeetingMerger : IMeetingAudioMerger
    {
        private readonly Func<string, string, bool> encodeAac;
        private readonly Func<string, string> decodeToWav16k;

        public MeetingMerger() : this(Encode, MacMediaDecoder.ToWav16k) { }

        internal MeetingMerger(Func<string, string, bool> encodeAac, Func<string, string> decodeToWav16k)
        {
            this.encodeAac = encodeAac;
            this.decodeToWav16k = decodeToWav16k;
        }

        /// Stages AAC when encoding succeeds; otherwise keeps the already written PCM WAV.
        public string Merge(IReadOnlyList<MeetingAudioPart> parts, double durationSeconds, string stagedBasePath)
        {
            var wav = stagedBasePath + ".wav";
            var m4a = stagedBasePath + ".m4a";
            try
            {
                using var output = new Pcm16WavStream(wav, SampleRate);
                Stitch(parts, durationSeconds, output);
            }
            catch
            {
                try { if (File.Exists(wav)) File.Delete(wav); } catch { }
                throw;
            }

            try
            {
                if (encodeAac(wav, m4a))
                {
                    try { File.Delete(wav); }
                    catch (Exception delEx) when (delEx is IOException or UnauthorizedAccessException)
                    { Log.Debug($"merge: wav cleanup skipped ({delEx.GetType().Name})"); }
                    return m4a;
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Log.Debug($"merge: AAC unavailable ({ex.GetType().Name}), keeping WAV fallback");
                try { if (File.Exists(m4a)) File.Delete(m4a); }
                catch (Exception delEx) when (delEx is IOException or UnauthorizedAccessException)
                { Log.Debug($"merge: m4a cleanup skipped ({delEx.GetType().Name})"); }
            }
            return wav;
        }

        private void Stitch(IReadOnlyList<MeetingAudioPart> parts, double seconds, Pcm16WavStream output)
        {
            const int blockFrames = SampleRate;
            var buffer = new byte[blockFrames * FrameBytes];
            var silence = new byte[buffer.Length];
            var mix = new int[blockFrames];
            var offsets = parts.Select(p => ToFrames(p.WallOffsetSeconds)).ToArray();
            var finalFrame = Math.Max(ToFrames(seconds), offsets[^1]);
            // Part starts are chronological; open listeners only when their first frame is due.
            var playing = new List<Track>();
            var next = 0;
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
                    if (playing.Count == 0) output.WritePcm16(silence.AsSpan(0, framesToWrite * FrameBytes));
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
                        output.WritePcm16(buffer.AsSpan(0, framesToWrite * FrameBytes));
                    }
                    position += frames;
                }
            }
            finally
            {
                foreach (var track in playing) track.Dispose();
            }
        }

        private static long ToFrames(double seconds) => (long)Math.Round(seconds * SampleRate);

        private Track OpenTrack(string path)
        {
            if (Path.GetExtension(path).Equals(".wav", StringComparison.OrdinalIgnoreCase) &&
                TryOpenPcm16kWav(path, out var directStream, out var directBytes))
            {
                return new Track(directStream, directBytes, tempPath: null);
            }
            var decoded = decodeToWav16k(path);
            try
            {
                if (!TryOpenPcm16kWav(decoded, out var stream, out var dataBytes))
                    throw new InvalidDataException("Decoded WAV is not 16 kHz mono PCM16");
                return new Track(stream, dataBytes, tempPath: decoded);
            }
            catch
            {
                try { if (File.Exists(decoded)) File.Delete(decoded); } catch { }
                throw;
            }
        }

        private sealed class Track(FileStream stream, long remainingBytes, string? tempPath) : IDisposable
        {
            private long remaining = remainingBytes;
            private bool heard;

            public int Read(byte[] buffer, int count)
            {
                var want = (int)Math.Min(count, remaining);
                var total = 0;
                while (total < want)
                {
                    var read = stream.Read(buffer, total, want - total);
                    if (read == 0) break;
                    total += read;
                }
                remaining -= total;
                if (total % FrameBytes != 0) throw new InvalidDataException("Incomplete PCM frame");
                if (!heard && total == 0) throw new InvalidDataException("Missing audio track");
                heard = true;
                return total;
            }

            public void Dispose()
            {
                stream.Dispose();
                if (tempPath != null)
                {
                    try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
                }
            }
        }
    }

    internal static bool TryOpenPcm16kWav(string path, out FileStream stream, out long dataBytes)
    {
        stream = null!;
        dataBytes = 0;
        FileStream? opened = null;
        try
        {
            opened = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (!TryReadWavLayout(opened, out var isPcm16kMono, out var dataOffset, out var length) || !isPcm16kMono)
            {
                opened.Dispose();
                return false;
            }
            opened.Position = dataOffset;
            stream = opened;
            dataBytes = length;
            return true;
        }
        catch
        {
            opened?.Dispose();
            return false;
        }
    }

    internal static bool TryReadWavLayout(Stream stream, out bool isPcm16kMono, out long dataOffset, out long dataBytes)
    {
        isPcm16kMono = false;
        dataOffset = 0;
        dataBytes = 0;
        Span<byte> header = stackalloc byte[12];
        if (stream.Read(header) < 12) return false;
        if (!header[0..4].SequenceEqual("RIFF"u8) || !header[8..12].SequenceEqual("WAVE"u8)) return false;

        var hasFmt = false;
        var hasData = false;
        Span<byte> chunk = stackalloc byte[8];
        Span<byte> fmt = stackalloc byte[16];
        while (stream.Position + 8 <= stream.Length)
        {
            if (stream.Read(chunk) < 8) break;
            var size = BinaryPrimitives.ReadUInt32LittleEndian(chunk[4..8]);
            var payloadPos = stream.Position;
            if (chunk[0..4].SequenceEqual("fmt "u8) && size >= 16)
            {
                if (stream.Read(fmt) < 16) return false;
                var format = BinaryPrimitives.ReadUInt16LittleEndian(fmt[0..2]);
                var channels = BinaryPrimitives.ReadUInt16LittleEndian(fmt[2..4]);
                var rate = BinaryPrimitives.ReadUInt32LittleEndian(fmt[4..8]);
                var bits = BinaryPrimitives.ReadUInt16LittleEndian(fmt[14..16]);
                isPcm16kMono = format == 1 && channels == 1 && rate == SampleRate && bits == 16;
                hasFmt = true;
            }
            else if (chunk[0..4].SequenceEqual("data"u8))
            {
                dataOffset = payloadPos;
                dataBytes = Math.Min(size, Math.Max(0, stream.Length - payloadPos));
                hasData = true;
                if (hasFmt) break;
            }
            var nextPos = payloadPos + size + (size & 1);
            if (nextPos > stream.Length) break;
            stream.Position = nextPos;
        }
        return hasFmt && hasData;
    }

    private sealed class Pcm16WavStream : IDisposable
    {
        private const int HeaderBytes = 44;
        private readonly FileStream stream;
        private long dataBytes;
        private bool disposed;

        public Pcm16WavStream(string path, int sampleRate)
        {
            stream = new FileStream(path, FileMode.Create, FileAccess.ReadWrite, FileShare.None);
            try
            {
                Span<byte> header = stackalloc byte[HeaderBytes];
                "RIFF"u8.CopyTo(header[0..4]);
                BinaryPrimitives.WriteUInt32LittleEndian(header[4..8], 36);
                "WAVE"u8.CopyTo(header[8..12]);
                "fmt "u8.CopyTo(header[12..16]);
                BinaryPrimitives.WriteUInt32LittleEndian(header[16..20], 16);
                BinaryPrimitives.WriteUInt16LittleEndian(header[20..22], 1);
                BinaryPrimitives.WriteUInt16LittleEndian(header[22..24], 1);
                BinaryPrimitives.WriteUInt32LittleEndian(header[24..28], (uint)sampleRate);
                BinaryPrimitives.WriteUInt32LittleEndian(header[28..32], (uint)(sampleRate * FrameBytes));
                BinaryPrimitives.WriteUInt16LittleEndian(header[32..34], FrameBytes);
                BinaryPrimitives.WriteUInt16LittleEndian(header[34..36], 16);
                "data"u8.CopyTo(header[36..40]);
                BinaryPrimitives.WriteUInt32LittleEndian(header[40..44], 0);
                stream.Write(header);
            }
            catch
            {
                stream.Dispose();
                throw;
            }
        }

        public void WritePcm16(ReadOnlySpan<byte> frames)
        {
            if (frames.IsEmpty) return;
            stream.Write(frames);
            dataBytes += frames.Length;
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            try
            {
                Span<byte> size = stackalloc byte[4];
                stream.Seek(4, SeekOrigin.Begin);
                BinaryPrimitives.WriteUInt32LittleEndian(size, (uint)Math.Min(uint.MaxValue, 36 + dataBytes));
                stream.Write(size);
                stream.Seek(40, SeekOrigin.Begin);
                BinaryPrimitives.WriteUInt32LittleEndian(size, (uint)Math.Min(uint.MaxValue, dataBytes));
                stream.Write(size);
            }
            finally
            {
                stream.Dispose();
            }
        }
    }

    private static bool Encode(string wav, string m4a)
    {
        try
        {
            var start = new ProcessStartInfo("/usr/bin/afconvert")
            {
                ArgumentList = { "-f", "m4af", "-d", "aac", "-b", "48000", wav, m4a },
                UseShellExecute = false,
            };
            using var p = Process.Start(start)!;
            if (!p.WaitForExit((int)TimeSpan.FromMinutes(5).TotalMilliseconds))
            {
                try { p.Kill(); } catch (InvalidOperationException) { }
                p.WaitForExit(5000);
                // Use the same incomplete-output cleanup as any other encoder failure.
                throw new TimeoutException("afconvert timed out");
            }
            if (p.ExitCode == 0 && File.Exists(m4a) && new FileInfo(m4a).Length > 128) return true;
            Log.Debug($"audio: afconvert exit {p.ExitCode}, keeping WAV");
        }
        catch (Exception e)
        {
            Log.Debug($"audio: afconvert unavailable ({e.GetType().Name}), keeping WAV");
        }
        try { if (File.Exists(m4a)) File.Delete(m4a); } catch { }
        return false;
    }
}
