using System;
using System.IO;
using System.IO.Compression;
using System.Security.AccessControl;
using System.Security.Principal;

namespace Mafu.Setup
{
    // Extract the embedded distribution only after the user has confirmed.
    // The registration child may elevate, so stages are private to this user,
    // Administrators and SYSTEM even if TEMP points at a shared directory.
    internal static class WizardPayload
    {
        internal static void WithFiles(Stream package, Action<string> install)
        {
            if (package == null) throw new InvalidDataException("安装包缺少程序文件，请重新下载安装包。");
            string temp = Path.GetFullPath(Path.GetTempPath());
            string root = Path.Combine(temp, "ShyHorse-" + Guid.NewGuid().ToString("N"));
            var acl = new DirectorySecurity();
            acl.SetAccessRuleProtection(true, false);
            using (var who = WindowsIdentity.GetCurrent())
            {
                foreach (var sid in new[] {
                    who.User, new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
                    new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null)
                })
                    acl.AddAccessRule(new FileSystemAccessRule(sid, FileSystemRights.FullControl,
                        InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                        PropagationFlags.None, AccessControlType.Allow));
            }
            if (Directory.Exists(root) || File.Exists(root)) throw new IOException("安装临时目录已被占用。");
            Directory.CreateDirectory(root, acl);
            try
            {
                using (var archive = new ZipArchive(package, ZipArchiveMode.Read, true))
                {
                    foreach (ZipArchiveEntry entry in archive.Entries)
                    {
                        string name = entry.FullName.Replace('/', '\\');
                        bool directory = name.EndsWith("\\", StringComparison.Ordinal);
                        if (directory) name = name.Substring(0, name.Length - 1);
                        foreach (string part in name.Split('\\'))
                            if (part == "" || part.TrimEnd(' ', '.') != part || part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                                throw new InvalidDataException("安装包中存在非法文件名。");
                        string path = Path.GetFullPath(Path.Combine(root, name));
                        if (!path.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase))
                            throw new InvalidDataException("安装包目录越界。");
                        string folder = directory ? path : Path.GetDirectoryName(path);
                        Directory.CreateDirectory(folder);
                        for (string p = folder; p.Length >= root.Length; p = Path.GetDirectoryName(p))
                            if ((File.GetAttributes(p) & FileAttributes.ReparsePoint) != 0)
                                throw new InvalidDataException("安装目录包含链接。");
                        if (directory) continue;
                        using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                        using (var input = entry.Open())
                        {
                            input.CopyTo(output);
                            if (output.Length != entry.Length) throw new InvalidDataException("解压未完成，安装包可能已损坏。");
                        }
                    }
                }
                if (!File.Exists(Path.Combine(root, "Install-Mafu.ps1"))) throw new InvalidDataException("安装包缺少安装脚本。");
                install(root);
            }
            finally
            {
                // Never follow a replacement junction or delete a caller-provided path.
                try
                {
                    if (Directory.Exists(root) && (File.GetAttributes(root) & FileAttributes.ReparsePoint) == 0)
                        Directory.Delete(root, true);
                }
                catch (IOException) { } // a child may still be exiting after an installation timeout
                catch (UnauthorizedAccessException) { }
            }
        }
    }
}
