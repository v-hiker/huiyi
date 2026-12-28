using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;

namespace HuiYi.Tests;

internal static class TestInit
{
    [ModuleInitializer]
    internal static void Init()
    {
        // Test traffic must not write to the running app's debug log.
        Log.Disabled = true;
#if WINDOWS
        WindowsPlatform.EnsureRegistered();
#else
        // Never the Keychain here: it does not follow Paths.Roaming, so tests would write into the
        // real app's keys. This store does, as DPAPI does on Windows.
        AIKey.Backend ??= new FolderKeyStore();
#endif
        // The test host must never create recordings, keys or logs in the installed app's folders.
        var root = Directory.CreateTempSubdirectory("huiyi-test-host-").FullName;
        Paths.Roaming = Path.Combine(root, "roaming");
        Paths.Local = Path.Combine(root, "local");
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            try { Directory.Delete(root, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        };
    }
}

/// Keys under Paths.Roaming/keys/<id>.key like DpapiKeyStore, sealed with AES-GCM under a key made
/// once per test run: what AIKey's tests expect of a platform store (per service, never plain text).
internal sealed class FolderKeyStore : IKeyStore
{
    private static readonly byte[] Secret = RandomNumberGenerator.GetBytes(32);
    private static string FileOf(string id) => Path.Combine(Paths.Roaming, "keys", id + ".key");

    public string? Read(string providerId)
    {
        var path = FileOf(providerId);
        if (!File.Exists(path)) return null;
        var sealedBytes = File.ReadAllBytes(path);
        var plain = new byte[sealedBytes.Length - 28];
        using var aes = new AesGcm(Secret, 16);
        aes.Decrypt(sealedBytes[..12], sealedBytes[28..], sealedBytes[12..28], plain);
        return Encoding.UTF8.GetString(plain);
    }

    public bool Save(string providerId, string key)
    {
        var plain = Encoding.UTF8.GetBytes(key);
        var nonce = RandomNumberGenerator.GetBytes(12);
        var tag = new byte[16];
        var cipher = new byte[plain.Length];
        using (var aes = new AesGcm(Secret, 16)) aes.Encrypt(nonce, plain, cipher, tag);
        Directory.CreateDirectory(Path.GetDirectoryName(FileOf(providerId))!);
        File.WriteAllBytes(FileOf(providerId), [.. nonce, .. tag, .. cipher]);
        return true;
    }

    public void Remove(string providerId)
    {
        try { File.Delete(FileOf(providerId)); } catch { }
    }
}
