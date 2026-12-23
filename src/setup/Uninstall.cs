using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows.Forms;
using Mafu.Setup;

[assembly: AssemblyTitle("卸载马头输入法")]
[assembly: AssemblyProduct("马头输入法")]
internal static class Uninstall
{
    // A downloaded copy must use the installed version's own UI and script
    // protocol. In particular, 0.6 does not support the newer -Apply switch.
    static int LaunchInstalled()
    {
        const string incomplete = "卸载组件缺失或与安装记录不符，请先修复安装。";
        try
        {
            string root = WizardBackend.Root;
            string exe = Path.Combine(root, "Uninstall.exe");
            string state = Path.Combine(root, "installation.json");
            if (!Path.IsPathRooted(root) || !File.Exists(state))
                throw new InvalidOperationException("没有找到已安装的马头输入法。");
            for (var dir = new DirectoryInfo(root); dir != null; dir = dir.Parent)
                if ((dir.Attributes & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidOperationException("安装目录包含链接，已停止卸载。");
            foreach (var file in new[] { state, exe, Path.Combine(root, "Remove-Mafu.ps1"), Path.Combine(root, "Common.ps1") })
                if (!File.Exists(file) || (File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidOperationException(incomplete);
            if (new FileInfo(state).Length > 1024 * 1024) throw new InvalidOperationException(incomplete);

            // Validate the installation owner without invoking a version-specific preview.
            Version version;
            var info = FileVersionInfo.GetVersionInfo(exe);
            if (!Version.TryParse(new WizardBackend().InstalledVersion, out version) ||
                info.ProductName != "马头输入法" || info.FileDescription != "卸载马头输入法" ||
                info.OriginalFilename != "Uninstall.exe" ||
                info.FileVersion != new Version(version.Major, version.Minor, Math.Max(0, version.Build), 0).ToString())
                throw new InvalidOperationException(incomplete);
            using (var process = Process.Start(new ProcessStartInfo(exe) {
                UseShellExecute = false, WorkingDirectory = Environment.SystemDirectory
            }))
                if (process == null) throw new InvalidOperationException("无法启动已安装的卸载向导。");
            return 0;
        }
        catch (Exception e)
        {
            MessageBox.Show(e is InvalidOperationException ? e.Message : incomplete,
                "卸载马头输入法", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return 1;
        }
    }

    [STAThread]
    static int Main()
    {
        // The installed entry uses -Launch to create Matou-Uninstall-<guid>.exe.
        // Only the external Uninstall.exe forwards, never that temporary copy.
        string location = Assembly.GetExecutingAssembly().Location;
        var here = Path.GetDirectoryName(location);
        if (string.Equals(here, WizardBackend.Root, StringComparison.OrdinalIgnoreCase))
        {
            var script = Path.Combine(WizardBackend.Root, "Remove-Mafu.ps1");
            if (File.Exists(script))
            {
                try
                {
                    using (Process.Start(WizardBackend.Script(script, "-Launch"))) { }
                    return 0;
                }
                catch (System.ComponentModel.Win32Exception) { }
            }
        }
        else if (string.Equals(Path.GetFileName(location), "Uninstall.exe", StringComparison.OrdinalIgnoreCase))
            return LaunchInstalled();
        return SetupWizard.RunUninstall();
    }
}
