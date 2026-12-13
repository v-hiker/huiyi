using HuiYi.Localization;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using Velopack;
using Velopack.Locators;

namespace HuiYi.App;

/// Windows-only helper for custom/protected installation directories and cross-drive update staging.
internal static class WindowsUpdateHelper
{
    private const string GrantArg = "--grant-install-dir";
    private const string SidArg = "--grant-sid";
    private const string ErrorFileArg = "--error-file";

    public static bool TryHandleGrantArgs(string[] args, out int exitCode)
    {
        exitCode = 0;
        if (args == null || Array.IndexOf(args, GrantArg) < 0) return false;

        var dir = ArgValue(args, GrantArg);
        var sidStr = ArgValue(args, SidArg);
        var errorFile = ArgValue(args, ErrorFileArg);
        try
        {
            if (string.IsNullOrWhiteSpace(dir) || string.IsNullOrWhiteSpace(sidStr))
                throw new ArgumentException("Missing directory or user SID.");
            GrantExistingInstallAccess(dir, new SecurityIdentifier(sidStr));
            exitCode = 0;
        }
        catch (Exception ex)
        {
            exitCode = 1;
            if (!string.IsNullOrWhiteSpace(errorFile))
            {
                try { File.WriteAllText(errorFile, ex.Message, Encoding.UTF8); } catch { }
            }
        }
        return true;
    }

