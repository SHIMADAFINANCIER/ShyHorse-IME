using System;
using System.IO;
using System.Security.Principal;
using System.Threading;
using Microsoft.Win32;

namespace Matou
{
    internal sealed class ProfileStore
    {
        readonly string directory, profile, backup, runtime;

        internal static string RimeDirectory
        {
            get
            {
                string custom = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Rime\Weasel",
                    "RimeUserDir", null) as string;
                return String.IsNullOrWhiteSpace(custom)
                    ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Rime")
                    : Environment.ExpandEnvironmentVariables(custom);
            }
        }

        internal ProfileStore() : this(RimeDirectory) { }

        internal ProfileStore(string folder)
        {
            if (String.IsNullOrWhiteSpace(folder) || !Path.IsPathRooted(folder))
                throw new IOException("无法确认小狼毫用户目录。");
            directory = Path.GetFullPath(folder);
            profile = Path.Combine(directory, "matou-profile.json");
            backup = profile + ".bak";
            runtime = Path.Combine(directory, "matou-user.tsv");
        }

        internal string Glyphs() { return ProfileCodec.Glyphs; }

        // Serialize installer, tray and editor changes for this Windows user.
        void Exclusive(Action action)
        {
            using (var identity = WindowsIdentity.GetCurrent())
            using (var gate = new Mutex(false, @"Local\Matou.Profile." + identity.User.Value))
            {
                try
                {
                    if (!gate.WaitOne(5000)) throw new IOException("词库正在保存，请稍后重试。");
                }
                catch (AbandonedMutexException) { } // The previous writer exited. Read() verifies both files.
                try
                {
                    for (var dir = new DirectoryInfo(directory); dir != null; dir = dir.Parent)
                        CheckPath(dir.FullName, true);
                    foreach (string file in new[] { profile, backup, runtime }) CheckPath(file, false);
                    action();
                }
                finally { gate.ReleaseMutex(); }
            }
        }

        static void CheckPath(string path, bool directory)
        {
            FileAttributes flags;
            try { flags = File.GetAttributes(path); }
            catch (FileNotFoundException) { return; }
            catch (DirectoryNotFoundException) { return; }
            if ((flags & FileAttributes.ReparsePoint) != 0 ||
                ((flags & FileAttributes.Directory) != 0) != directory)
                throw new IOException("配置路径不是普通文件或目录，已保留原内容。");
        }

        static string ReadFile(string path)
        {
            var info = new FileInfo(path);
            if (!info.Exists) return null;
            if (info.Length > ProfileCodec.MaxBytes) throw new InvalidDataException("配置超过 8 MB，已保留原文件。");
            // Keep the runtime format byte-exact, including the no-BOM rule.
            try { return ProfileCodec.Utf8.GetString(File.ReadAllBytes(path)); }
            catch (ArgumentException ex) { throw new InvalidDataException("配置文件编码不正确。", ex); }
        }

        string ReadRuntime()
        {
            var text = ReadFile(runtime);
            if (text != null && !text.StartsWith("MATOU1\n", StringComparison.Ordinal))
                throw new InvalidDataException("同名文件不属于马头输入法，已停止操作。");
            return text;
        }

        // Write and flush in the same directory, then swap in one operation.
        static void Publish(string path, string contents, string previous)
        {
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                var data = ProfileCodec.Utf8.GetBytes(contents);
                using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    file.Write(data, 0, data.Length);
                    file.Flush(true);
                }
                if (File.Exists(path)) File.Replace(temp, path, previous);
                else File.Move(temp, path);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }

        // JSON is authoritative. Rebuild a missing/stale TSV after a crash.
        // A valid newer schema is never replaced by an older backup.
        string Read()
        {
            string current = ReadRuntime();
            string json, generated;
            bool recover;
            try
            {
                json = ReadFile(profile);
                if (json == null && !File.Exists(backup) && current == null) return null;
                generated = ProfileCodec.Export(json);
                recover = false;
            }
            catch (InvalidDataException)
            {
                if (!File.Exists(backup) || (File.Exists(profile) && current == null)) throw;
                json = ReadFile(backup);
                generated = ProfileCodec.Export(json);
                recover = true;
            }
            if (recover) Publish(profile, json, null);
            if (current != generated) Publish(runtime, generated, null);
            return json;
        }

        void Commit(string json, string old)
        {
            if (json != null && json == old) return;
            var generated = ProfileCodec.Export(json);
            Directory.CreateDirectory(directory);
            if (old == null)
            {
                // The first installation has no previous revision to rotate.
                Publish(backup, json, null);
            }
            else if (File.Exists(backup))
            {
                // Never rotate away an unrelated file under our backup name.
                ProfileCodec.Export(ReadFile(backup));
            }
            try
            {
                Publish(profile, json, old == null ? null : backup);
                try
                {
                    if (ReadRuntime() != generated) Publish(runtime, generated, null);
                }
                catch
                {
                    if (old != null) Publish(profile, old, null);
                    else File.Delete(profile);
                    throw;
                }
            }
            catch
            {
                if (old == null && !File.Exists(profile)) File.Delete(backup);
                throw;
            }
        }

        internal void Initialize(bool recommended)
        {
            Exclusive(delegate {
                // Installation choices seed only fresh profiles. An upgrade
                // may retire the complete, unedited preview dictionary once.
                string old = Read();
                Commit(old == null ? ProfileCodec.Initial(recommended) : ProfileCodec.MigrateRecommended(old), old);
            });
        }

        internal string Load()
        {
            string data = null;
            Exclusive(delegate { data = Read() ?? ProfileCodec.Initial(true); });
            return data;
        }

        // An import can sit in the preview dialog while another program
        // modifies this profile. Compare inside the same lock as the write.
        internal void Save(string json, string expected = null)
        {
            Exclusive(delegate {
                var old = Read();
                if (expected != null && expected != (old ?? ProfileCodec.Initial(true)))
                    throw new InvalidDataException("本机词库或设置已在其他位置更改。已保留新内容，请重新打开设置后再操作。");
                Commit(json, old);
            });
        }

        // Only called for explicit removal of personal data. Verify all three
        // files before touching any one of them; never enumerate user data.
        internal void Remove()
        {
            Exclusive(delegate {
                ReadRuntime();
                foreach (string path in new[] { profile, backup })
                    if (File.Exists(path)) ProfileCodec.Export(ReadFile(path));
                foreach (string path in new[] { runtime, backup, profile })
                    if (File.Exists(path)) File.Delete(path);
            });
        }
    }
}
