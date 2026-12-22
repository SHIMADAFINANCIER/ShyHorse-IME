using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows.Forms;

[assembly: AssemblyTitle("卸载马头输入法")]
[assembly: AssemblyProduct("马头输入法")]
internal static class Uninstall
{
    [STAThread]
    static int Main()
    {
        try
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "MatouInput");
            var script = Path.Combine(dir, "Remove-Mafu.ps1");
            if (!File.Exists(script))
            {
                MessageBox.Show("没有找到已安装的马头输入法。", "马头输入法", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return 0;
            }
            var ps = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), @"WindowsPowerShell\v1.0\powershell.exe");
            var start = new ProcessStartInfo(ps, "-NoProfile -Sta -WindowStyle Hidden -ExecutionPolicy RemoteSigned -File \"" + script + "\"");
            start.WorkingDirectory = Environment.SystemDirectory;
            start.WindowStyle = ProcessWindowStyle.Hidden;
            start.UseShellExecute = true;
            start.Verb = "runas";
            Process.Start(start);
            return 0;
        }
        catch (System.ComponentModel.Win32Exception e)
        {
            if (e.NativeErrorCode != 1223)
                MessageBox.Show(e.Message, "启动卸载程序失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
    }
}
