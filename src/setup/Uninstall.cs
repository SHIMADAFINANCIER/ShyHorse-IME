using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using Mafu.Setup;

[assembly: AssemblyTitle("卸载马头输入法")]
[assembly: AssemblyProduct("马头输入法")]
internal static class Uninstall
{
    [STAThread]
    static int Main()
    {
        // Installed shortcuts first start a non-elevated, non-locking copy
        // of the wizard. The package copy already lives outside the target.
        var here = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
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
        return SetupWizard.RunUninstall();
    }
}
