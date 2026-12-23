using System;
using System.IO;
using System.Text;
using Microsoft.Win32;

namespace Mafu.Setup
{
    // Short-lived command line helper called by the install and remove scripts.
    // No executable is installed into the keyboard input path.
    internal static class ControlApp
    {
        private static string Root()
        {
            var parent = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            var normal = Path.Combine(parent, "Rime");
            string custom = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Rime\Weasel",
                "RimeUserDir", null) as string;
            if (string.IsNullOrWhiteSpace(custom)) return normal;
            string path = Environment.ExpandEnvironmentVariables(custom);
            if (!System.Text.RegularExpressions.Regex.IsMatch(path, @"^[A-Za-z]:[\\/]"))
                throw new InvalidOperationException("无法确认小狼毫的本机数据目录。");
            return Path.GetFullPath(path).TrimEnd('\\');
        }

        [STAThread]
        static int Main(string[] args)
        {
            Console.OutputEncoding = new UTF8Encoding(false);
            try
            {
                if (args.Length != 1) return 64;
                string name = args[0];
                var folder = AppDomain.CurrentDomain.BaseDirectory;
                if (name == "register")
                {
                    LanguageProfile.Register(Path.Combine(folder, "Mafu.ico"));
                    return 0;
                }
                if (name == "unregister") { LanguageProfile.Unregister(); return 0; }
                if (name == "check")
                {
                    if (LanguageProfile.Description() != LanguageProfile.DisplayName)
                        throw new InvalidOperationException("输入法名称校验失败。");
                    Console.WriteLine("Windows TSF: " + LanguageProfile.DisplayName);
                    return 0;
                }
                string root = Root();
                string reason;
                bool localOnly = RimeFiles.CanRemoveHost(root, out reason);
                if (!string.Equals(root, Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Rime"),
                        StringComparison.OrdinalIgnoreCase))
                {
                    localOnly = false;
                    reason = "小狼毫使用自定义数据目录，已保留小狼毫。";
                }
                if (name == "inspect")
                {
                    Console.WriteLine("Only default Mafu data: " + localOnly);
                    if (!localOnly) Console.WriteLine(reason);
                    return localOnly ? 0 : 3;
                }
                if (name == "clean" || name == "clean-host")
                {
                    if (!File.Exists(Path.Combine(folder, "installation.json"))) return 64;
                    RimeFiles.RemoveProfile(root, localOnly && name == "clean-host", Console.WriteLine);
                    return 0;
                }
                return 64;
            }
            catch (Exception e) { Console.Error.WriteLine(e.Message); return 64; }
        }
    }
}
