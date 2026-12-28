namespace HuiYi.Tests;

[Collection("AI key store")]
public sealed class ImportPreferencesTests
{
    [Fact]
    public void ArchiveEchoIsOnByDefaultAndCanBeTurnedOffPersistently()
    {
        var roaming = Paths.Roaming;
        var root = Directory.CreateTempSubdirectory("huiyi-archive-settings-").FullName;
        Paths.Roaming = root;
        try
        {
            File.WriteAllText(Path.Combine(root, "settings.json"), "{\"keepAudio\":true}");
            var settings = AppSettings.Load();
            Assert.True(settings.ReduceArchiveEcho);

            settings.ReduceArchiveEcho = false;
            settings.Save();
            var loaded = AppSettings.Load();
            Assert.False(loaded.ReduceArchiveEcho);
            Assert.True(loaded.KeepAudio);
        }
        finally
        {
            Paths.Roaming = roaming;
            Directory.Delete(root, recursive: true);
        }
    }
}
