using HuiYi.Localization;
using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

namespace HuiYi.Setup;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        if (SetupElevation.TryHandlePrepareArgs(args, out var exitCode))
        {
            Environment.ExitCode = exitCode;
            return;
        }
        if (SetupForm.TryHandleSilentArgs(args, out var silentExitCode))
        {
            Environment.ExitCode = silentExitCode;
            return;
        }
        L.SetLanguage("auto");
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.Run(new SetupForm());
    }
}

internal static class SetupElevation
{
    private const string PrepareArg = "--prepare-dir";
    private const string SidArg = "--grant-sid";
    private const string ErrorFileArg = "--error-file";

    public static bool IsRunningAsAdmin()
    {
        try
        {
            using var id = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }

    public static string NormalizeFullPath(string raw)
    {
        var trimmed = (raw ?? "").Trim();
        if (trimmed.Length == 2 && char.IsLetter(trimmed[0]) && trimmed[1] == ':')
            trimmed += "\\";
        return Path.GetFullPath(trimmed).TrimEnd('\\');
    }

    public static bool IsSafeDedicatedAppDir(string rawDir)
    {
        if (string.IsNullOrWhiteSpace(rawDir) || !Path.IsPathRooted(rawDir)) return false;
        string full;
        try { full = NormalizeFullPath(rawDir); }
        catch { return false; }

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
            var norm = NormalizeFullPath(p);
            if (string.Equals(full, norm, StringComparison.OrdinalIgnoreCase))
                return false;
        }

        // Reject ancestors of Windows or UserProfile (e.g. C:\Users).
        foreach (var anchorSf in new[] { Environment.SpecialFolder.Windows, Environment.SpecialFolder.UserProfile })
        {
            var anchor = Environment.GetFolderPath(anchorSf);
            if (string.IsNullOrEmpty(anchor)) continue;
            var normAnchor = NormalizeFullPath(anchor);
            if (normAnchor.StartsWith(full + "\\", StringComparison.OrdinalIgnoreCase))
                return false;
        }

        return true;
    }

    public static string NormalizeInstallDir(string raw)
    {
        var full = NormalizeFullPath(raw);
        return IsSafeDedicatedAppDir(full) ? full : Path.Combine(full + (full.EndsWith(":") ? "\\" : ""), "HuiYi");
    }

    public static void GrantUserModifyAccess(string dir, SecurityIdentifier sid, bool recursiveIfExistingInstall)
    {
        var full = NormalizeFullPath(dir);
        if (!IsSafeDedicatedAppDir(full))
            throw new InvalidOperationException("Refusing to modify ACL on a shared or system root directory.");

        Directory.CreateDirectory(full);
        var dirRule = new FileSystemAccessRule(
            sid,
            FileSystemRights.Modify,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
            PropagationFlags.None,
            AccessControlType.Allow);

        var rootAcl = Directory.GetAccessControl(full);
        rootAcl.AddAccessRule(dirRule);
        Directory.SetAccessControl(full, rootAcl);

        if (!recursiveIfExistingInstall) return;
        var hasExisting = File.Exists(Path.Combine(full, "Update.exe"))
            || File.Exists(Path.Combine(full, "current", "sq.version"));
        if (!hasExisting) return;

        foreach (var sub in Directory.EnumerateDirectories(full, "*", SearchOption.AllDirectories))
        {
            try
            {
                var acl = Directory.GetAccessControl(sub);
                acl.AddAccessRule(dirRule);
                Directory.SetAccessControl(sub, acl);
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
                var acl = File.GetAccessControl(file);
                acl.AddAccessRule(fileRule);
                File.SetAccessControl(file, acl);
            }
            catch { }
        }
    }

