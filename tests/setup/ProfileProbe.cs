using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace Mafu.Setup
{
    // Read-only verification. Run in a new process after registering the IME.
    internal static class ProfileProbe
    {
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern uint ExtractIconEx(string file, int index, out IntPtr large, out IntPtr small, uint n);

        [DllImport("user32.dll")]
        private static extern bool DestroyIcon(IntPtr icon);

        [STAThread]
        public static int Main()
        {
            Console.OutputEncoding = new UTF8Encoding(false);
            try
            {
                Console.WriteLine("TipId=" + LanguageProfile.TipId);
                if (!LanguageProfile.IsRegistered()) throw new InvalidOperationException("未注册马头输入法。");
                string name = LanguageProfile.Description();
                Console.WriteLine("Description=" + name);
                if (name != LanguageProfile.DisplayName)
                    throw new InvalidOperationException("TSF 显示名不匹配。");

                string file;
                int index;
                using (var key = Registry.LocalMachine.OpenSubKey(LanguageProfile.RegistryPath))
                {
                    if (key == null) throw new InvalidOperationException("未找到系统输入法配置。");
                    file = key.GetValue("IconFile") as string;
                    index = (int)key.GetValue("IconIndex", -1);
                }
                Console.WriteLine("IconFile=" + file);
                Console.WriteLine("IconIndex=" + index);
                if (index != 0 || !File.Exists(file))
                    throw new InvalidOperationException("图标文件不存在或索引不匹配。");

                IntPtr large, small;
                uint result = ExtractIconEx(file, index, out large, out small, 1);
                try
                {
                    if (result == 0 || result == uint.MaxValue || small == IntPtr.Zero || large == IntPtr.Zero)
                        throw new InvalidOperationException("Windows 未能读取大图标和小图标。");
                }
                finally
                {
                    if (large != IntPtr.Zero) DestroyIcon(large);
                    if (small != IntPtr.Zero && small != large) DestroyIcon(small);
                }
                Console.WriteLine("PASS TSF name and Windows Shell icon extraction.");
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(ex.Message);
                return 1;
            }
        }
    }
}
