using System;
using System.Diagnostics;
using System.IO;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace Mafu.Setup
{
    // The GUI remains an ordinary desktop application. The scripts elevate
    // only the system registration/removal phases and check the account SID.
    internal sealed class WizardBackend
    {
        internal string InstalledVersion { get; private set; }
        internal bool HasWeasel { get; private set; }
        internal bool HasUserData { get; private set; }
        internal bool CanRemoveHost { get; private set; }
        internal bool CanStartTutorial { get; private set; }
        internal string HostReason { get; private set; }

        internal static readonly string Root = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "MatouInput");
        static readonly string Removal = Path.Combine(Root, "Remove-Mafu.ps1");
        const string SharedReason = "小狼毫由其他软件安装、已更新或仍有其他用户或方案在使用。";
        sealed class Installation
        {
            public string version { get; set; }
            public string owner { get; set; }
        }

        internal WizardBackend(bool remove = false)
        {
            // Match Install-Mafu.ps1: never start the tray or its WebView with an elevated token.
            using (var who = WindowsIdentity.GetCurrent())
                CanStartTutorial = !remove && !new WindowsPrincipal(who).IsInRole(WindowsBuiltInRole.Administrator);
            string state = Path.Combine(Root, "installation.json");
            InstalledVersion = "";
            if (File.Exists(state))
            {
                var json = new JavaScriptSerializer { MaxJsonLength = 1024 * 1024, RecursionLimit = 8 };
                var record = json.Deserialize<Installation>(File.ReadAllText(state, Encoding.UTF8));
                using (var who = WindowsIdentity.GetCurrent())
                    if (record == null || record.owner != who.User.Value)
                        throw new InvalidOperationException("请使用原安装账户操作马头输入法。");
                InstalledVersion = record.version ?? "";
            }
            if (remove)
            {
                if (string.IsNullOrWhiteSpace(InstalledVersion))
                    throw new InvalidOperationException("没有找到当前账户安装的马头输入法。");
                if (!File.Exists(Removal))
                    throw new InvalidOperationException("缺少卸载组件，请重新安装马头输入法后再卸载。");
            }
            foreach (string path in new[] { @"SOFTWARE\WOW6432Node\Rime\Weasel", @"SOFTWARE\Rime\Weasel" })
            using (var key = Registry.LocalMachine.OpenSubKey(path))
            {
                if (key == null) continue;
                foreach (string name in new[] { "WeaselRoot", "InstallDir" })
                {
                    string folder = key.GetValue(name) as string;
                    if (!string.IsNullOrEmpty(folder) && File.Exists(Path.Combine(folder, "WeaselDeployer.exe")))
                        HasWeasel = true;
                }
            }
            var user = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Rime");
            string custom = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Rime\Weasel", "RimeUserDir", null) as string;
            if (!string.IsNullOrWhiteSpace(custom)) user = Environment.ExpandEnvironmentVariables(custom);
            HasUserData = File.Exists(Path.Combine(user, "matou-profile.json")) ||
                File.Exists(Path.Combine(user, "matou-profile.json.bak")) ||
                File.Exists(Path.Combine(user, "matou-user.tsv"));
            HostReason = SharedReason;
            if (remove && HasWeasel)
            {
                try
                {
                    CanRemoveHost = Run(Removal, "-Preview", null);
                    if (CanRemoveHost) HostReason = "";
                    else if (Directory.Exists(Path.Combine(user, "mafu_pinyin.userdb")))
                        HostReason = "检测到普通拼音学习记录，将保留小狼毫。";
                }
                catch (Exception) { HostReason = "无法确认小狼毫为本机专用，已保留小狼毫。"; }
            }
        }

        internal void Install(string payloadRoot, bool recommended, bool startup, Action<int,string> onProgress)
        {
            string args = "-InstallWeasel -Wizard";
            if (InstalledVersion.Length == 0)
            {
                if (!recommended || HasUserData) args += " -EmptyProfile";
                if (!startup) args += " -NoStartup";
            }
            Run(Path.Combine(payloadRoot, "Install-Mafu.ps1"), args, onProgress);
        }

        internal void StartTutorial()
        {
            if (!CanStartTutorial) throw new InvalidOperationException();
            var start = new ProcessStartInfo(Path.Combine(Root, "MatouCandidates.exe"), "--tutorial") {
                WorkingDirectory = Root, UseShellExecute = false
            };
            // --tutorial may only forward a request to the existing tray. Its exit
            // code cannot tell us whether the first page was actually painted.
            string name;
            using (var who = WindowsIdentity.GetCurrent())
                name = @"Local\Matou.Candidates.tutorial-shown." + who.User.Value;
            using (var shown = new EventWaitHandle(false, EventResetMode.AutoReset, name))
            {
                shown.Reset();
                using (var process = Process.Start(start))
                {
                    if (process == null) throw new InvalidOperationException("无法启动新手教程。");
                    var timer = Stopwatch.StartNew();
                    while (timer.ElapsedMilliseconds < 15000)
                    {
                        if (shown.WaitOne(150)) return;
                        if (process.HasExited && process.ExitCode != 0) break;
                    }
                    throw new InvalidOperationException("未能确认教程已显示。");
                }
            }
        }

        internal void Remove(bool erase, bool weasel, Action<int,string> onProgress)
        {
            if (weasel && !CanRemoveHost) throw new InvalidOperationException(HostReason);
            if (InstalledVersion.Length == 0 || !File.Exists(Removal))
                throw new InvalidOperationException("没有找到当前账户安装的马头输入法。");
            Run(Removal, "-Apply" + (erase ? " -RemoveUserData" : "") + (weasel ? " -RemoveWeasel" : ""),
                onProgress);
        }

        internal static ProcessStartInfo Script(string path, string args)
        {
            if (!File.Exists(path)) throw new FileNotFoundException("安装组件不完整，请重新下载安装包。", path);
            string shell = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
            return new ProcessStartInfo(shell, "-NoProfile -NonInteractive -NoLogo -WindowStyle Hidden " +
                "-ExecutionPolicy RemoteSigned -File \"" + path + "\" " + args)
            {
                WorkingDirectory = Environment.SystemDirectory,
                UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden
            };
        }

        // Stream stage messages, drain stderr concurrently and wait for the
        // actual exit status. An interrupted worker cannot signal success.
        static bool Run(string path, string args, Action<int,string> onProgress)
        {
            var psi = Script(path, args);
            psi.RedirectStandardOutput = psi.RedirectStandardError = true;
            psi.StandardOutputEncoding = psi.StandardErrorEncoding = Encoding.UTF8;
            bool dedicated = false, completed = false;
            string failure = null;
            using (var process = Process.Start(psi))
            {
                var errors = process.StandardError.ReadToEndAsync();
                string line;
                while ((line = process.StandardOutput.ReadLine()) != null)
                {
                    if (line == "MAFU_DEDICATED") dedicated = true;
                    if (line == "MAFU_DONE") completed = true;
                    if (failure == null && line.StartsWith("MAFU_ERROR ", StringComparison.Ordinal))
                        failure = line.Substring(11);
                    if (onProgress != null && line.StartsWith("MAFU_STAGE ", StringComparison.Ordinal))
                    {
                        string[] fields = line.Split(new[] { ' ' }, 3);
                        int n;
                        if (fields.Length == 3 && int.TryParse(fields[1], out n) && n >= 0 && n <= 100)
                            onProgress(n, fields[2]);
                    }
                }
                process.WaitForExit();
                string error = errors.GetAwaiter().GetResult().Trim();
                if (process.ExitCode != 0 || !completed)
                    throw new InvalidOperationException(failure ?? (error.Length == 0 ?
                        "后台任务未正常结束，请重试。" : error.Substring(0, Math.Min(500, error.Length))));
            }
            return dedicated;
        }
    }
}