    public static bool TryHandlePrepareArgs(string[] args, out int exitCode)
    {
        exitCode = 0;
        if (args == null || Array.IndexOf(args, PrepareArg) < 0) return false;

        string dir = ArgValue(args, PrepareArg);
        string sidStr = ArgValue(args, SidArg);
        string errorFile = ArgValue(args, ErrorFileArg);
        try
        {
            if (string.IsNullOrWhiteSpace(dir) || string.IsNullOrWhiteSpace(sidStr))
                throw new ArgumentException("Missing install directory or user SID.");
            GrantUserModifyAccess(dir, new SecurityIdentifier(sidStr), recursiveIfExistingInstall: true);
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

    public static bool RequestElevatedPrepare(string dir, out string error, out bool cancelled)
    {
        error = null;
        cancelled = false;
        var sid = WindowsIdentity.GetCurrent().User?.Value;
        if (string.IsNullOrWhiteSpace(sid))
        {
            error = "Unable to resolve current Windows user SID.";
            return false;
        }

        var errFile = Path.Combine(Path.GetTempPath(), $"huiyi-prep-{Guid.NewGuid():N}.txt");
        var safeDir = NormalizeFullPath(dir);
        var argLine = $"{PrepareArg} \"{safeDir}\" {SidArg} \"{sid}\" {ErrorFileArg} \"{errFile}\"";
        try
        {
            using var p = Process.Start(new ProcessStartInfo(Application.ExecutablePath, argLine)
            {
                UseShellExecute = true,
                Verb = "runas",
            });
            if (p == null)
            {
                error = "Failed to start elevated setup helper.";
                return false;
            }
            p.WaitForExit();
            if (p.ExitCode == 0) return true;
            error = File.Exists(errFile) ? File.ReadAllText(errFile, Encoding.UTF8).Trim() : $"Exit code {p.ExitCode}";
            return false;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            cancelled = true;
            return false;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
        finally
        {
            try { if (File.Exists(errFile)) File.Delete(errFile); } catch { }
        }
    }

    public static string ArgValue(string[] args, string name)
    {
        var idx = Array.IndexOf(args, name);
        return idx >= 0 && idx + 1 < args.Length ? args[idx + 1] : null;
    }
}

/// One page: where to install, and an install button. The work is Velopack's Setup.exe (embedded),
/// run silently with installto; it makes the shortcuts and the Apps & features entry, and the app
/// updates itself in place afterwards.
internal sealed class SetupForm : Form
{
    private const string PackId = "HuiYi.App";
    private static readonly Color Accent = Color.FromArgb(0x11, 0x9C, 0x7A);
    private static readonly Color Ink = Color.FromArgb(0x1E, 0x22, 0x35);
    private static readonly Color Grey = Color.FromArgb(0x6B, 0x70, 0x80);

    private readonly TextBox pathBox;
    private readonly Button browseBtn;
    private readonly Button installBtn;
    private readonly Button cancelBtn;
    private readonly Label statusLabel;
    private readonly ProgressBar progress;
    private readonly string existing;

    public SetupForm()
    {
        SuspendLayout();
        var version = Assembly.GetExecutingAssembly().GetName().Version;
        Text = L.T("安装 会译");
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        Font = new Font("Microsoft YaHei UI", 9.5f);
        BackColor = Color.White;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        // Coordinates and padding below are authored at 96 DPI. Set this before the first layout
        // so Windows scales fonts and controls together on high-DPI displays.
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(560, 400);
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowOnly;

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 1, RowCount = 8,
            Padding = new Padding(28, 24, 28, 20), Margin = Padding.Empty,
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (var i = 0; i < 8; i++)
            layout.RowStyles.Add(new RowStyle(i == 6 ? SizeType.Percent : SizeType.AutoSize, i == 6 ? 100 : 0));
        var header = new TableLayoutPanel
        {
            Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty,
        };
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 72));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        var logo = new PictureBox
        {
            Image = new Icon(Icon, 64, 64).ToBitmap(), SizeMode = PictureBoxSizeMode.Zoom,
            Size = new Size(56, 56), Margin = new Padding(0, 0, 16, 0),
        };
        var heading = new TableLayoutPanel
        {
            Dock = DockStyle.Top, AutoSize = true, ColumnCount = 1, RowCount = 2, Margin = Padding.Empty,
        };
        heading.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        var titleRow = new FlowLayoutPanel
        {
            Dock = DockStyle.Top, AutoSize = true, WrapContents = true, Margin = Padding.Empty,
        };
        var title = new Label
        {
            Text = L.T("安装 会译"), Font = new Font(Font.FontFamily, 16f, FontStyle.Bold), ForeColor = Ink,
            AutoSize = true, Margin = new Padding(0, 0, 12, 0),
        };
        var versionLabel = new Label
        {
            Text = L.F("版本 {0}.{1}.{2}", version.Major, version.Minor, version.Build), ForeColor = Grey,
            AutoSize = true, Margin = new Padding(0, 9, 0, 0),
        };
        titleRow.Controls.AddRange([title, versionLabel]);
        var subtitle = new Label
        {
            Text = L.T("Windows 上的 AI 会议助手：实时字幕与翻译、AI 纪要、同声传译"),
            ForeColor = Grey, AutoSize = true, Dock = DockStyle.Top, Margin = new Padding(0, 8, 0, 0),
            MaximumSize = new Size(432, 0),
        };
        heading.Controls.Add(titleRow, 0, 0);
        heading.Controls.Add(subtitle, 0, 1);
        header.Controls.Add(logo, 0, 0);
        header.Controls.Add(heading, 1, 0);
        layout.Controls.Add(header, 0, 0);
        var where = new Label
        {
            Text = L.T("安装位置"), ForeColor = Ink, Font = new Font(Font, FontStyle.Bold),
            AutoSize = true, Margin = new Padding(0, 24, 0, 8),
        };
        layout.Controls.Add(where, 0, 1);
        existing = InstalledAt();
        var pathRow = new TableLayoutPanel
        {
            Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty,
        };
        pathRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        pathRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        pathBox = new TextBox
        {
            Text = existing ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), PackId),
            Dock = DockStyle.Fill, Margin = new Padding(0, 4, 10, 4),
        };
        browseBtn = FlatButton(L.T("浏览…"), false);
        browseBtn.AutoSize = true;
        browseBtn.MinimumSize = new Size(86, 32);
        browseBtn.Margin = Padding.Empty;
        browseBtn.Click += (_, _) => Browse();
        pathRow.Controls.Add(pathBox, 0, 0);
        pathRow.Controls.Add(browseBtn, 1, 0);
        layout.Controls.Add(pathRow, 0, 2);
        var help = new Label
        {
            Text = existing != null
                ? L.T("已经安装在这里，将覆盖安装为这个版本。要换位置，请先在 Windows「设置 › 应用」里卸载会译。")
                : L.T("程序约 300 MB；首次启动还会下载约 260 MB 的识别模型。自定义受保护目录（如 Program Files）会请求一次管理员授权配置写入权限，之后自动更新无需管理员权限。"),
            ForeColor = Grey, AutoSize = true, Dock = DockStyle.Top, Margin = new Padding(0, 10, 0, 0),
            MaximumSize = new Size(504, 0),
        };
        layout.Controls.Add(help, 0, 3);
        if (existing != null)
        {
            pathBox.ReadOnly = true;
            browseBtn.Enabled = false;
        }
        progress = new ProgressBar
        {
            Style = ProgressBarStyle.Marquee, Dock = DockStyle.Top, Height = 6,
            Margin = new Padding(0, 18, 0, 0), Visible = false,
        };
        layout.Controls.Add(progress, 0, 4);
        statusLabel = new Label
        {
            ForeColor = Grey, AutoSize = true, Dock = DockStyle.Top, Margin = new Padding(0, 10, 0, 0),
            MaximumSize = new Size(504, 0),
        };
        layout.Controls.Add(statusLabel, 0, 5);
        var actions = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill, AutoSize = true, FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false, Margin = new Padding(0, 20, 0, 0),
        };
        installBtn = FlatButton(existing != null ? L.T("更新") : L.T("安装"), true);
        installBtn.AutoSize = true;
        installBtn.MinimumSize = new Size(100, 36);
        installBtn.Margin = Padding.Empty;
        installBtn.Click += async (_, _) => await Install();
        cancelBtn = FlatButton(L.T("取消"), false);
        cancelBtn.AutoSize = true;
        cancelBtn.MinimumSize = new Size(100, 36);
        cancelBtn.Margin = new Padding(0, 0, 10, 0);
        cancelBtn.Click += (_, _) => Close();
        actions.Controls.AddRange([installBtn, cancelBtn]);
        layout.Controls.Add(actions, 0, 7);
        AcceptButton = installBtn;
        Shown += (_, _) =>
        {
            ActiveControl = installBtn;
            pathBox.SelectionStart = pathBox.Text.Length;
            pathBox.SelectionLength = 0;
        };
        CancelButton = cancelBtn;
        Controls.Add(layout);
        ResumeLayout(true);
    }

    private Button FlatButton(string text, bool primary)
    {
        var b = new Button
        {
            Text = text, FlatStyle = FlatStyle.Flat, Cursor = Cursors.Hand,
            BackColor = primary ? Accent : Color.White, ForeColor = primary ? Color.White : Ink,
        };
        b.FlatAppearance.BorderColor = primary ? Accent : Color.FromArgb(0xD5, 0xD9, 0xE3);
        b.FlatAppearance.MouseOverBackColor = primary ? Color.FromArgb(0x0E, 0x87, 0x6A) : Color.FromArgb(0xF3, 0xF5, 0xF9);
        return b;
    }

    /// Where Velopack installed it before (its Apps & features entry), if anywhere.
    private static string InstalledAt()
    {
        using var key = Registry.CurrentUser.OpenSubKey($@"Software\Microsoft\Windows\CurrentVersion\Uninstall\{PackId}");
        var dir = key?.GetValue("InstallLocation") as string;
        return dir != null && File.Exists(Path.Combine(dir, "Update.exe")) ? dir : null;
    }

    private void Browse()
    {
        using var dialog = new FolderBrowserDialog { Description = L.T("选择安装会译的文件夹"), ShowNewFolderButton = true };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        var chosen = SetupElevation.NormalizeFullPath(dialog.SelectedPath);
        // A folder with other things in it, or a shared/system/drive root, gets its own 会译 subfolder.
        var name = Path.GetFileName(chosen);
        var empty = false;
        try { empty = !Directory.EnumerateFileSystemEntries(chosen).Any(); }
        catch { empty = false; }
        pathBox.Text = SetupElevation.IsSafeDedicatedAppDir(chosen) && (empty || name.Equals("HuiYi", StringComparison.OrdinalIgnoreCase))
            ? chosen
            : SetupElevation.NormalizeInstallDir(Path.Combine(chosen + (chosen.EndsWith(":") ? "\\" : ""), "HuiYi"));
    }

    /// Can we write there without administrator rights?
    private static bool Writable(string dir)
    {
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

    private static bool IsExistingInstallWritable(string dir)
    {
        if (!Writable(dir)) return false;
        foreach (var subName in new[] { "current", "packages" })
        {
            var sub = Path.Combine(dir, subName);
            if (Directory.Exists(sub) && !Writable(sub)) return false;
        }
        return true;
    }

    private static bool HasEntries(string dir)
    {
        try { return Directory.Exists(dir) && Directory.EnumerateFileSystemEntries(dir).Any(); }
        catch { return true; }
    }

    private static bool WritableParent(string dir)
    {
        try
        {
            var parent = Path.GetDirectoryName(SetupElevation.NormalizeFullPath(dir));
            return !string.IsNullOrEmpty(parent) && Writable(parent);
        }
        catch
        {
            return false;
        }
    }

    private static void CopyDirectoryContents(string srcDir, string dstDir)
    {
        Directory.CreateDirectory(dstDir);
        foreach (var file in Directory.EnumerateFiles(srcDir))
        {
            var dest = Path.Combine(dstDir, Path.GetFileName(file));
            File.Copy(file, dest, overwrite: true);
        }
        foreach (var sub in Directory.EnumerateDirectories(srcDir))
        {
            var destSub = Path.Combine(dstDir, Path.GetFileName(sub));
            CopyDirectoryContents(sub, destSub);
        }
    }

    private static void ClearDirectoryContents(string targetDir)
    {
        if (!Directory.Exists(targetDir)) return;
        foreach (var file in Directory.EnumerateFiles(targetDir))
        {
            File.SetAttributes(file, FileAttributes.Normal);
            File.Delete(file);
        }
        foreach (var sub in Directory.EnumerateDirectories(targetDir))
        {
            ClearDirectoryContents(sub);
            File.SetAttributes(sub, FileAttributes.Normal);
            Directory.Delete(sub, recursive: false);
        }
    }

    public static bool TryHandleSilentArgs(string[] args, out int exitCode)
    {
        exitCode = 0;
        if (args == null || Array.IndexOf(args, "--silent") < 0) return false;

        L.SetLanguage("auto");
        var logPath = SetupElevation.ArgValue(args, "--log");
        void WriteErr(string msg)
        {
            try { Console.Error.WriteLine(msg); } catch { }
            if (!string.IsNullOrWhiteSpace(logPath))
            {
                try { File.AppendAllText(logPath, msg + Environment.NewLine, Encoding.UTF8); } catch { }
            }
        }

        try
        {
            var rawDir = SetupElevation.ArgValue(args, "--dir")
                ?? InstalledAt()
                ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), PackId);
            if (string.IsNullOrWhiteSpace(rawDir) || !Path.IsPathRooted(rawDir))
            {
                WriteErr("Invalid install directory.");
                exitCode = 1;
                return true;
            }
            var dir = SetupElevation.NormalizeInstallDir(rawDir);
            if (!SetupElevation.IsSafeDedicatedAppDir(dir))
            {
                WriteErr("Refusing unsafe install directory: " + dir);
                exitCode = 1;
                return true;
            }

            foreach (var p in Process.GetProcessesByName("HuiYi"))
            {
                try { p.Kill(); p.WaitForExit(5000); } catch { }
            }

            if (SetupElevation.IsRunningAsAdmin())
            {
                try
                {
                    var userSid = WindowsIdentity.GetCurrent().User;
                    if (userSid != null) SetupElevation.GrantUserModifyAccess(dir, userSid, recursiveIfExistingInstall: true);
                    SetupElevation.GrantUserModifyAccess(dir, new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid, null), recursiveIfExistingInstall: true);
                }
                catch { }
            }

            if (!IsExistingInstallWritable(dir))
            {
                WriteErr("Target directory is not writable in silent mode: " + dir);
                exitCode = 1;
                return true;
            }

            var (ok, error) = RunVelopack(dir);
            if (ok && SetupElevation.IsRunningAsAdmin())
            {
                try
                {
                    var userSid = WindowsIdentity.GetCurrent().User;
                    if (userSid != null) SetupElevation.GrantUserModifyAccess(dir, userSid, recursiveIfExistingInstall: true);
                    SetupElevation.GrantUserModifyAccess(dir, new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid, null), recursiveIfExistingInstall: true);
                }
                catch { }
            }
            if (!ok)
            {
                WriteErr("Silent install failed: " + (error ?? "unknown error"));
                exitCode = 1;
                return true;
            }

            exitCode = 0;
            return true;
        }
        catch (Exception ex)
        {
            WriteErr("Silent install exception: " + ex.Message);
            exitCode = 1;
            return true;
        }
    }

    private async Task Install()
    {
        var dir = pathBox.Text.Trim();
        if (dir.Length == 0 || !Path.IsPathRooted(dir))
        {
            MessageBox.Show(this, L.T("请选择一个完整的文件夹路径，例如 D:\\Apps\\HuiYi。"), Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        dir = SetupElevation.NormalizeInstallDir(dir);
        if (existing == null && !string.Equals(pathBox.Text.Trim(), dir, StringComparison.OrdinalIgnoreCase))
            pathBox.Text = dir;

        if (!SetupElevation.IsSafeDedicatedAppDir(dir))
        {
            MessageBox.Show(this, L.T("请选择一个独立的安装文件夹，例如 D:\\Apps\\HuiYi。"), Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        if (!IsExistingInstallWritable(dir))
        {
            var confirm = MessageBox.Show(this,
                L.F("目标文件夹需要一次性管理员授权来创建目录并配置当前用户的写入权限：\n{0}\n\n授权后将以当前用户身份安装，后续自动更新不再需要管理员权限。是否继续？", dir),
                Text, MessageBoxButtons.OKCancel, MessageBoxIcon.Question);
            if (confirm != DialogResult.OK) return;

            if (!SetupElevation.RequestElevatedPrepare(dir, out var prepError, out var cancelled))
            {
                if (!cancelled)
                {
                    MessageBox.Show(this, L.T("无法获取目标文件夹的写入权限：") + (prepError ?? ""), Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
                return;
            }
            if (!IsExistingInstallWritable(dir))
            {
                MessageBox.Show(this, L.T("授权完成后仍无法写入目标文件夹，请更换安装位置。"), Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
        }
        else if (SetupElevation.IsRunningAsAdmin())
        {
            try
            {
                var userSid = WindowsIdentity.GetCurrent().User;
                if (userSid != null) SetupElevation.GrantUserModifyAccess(dir, userSid, recursiveIfExistingInstall: true);
                SetupElevation.GrantUserModifyAccess(dir, new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid, null), recursiveIfExistingInstall: true);
            }
            catch { }
        }
        var running = Process.GetProcessesByName("HuiYi");
        if (running.Length > 0)
        {
            if (MessageBox.Show(this, "会译正在运行，安装前需要先关闭它（正在记录的会议会被中断）。\n\n现在关闭并继续吗？", Text,
                    MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
            foreach (var p in running)
            {
                try { p.Kill(); p.WaitForExit(5000); } catch { }
            }
        }

        installBtn.Enabled = cancelBtn.Enabled = browseBtn.Enabled = pathBox.Enabled = false;
        progress.Visible = true;
        statusLabel.Text = L.T("正在安装，大约需要半分钟…");
        var (ok, error) = await Task.Run(() => RunVelopack(dir));
        if (ok && SetupElevation.IsRunningAsAdmin())
        {
            try
            {
                var userSid = WindowsIdentity.GetCurrent().User;
                if (userSid != null) SetupElevation.GrantUserModifyAccess(dir, userSid, recursiveIfExistingInstall: true);
                SetupElevation.GrantUserModifyAccess(dir, new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid, null), recursiveIfExistingInstall: true);
            }
            catch { }
        }
        progress.Visible = false;
        if (!ok)
        {
            statusLabel.Text = "";
            MessageBox.Show(this, L.T("安装没有成功：") + error, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
            installBtn.Enabled = cancelBtn.Enabled = true;
            browseBtn.Enabled = pathBox.Enabled = existing == null;
            return;
        }
        statusLabel.Text = L.T("安装完成，正在打开会译…");
        var app = Path.Combine(dir, "current", "HuiYi.exe");
        try { if (File.Exists(app)) Process.Start(new ProcessStartInfo(app) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(app) }); }
        catch { }
        await Task.Delay(1200);
        Close();
    }

    private static (bool Ok, string Error) RunVelopack(string dir)
    {
        var temp = Path.Combine(Path.GetTempPath(), "HuiYi-setup-" + Guid.NewGuid().ToString("N").Substring(0, 8));
        string backupDir = null;
        try
        {
            using var payload = Assembly.GetExecutingAssembly().GetManifestResourceStream("VelopackSetup.exe");
            if (payload == null) return (false, L.T("安装包不完整（缺少程序文件），请重新下载。"));
            Directory.CreateDirectory(temp);
            var setup = Path.Combine(temp, "Setup.exe");
            using (var file = File.Create(setup)) payload.CopyTo(file);

            // When overwriting inside a read-only parent folder (e.g. Program Files), Velopack cannot
            // rename the root folder itself to a sibling rollback name; empty its contents in place
            // while keeping the folder and its ACL intact.
            if (HasEntries(dir) && !WritableParent(dir))
            {
                backupDir = Path.Combine(Path.GetTempPath(), "HuiYi-rollback-" + Guid.NewGuid().ToString("N").Substring(0, 8));
                CopyDirectoryContents(dir, backupDir);
                try
                {
                    ClearDirectoryContents(dir);
                }
                catch (Exception clearEx)
                {
                    try { ClearDirectoryContents(dir); } catch { }
                    try { CopyDirectoryContents(backupDir, dir); } catch { }
                    return (false, L.F("无法清理旧版文件，请确认没有程序占用目录：{0}", clearEx.Message));
                }
            }

            var log = Path.Combine(temp, "setup.log");
            using var p = Process.Start(new ProcessStartInfo(setup, $"--silent --installto \"{dir}\" --log \"{log}\"")
            {
                UseShellExecute = false, CreateNoWindow = true,
            });
            p.WaitForExit();
            if (p.ExitCode == 0 && File.Exists(Path.Combine(dir, "Update.exe"))) return (true, null);

            if (backupDir != null)
            {
                try { ClearDirectoryContents(dir); } catch { }
                try { CopyDirectoryContents(backupDir, dir); } catch { }
            }
            var tail = File.Exists(log) ? string.Join("\n", File.ReadAllLines(log).Reverse().Take(4).Reverse()) : "";
            return (false, L.F("安装程序返回 {0}。{1}", p.ExitCode, tail));
        }
        catch (Exception e)
        {
            if (backupDir != null)
            {
                try { ClearDirectoryContents(dir); } catch { }
                try { CopyDirectoryContents(backupDir, dir); } catch { }
            }
            return (false, e.Message);
        }
        finally
        {
            try { Directory.Delete(temp, true); } catch { }
            if (backupDir != null) { try { Directory.Delete(backupDir, true); } catch { } }
        }
    }
}