    public static bool IsDirectoryWritable(string? dir)
    {
        if (string.IsNullOrWhiteSpace(dir)) return false;
        try
        {
            Directory.CreateDirectory(dir);
            var probe = Path.Combine(dir, $".huiyi-write-test-{Guid.NewGuid():N}");
            File.WriteAllText(probe, "");
            File.Delete(probe);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static bool IsSameVolume(string pathA, string pathB)
    {
        try
        {
            var rootA = Path.GetPathRoot(Path.GetFullPath(pathA));
            var rootB = Path.GetPathRoot(Path.GetFullPath(pathB));
            return !string.IsNullOrEmpty(rootA) && string.Equals(rootA, rootB, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    public static bool CanApplySilentlyOnExit()
    {
        try
        {
            if (!VelopackLocator.IsCurrentSet) return true;
            var locator = VelopackLocator.Current;
            var rootDir = locator.RootAppDir;
            var pkgDir = locator.PackagesDir;
            if (string.IsNullOrWhiteSpace(rootDir) || !IsDirectoryWritable(rootDir)) return false;
            if (!string.IsNullOrWhiteSpace(pkgDir) && !IsSameVolume(rootDir, pkgDir)) return false;
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static bool PrepareRestartUpdate(VelopackAsset? readyAsset, out Action? customApplyAndExit, out string? errorMessage)
    {
        customApplyAndExit = null;
        errorMessage = null;
        try
        {
            if (!VelopackLocator.IsCurrentSet) return true;
            var locator = VelopackLocator.Current;
            var rootDir = locator.RootAppDir;
            var pkgDir = locator.PackagesDir;

            if (string.IsNullOrWhiteSpace(rootDir)
                || (IsDirectoryWritable(rootDir) && (string.IsNullOrWhiteSpace(pkgDir) || IsSameVolume(rootDir, pkgDir))))
            {
                return true;
            }

            if (!IsDirectoryWritable(rootDir))
            {
                if (!RequestElevatedGrant(rootDir, out errorMessage))
                    return false;
            }

            var targetPkgDir = Path.Combine(rootDir, "packages");
            Directory.CreateDirectory(targetPkgDir);

            string? sourcePkgPath = null;
            if (readyAsset != null && !string.IsNullOrWhiteSpace(pkgDir))
            {
                var candidate = Path.Combine(pkgDir, readyAsset.FileName);
                if (File.Exists(candidate)) sourcePkgPath = candidate;
            }
            if (sourcePkgPath == null && readyAsset != null)
            {
                var fallback = Path.Combine(targetPkgDir, readyAsset.FileName);
                if (File.Exists(fallback)) sourcePkgPath = fallback;
            }

            if (sourcePkgPath == null || readyAsset == null)
            {
                errorMessage = L.T("找不到已下载的更新安装包，请重新检查并下载。");
                return false;
            }

            var stagedPkgPath = Path.Combine(targetPkgDir, readyAsset.FileName);
            if (!string.Equals(Path.GetFullPath(sourcePkgPath), Path.GetFullPath(stagedPkgPath), StringComparison.OrdinalIgnoreCase))
            {
                File.Copy(sourcePkgPath, stagedPkgPath, overwrite: true);
            }

            var targetUpdateExe = Path.Combine(rootDir, "Update.exe");
            var sourceUpdateExe = locator.UpdateExePath;
            if (!string.IsNullOrWhiteSpace(sourceUpdateExe) && File.Exists(sourceUpdateExe)
                && !string.Equals(Path.GetFullPath(sourceUpdateExe), Path.GetFullPath(targetUpdateExe), StringComparison.OrdinalIgnoreCase))
            {
                try { File.Copy(sourceUpdateExe, targetUpdateExe, overwrite: true); } catch { }
            }

            if (!File.Exists(targetUpdateExe))
            {
                errorMessage = L.T("找不到更新程序 Update.exe，无法继续更新。");
                return false;
            }

            var currentPid = Environment.ProcessId.ToString();
            customApplyAndExit = () =>
            {
                var psi = new ProcessStartInfo(targetUpdateExe)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WorkingDirectory = rootDir,
                };
                psi.ArgumentList.Add("apply");
                psi.ArgumentList.Add("--package");
                psi.ArgumentList.Add(stagedPkgPath);
                psi.ArgumentList.Add("--waitPid");
                psi.ArgumentList.Add(currentPid);
                psi.ArgumentList.Add("--rootDir");
                psi.ArgumentList.Add(rootDir);
                psi.ArgumentList.Add("--packageDir");
                psi.ArgumentList.Add(targetPkgDir);
                Process.Start(psi);
                Environment.Exit(0);
            };
            return true;
        }
        catch (Exception ex)
        {
            Log.Debug($"updates: prepare failed ({ex.GetType().Name}) {ex.Message}");
            errorMessage = L.F("准备更新时出错：{0}", ex.Message);
            return false;
        }
    }

    private static bool RequestElevatedGrant(string rootDir, out string? errorMessage)
    {
        errorMessage = null;
        var sid = WindowsIdentity.GetCurrent().User?.Value;
        var exePath = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(sid) || string.IsNullOrWhiteSpace(exePath))
        {
            errorMessage = L.T("无法获取当前用户信息以请求安装目录写入权限。");
            return false;
        }

        var errFile = Path.Combine(Path.GetTempPath(), $"huiyi-grant-{Guid.NewGuid():N}.txt");
        var safeDir = NormalizeFullPath(rootDir);
        try
        {
            var psi = new ProcessStartInfo(exePath)
            {
                UseShellExecute = true,
                Verb = "runas",
                Arguments = $"{GrantArg} \"{safeDir}\" {SidArg} \"{sid}\" {ErrorFileArg} \"{errFile}\"",
            };
            using var proc = Process.Start(psi);
            if (proc == null)
            {
                errorMessage = L.T("无法启动管理员授权程序。");
                return false;
            }
            proc.WaitForExit();
            if (proc.ExitCode == 0 && IsDirectoryWritable(rootDir))
                return true;

            var detail = File.Exists(errFile) ? File.ReadAllText(errFile, Encoding.UTF8).Trim() : "";
            errorMessage = string.IsNullOrEmpty(detail)
                ? L.T("未能获取安装目录的写入权限。")
                : L.F("未能获取安装目录的写入权限：{0}", detail);
            return false;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            errorMessage = L.T("已取消管理员授权，未能更新受保护安装目录的写入权限。");
            return false;
        }
        catch (Exception ex)
        {
            errorMessage = L.F("请求管理员授权失败：{0}", ex.Message);
            return false;
        }
        finally
        {
            try { if (File.Exists(errFile)) File.Delete(errFile); } catch { }
        }
    }

    private static void GrantExistingInstallAccess(string rawDir, SecurityIdentifier sid)
    {
        var full = NormalizeFullPath(rawDir);
        if (!IsSafeExistingInstallDir(full))
            throw new InvalidOperationException("Target directory is not a valid HuiYi installation directory.");

        var dirRule = new FileSystemAccessRule(
            sid,
            FileSystemRights.Modify,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
            PropagationFlags.None,
            AccessControlType.Allow);

        var rootInfo = new DirectoryInfo(full);
        var rootAcl = rootInfo.GetAccessControl();
        rootAcl.AddAccessRule(dirRule);
        rootInfo.SetAccessControl(rootAcl);

        foreach (var sub in Directory.EnumerateDirectories(full, "*", SearchOption.AllDirectories))
        {
            try
            {
                var di = new DirectoryInfo(sub);
                var acl = di.GetAccessControl();
                acl.AddAccessRule(dirRule);
                di.SetAccessControl(acl);
            }
            catch { }
        }

        var fileRule = new FileSystemAccessRule(
            sid,
            FileSystemRights.Modify,
            InheritanceFlags.None,
            PropagationFlags.None,
            AccessControlType.Allow);
        foreach (var file in Directory.EnumerateFiles(full, "*", SearchOption.AllDirectories))
        {
            try
            {
                var fi = new FileInfo(file);
                var acl = fi.GetAccessControl();
                acl.AddAccessRule(fileRule);
                fi.SetAccessControl(acl);
            }
            catch { }
        }
    }

    private static bool IsSafeExistingInstallDir(string full)
    {
        if (string.IsNullOrWhiteSpace(full) || !Path.IsPathRooted(full)) return false;
        var root = Path.GetPathRoot(full)?.TrimEnd('\\');
        if (string.IsNullOrEmpty(root) || string.Equals(full, root, StringComparison.OrdinalIgnoreCase))
            return false;

        var protectedFolders = new[]
        {
            Environment.SpecialFolder.Windows,
            Environment.SpecialFolder.System,
            Environment.SpecialFolder.SystemX86,
            Environment.SpecialFolder.ProgramFiles,
            Environment.SpecialFolder.ProgramFilesX86,
            Environment.SpecialFolder.CommonProgramFiles,
            Environment.SpecialFolder.CommonProgramFilesX86,
            Environment.SpecialFolder.CommonApplicationData,
            Environment.SpecialFolder.UserProfile,
            Environment.SpecialFolder.LocalApplicationData,
            Environment.SpecialFolder.ApplicationData,
            Environment.SpecialFolder.Desktop,
            Environment.SpecialFolder.DesktopDirectory,
            Environment.SpecialFolder.MyDocuments,
        };
        foreach (var sf in protectedFolders)
        {
            var p = Environment.GetFolderPath(sf);
            if (string.IsNullOrEmpty(p)) continue;
            if (string.Equals(full, NormalizeFullPath(p), StringComparison.OrdinalIgnoreCase))
                return false;
        }

        foreach (var anchorSf in new[] { Environment.SpecialFolder.Windows, Environment.SpecialFolder.UserProfile })
        {
            var anchor = Environment.GetFolderPath(anchorSf);
            if (string.IsNullOrEmpty(anchor)) continue;
            if (NormalizeFullPath(anchor).StartsWith(full + "\\", StringComparison.OrdinalIgnoreCase))
                return false;
        }

        return File.Exists(Path.Combine(full, "Update.exe"))
            && File.Exists(Path.Combine(full, "current", "sq.version"));
    }

    private static string NormalizeFullPath(string raw)
    {
        var trimmed = raw.Trim();
        if (trimmed.Length == 2 && char.IsLetter(trimmed[0]) && trimmed[1] == ':')
            trimmed += "\\";
        return Path.GetFullPath(trimmed).TrimEnd('\\');
    }

    private static string? ArgValue(string[] args, string name)
    {
        var idx = Array.IndexOf(args, name);
        return idx >= 0 && idx + 1 < args.Length ? args[idx + 1] : null;
    }
}
