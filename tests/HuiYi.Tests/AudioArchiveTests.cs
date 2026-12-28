using HuiYi.Audio;
using Xunit;

namespace HuiYi.Tests;

public sealed class AudioArchiveTests
{
    [Theory]
    [InlineData("  项目<周>:会/\\|?*\". ..\t  ", ".m4a", "项目周会")]
    [InlineData("CON", ".opus", "CON")]
    [InlineData("aux.Report", ".m4a", "_aux.Report")]
    [InlineData("LPT².计划", ".wav", "_LPT².计划")]
    [InlineData("a<b>c:d\"e/f\\g|h?i*j\u001fk", ".m4a", "abcdefghijk")]
    public void RecordingNameUsesLocalStartAndKeepsArchiveExtension(string title, string extension, string clean)
    {
        var local = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Local);
        Assert.Equal($"{clean}_2026-01-02{extension}",
            RecordingBackup.SuggestedFileName(local.ToUniversalTime(), title, "audio" + extension));
    }

    [Fact]
    public void RecordingNameTruncatesWithoutSplittingUnicodeCharacters()
    {
        var local = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Local);
        var title = new string('A', 99);
        Assert.Equal($"{title}_2026-01-02.wav", RecordingBackup.SuggestedFileName(local, title + "🎙️会议", "audio.wav"));
    }

    [Theory]
    [InlineData(".m4a")]
    [InlineData(".wav")]
    [InlineData(".opus")]
    public void SaveOneArchiveCopiesBytesWithoutTouchingTheMeeting(string extension)
    {
        var dir = Directory.CreateTempSubdirectory("HuiYi-export-test-");
        try
        {
            var folder = dir.CreateSubdirectory("meeting").FullName;
            var source = Path.Combine(folder, "audio" + extension);
            var other = Path.Combine(folder, "session.json");
            var bytes = Enumerable.Range(0, 128).Select(i => (byte)i).ToArray();
            File.WriteAllBytes(source, bytes);
            File.WriteAllText(other, "synthetic meeting marker");
            var archive = AudioArchive.FindAudioFile(folder)!;
            var destination = Path.Combine(dir.FullName, RecordingBackup.SuggestedFileName(DateTime.Now, "合成会议", archive));
            File.WriteAllBytes(destination, [42]);
            var written = File.GetLastWriteTimeUtc(source);

            Assert.Throws<IOException>(() => RecordingBackup.SaveCopies(folder, [(archive, source)]));
            RecordingBackup.SaveCopies(folder, [(archive, destination)]);

            Assert.Equal(bytes, File.ReadAllBytes(destination));
            Assert.Equal(bytes, File.ReadAllBytes(source));
            Assert.Equal(written, File.GetLastWriteTimeUtc(source));
            Assert.Equal("synthetic meeting marker", File.ReadAllText(other));
            Assert.Equal(new[] { destination }, Directory.GetFiles(dir.FullName));
        }
        finally { dir.Delete(recursive: true); }
    }

    [Fact]
    public void MeetingRecordingBackupSavesEveryArchiveOutsideTheMeetingDirectory()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"会译 另存-{Guid.NewGuid():N}");
        var store = new SessionStore(Path.Combine(dir, "meetings"));
        var meeting = store.Begin();
        store.Mutate(meeting.Id, s => s.Lines.Add(new TranscriptLine { Id = "l1", Speaker = "them", Src = "录音另存测试" }));
        store.End();
        var folder = store.SessionFolder(meeting.Id);
        var nested = Path.Combine(folder, "nested");
        Directory.CreateDirectory(nested);
        try
        {
            var wav = Path.Combine(folder, "audio.wav");
            using (var writer = new Pcm16WavWriter(wav)) writer.Write(new float[16000]);
            var m4a = Path.Combine(folder, "audio.m4a");
            File.WriteAllBytes(m4a, Enumerable.Range(0, 128).Select(i => (byte)i).ToArray());
            Assert.Equal(new[] { m4a, wav }, AudioArchive.FindAudioFiles(folder));

            var savedWav = Path.Combine(dir, "saved.wav");
            var savedM4a = Path.Combine(dir, "saved.m4a");
            Assert.False(RecordingBackup.DestinationsAreOutside(folder, [Path.Combine(nested, "bad.wav")]));
            Assert.False(RecordingBackup.DestinationsAreOutside(folder, [savedWav, savedWav.ToUpperInvariant()]));
            Assert.Throws<IOException>(() => RecordingBackup.SaveCopies(folder, [(wav, Path.Combine(nested, "bad.wav"))]));
            Assert.Throws<FileNotFoundException>(() => RecordingBackup.SaveCopies(folder, [(Path.Combine(folder, "missing.wav"), savedWav)]));
            Assert.True(File.Exists(wav));
            Assert.True(File.Exists(m4a));
            Assert.False(File.Exists(savedWav));
            RecordingBackup.SaveCopies(folder, [(m4a, savedM4a), (wav, savedWav)]);
            var wavBytes = File.ReadAllBytes(wav);
            var m4aBytes = File.ReadAllBytes(m4a);
            store.Delete(meeting.Id);
            Assert.False(Directory.Exists(folder));
            Assert.Equal(wavBytes, File.ReadAllBytes(savedWav));
            Assert.Equal(m4aBytes, File.ReadAllBytes(savedM4a));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void NewRecordingFollowsGeneratedAndExplicitTitlesWithoutRenamingLegacyRecordings()
    {
        var root = Directory.CreateTempSubdirectory("HuiYi-named-recording-");
        try
        {
            var store = new SessionStore(root.FullName);
            var session = store.Begin();
            store.Mutate(session.Id, s => s.Lines.Add(new TranscriptLine { Id = "1", Src = "测试" }));
            store.End();
            var folder = store.SessionFolder(session.Id);
            var localDate = session.StartedAt.ToLocalTime().ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
            var legacy = Path.Combine(folder, "audio.opus");
            File.WriteAllBytes(legacy, [.. Enumerable.Repeat((byte)43, 100)]);
            var expected = session.SuggestedFileName(".wav");

            var archive = store.ArchiveRecording(session.Id, [], (staging, _) =>
            {
                var wav = Path.Combine(staging, "audio.wav");
                using var writer = new Pcm16WavWriter(wav);
                writer.Write(new float[128]);
                return wav;
            });
            Assert.Equal(expected, Path.GetFileName(archive));
            store.SetHasAudio(session.Id, true);

            store.SetNotes(session.Id, new MeetingNotes { Title = "评审", Final = true });
            var generated = Path.Combine(folder, $"评审_{localDate}.wav");
            Assert.False(File.Exists(archive));
            Assert.True(File.Exists(generated));

            var occupied = Path.Combine(folder, $"评审 1月2日_{localDate}.wav");
            File.WriteAllText(occupied, "Keep me");
            store.Rename(session.Id, "评审 1月2日");
            var renamed = Path.Combine(folder, $"评审 1月2日_{localDate} (2).wav");
            Assert.False(File.Exists(generated));
            Assert.Equal("Keep me", File.ReadAllText(occupied));
            Assert.Equal(new[] { legacy, renamed }, AudioArchive.FindAudioFiles(folder));

            // Retention uses each recording's age, not the playback order.
            File.SetLastWriteTimeUtc(legacy, DateTime.UtcNow.AddDays(-40));
            Assert.Equal(1, AudioArchive.PruneExpired(store, 30));
            Assert.False(File.Exists(legacy));
            Assert.True(store.Snapshot(session.Id)!.HasAudio);
            Assert.Equal(renamed, AudioArchive.FindAudioFile(folder));
        }
        finally { root.Delete(recursive: true); }
    }

#if !WINDOWS
    /// A Mac (or Linux) folder reached through a symbolic link is still the meeting folder: a copy
    /// saved "beside" it through the link would be deleted with the meeting.
    [Fact]
    public void DestinationThroughALinkIntoTheMeetingFolderIsRefused()
    {
        var dir = Directory.CreateTempSubdirectory("HuiYi-link-test-");
        try
        {
            var folder = dir.CreateSubdirectory("meeting").FullName;
            var link = Path.Combine(dir.FullName, "shortcut");
            Directory.CreateSymbolicLink(link, folder);
            var source = Path.Combine(folder, "audio.m4a");
            File.WriteAllBytes(source, Enumerable.Range(0, 128).Select(i => (byte)i).ToArray());

            Assert.False(RecordingBackup.DestinationsAreOutside(folder, [Path.Combine(link, "copy.m4a")]));
            Assert.Throws<IOException>(() => RecordingBackup.SaveCopies(folder, [(source, Path.Combine(link, "copy.m4a"))]));
            Assert.False(File.Exists(Path.Combine(folder, "copy.m4a")));
            Assert.True(RecordingBackup.DestinationsAreOutside(folder, [Path.Combine(dir.FullName, "copy.m4a")]));
            Assert.Equal(RecordingBackup.FollowLinks(folder), RecordingBackup.FollowLinks(link));
        }
        finally { dir.Delete(recursive: true); }
    }
#endif

    [Fact]
    public void FindAudioFile_PrefersM4aAndFallsBackToWav()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"会译 录音-{Guid.NewGuid():N}");
        Assert.Null(AudioArchive.FindAudioFile(dir));
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllBytes(Path.Combine(dir, "unrelated.wav"), new byte[100]);
            var m4a = Path.Combine(dir, "audio.m4a");
            var wav = Path.Combine(dir, "audio.wav");
            File.WriteAllBytes(m4a, new byte[44]);
            Assert.Null(AudioArchive.FindAudioFile(dir));

            using (var writer = new Pcm16WavWriter(wav, 16000)) writer.Write(new float[128]);
            Assert.Equal(wav, AudioArchive.FindAudioFile(dir));
            // The resolver checks size and preference; decoding is handled by the player.
            File.WriteAllBytes(m4a, new byte[100]);
            Assert.Equal(m4a, AudioArchive.FindAudioFile(dir));
            File.Delete(m4a);
            File.Delete(wav);
            Assert.Null(AudioArchive.FindAudioFile(dir));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void MixWavsToMonoPcm16_CombinesTwoChannels_AndPruneExpiredDeletesOldAudio()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"huiyi-audio-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(dir);
            var wavA = Path.Combine(dir, "a.wav");
            var wavB = Path.Combine(dir, "b.wav");
            var mixed = Path.Combine(dir, "mixed.wav");

            using (var w0 = new Pcm16WavWriter(wavA, 16000)) w0.Write(Enumerable.Repeat(0.4f, 1600).ToArray());
            using (var w1 = new Pcm16WavWriter(wavB, 16000)) w1.Write(Enumerable.Repeat(0.4f, 1600).ToArray());

            Assert.True(AudioArchive.MixWavsToMonoPcm16([wavA, wavB], mixed));
            Assert.True(File.Exists(mixed));
            Assert.Equal(44 + 1600 * 2, new FileInfo(mixed).Length);

            // Verify PruneExpired removes aged audio files and resets HasAudio.
            var store = new SessionStore(Path.Combine(dir, "store"));
            var s = store.Begin();
            store.Mutate(s.Id, x => x.Lines.Add(new TranscriptLine { Id = "l1", T = 1, Speaker = "them", Src = "测试回听" }));
            store.End();

            var sessionAudio = Path.Combine(store.SessionFolder(s.Id), "audio.wav");
            File.Copy(mixed, sessionAudio, overwrite: true);
            store.SetHasAudio(s.Id, true);
            Assert.Equal(sessionAudio, AudioArchive.FindAudioFile(store.SessionFolder(s.Id)));

            File.SetLastWriteTimeUtc(sessionAudio, DateTime.UtcNow.AddDays(-40));
            var pruned = AudioArchive.PruneExpired(store, retentionDays: 30);
            Assert.Equal(1, pruned);
            Assert.Null(AudioArchive.FindAudioFile(store.SessionFolder(s.Id)));
            Assert.False(store.Snapshot(s.Id)!.HasAudio);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public void TrimWavAfter_TrimsPcm16ExactDurationAndWalksExtraChunks()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"huiyi-trim-wav-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(dir);
            var wav = Path.Combine(dir, "four-seconds.wav");
            var samples = Enumerable.Range(0, 16000 * 4).Select(i => MathF.Sin(i * 0.05f) * 0.3f).ToArray();
            using (var w = new Pcm16WavWriter(wav, 16000)) w.Write(samples);

            var trimmed = Path.Combine(dir, "trimmed.wav");
            Assert.True(AudioArchive.TrimWavAfter(wav, trimmed, 1.5));
            Assert.Equal(44 + 24000 * 2, new FileInfo(trimmed).Length);
            var origBytes = File.ReadAllBytes(wav);
            var trimmedBytes = File.ReadAllBytes(trimmed);
            Assert.Equal(origBytes[44..(44 + 24000 * 2)], trimmedBytes[44..]);

            // Craft a WAV with an extra odd-sized LIST chunk between fmt and data.
            var withList = Path.Combine(dir, "with-list.wav");
            var extraPayload = "INFO1"u8.ToArray(); // 5 bytes -> 1 byte padding
            using (var fs = File.Create(withList))
            {
                var fmt = origBytes[12..36]; // "fmt " + size + 16 bytes
                var dataLen = (uint)(samples.Length * 2);
                var riffSize = (uint)(4 + fmt.Length + 8 + extraPayload.Length + 1 + 8 + dataLen);
                Span<byte> h = stackalloc byte[12];
                "RIFF"u8.CopyTo(h[0..4]);
                System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(h[4..8], riffSize);
                "WAVE"u8.CopyTo(h[8..12]);
                fs.Write(h);
                fs.Write(fmt);
                Span<byte> lh = stackalloc byte[8];
                "LIST"u8.CopyTo(lh[0..4]);
                System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(lh[4..8], (uint)extraPayload.Length);
                fs.Write(lh);
                fs.Write(extraPayload);
                fs.WriteByte(0); // RIFF odd-size pad byte
                fs.Write(origBytes[36..]);
            }

            var trimmedFromList = Path.Combine(dir, "trimmed-list.wav");
            Assert.True(AudioArchive.TrimWavAfter(withList, trimmedFromList, 1.5));
            Assert.Equal(trimmedBytes, File.ReadAllBytes(trimmedFromList));
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }
}
