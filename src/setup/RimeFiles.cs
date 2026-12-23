using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace Mafu.Setup
{
    // Operates only on the profile managed by Install-Mafu.ps1. Host ownership
    // and the official Weasel uninstaller are handled separately by the caller.
    public static class RimeFiles
    {
        const string StampName = "mafu-installed.json", DefaultName = "default.custom.yaml";
        const string Patch = "\"schema_list/@before 0\": { schema: mafu }  # mafu-profile";
        const string ListItem = "- schema: mafu  # mafu-profile";
        const string Fresh = "patch:\n  schema_list:\n    " + ListItem +
            "\n    - schema: luna_pinyin_simp\n    - schema: luna_pinyin\n    - schema: bopomofo" +
            "\n    - schema: cangjie5\n    - schema: stroke\n    - schema: terra_pinyin\n";
        static readonly string[] Files = {
            "mafu.schema.yaml", "mafu_phrase.txt", @"lua\mafu_filter.lua", @"lua\mafu_engine.lua", @"lua\mafu_data.lua"
        };
        static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);
        static readonly Regex Backup = new Regex(@"^default\.custom\.yaml\.before-mafu-[0-9]{8}-[0-9]{6}-[0-9]{3}$");
        static readonly Regex Marker = new Regex(@"(?m)^[ \t]+(?:" + Regex.Escape(Patch) + "|" +
            Regex.Escape(ListItem) + @")[ \t]*(?:\r?\n|$)");

        sealed class Manifest
        {
            public bool created { get; set; }
            public bool wasEmpty { get; set; }
            public Dictionary<string, string> hashes { get; set; }
        }

        static string Root(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || !Regex.IsMatch(path, @"^[A-Za-z]:[\\/]"))
                throw new IOException("无法确认小狼毫用户目录。");
            var dir = new DirectoryInfo(path);
            if (dir.Parent == null || dir.Parent.Parent == null || !dir.Exists)
                throw new IOException("找不到小狼毫用户目录。");
            for (var p = dir; p != null; p = p.Parent)
                if ((p.Attributes & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("保留经由链接访问的用户目录。");
            return dir.FullName;
        }

        // Names come from the fixed list or an immediate directory enumeration,
        // never from a path supplied by an editable manifest.
        static bool Ordinary(string path)
        {
            try { return (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0; }
            catch (FileNotFoundException) { return false; }
            catch (DirectoryNotFoundException) { return false; }
        }

        static Manifest ReadManifest(string path)
        {
            if (!Ordinary(path) || !File.Exists(path) || new FileInfo(path).Length > 16384) return null;
            var data = new JavaScriptSerializer { RecursionLimit = 5 }.Deserialize<Manifest>(File.ReadAllText(path, Utf8));
            if (data == null || data.hashes == null || data.hashes.Count != Files.Length) return null;
            return Files.All(k => data.hashes.ContainsKey(k) && Regex.IsMatch(data.hashes[k] ?? "", "^[A-Fa-f0-9]{64}$"))
                ? data : null;
        }

        static bool Matches(string path, string hash)
        {
            if (!Ordinary(Path.GetDirectoryName(path)) || !Ordinary(path) || !File.Exists(path)) return false;
            using (var src = File.OpenRead(path))
            using (var sha = SHA256.Create())
                return String.Equals(BitConverter.ToString(sha.ComputeHash(src)).Replace("-", ""), hash,
                    StringComparison.OrdinalIgnoreCase);
        }

        static bool Original(string content)
        {
            string s = content.Replace("\r\n", "\n");
            return s == Fresh || s == "patch:\n  " + Patch + "\n";
        }

        // Whitelist only the generated artifacts of the stock 0.18.0 schemes.
        static bool IsCache(string path)
        {
            string name = Path.GetFileName(path);
            if (!Regex.IsMatch(name, @"^((default|weasel)\.yaml|(?:mafu|luna_pinyin(?:_simp)?|luna_quanpin|stroke|bopomofo|cangjie5|terra_pinyin)\.(?:schema\.yaml|prism\.bin)|(?:luna_pinyin|stroke|cangjie5|terra_pinyin)\.(?:table|reverse)\.bin)$"))
                return false;
            var header = new byte[24];
            using (var file = File.OpenRead(path))
            {
                string magic = Encoding.ASCII.GetString(header, 0, file.Read(header, 0, header.Length));
                return name.EndsWith(".yaml", StringComparison.Ordinal)
                    ? magic.StartsWith("__build_info:", StringComparison.Ordinal)
                    : Regex.IsMatch(magic, @"^Rime::(Table|Prism|Reverse)/[0-9]");
            }
        }

        static bool HostState(string path)
        {
            string name = Path.GetFileName(path);
            if (name == "weasel.custom.yaml" || Backup.IsMatch(name)) return new FileInfo(path).Length == 0;
            if (new FileInfo(path).Length > 16384) return false;
            if (name == "user.yaml")
                return File.ReadAllLines(path, Utf8).All(line => Regex.IsMatch(line,
                    @"^(var:|  last_build_time: [0-9]+|  previously_selected_schema: mafu|  schema_access_time:|    mafu: [0-9]+|  option:|    (ascii_punct|full_shape|zh_hans|zh_hant|zh_hant_tw|simplification|extended_charset): (true|false)|)$"));
            if (name != "installation.yaml") return false;
            string sync = "sync_dir: \"" + Path.Combine(Path.GetDirectoryName(path), "sync").Replace("\\", "\\\\") + "\"";
            var lines = File.ReadAllLines(path, Utf8);
            return lines.Contains("distribution_code_name: Weasel") && lines.All(line => line == sync ||
                Regex.IsMatch(line, @"^(backup_config_files: true|distribution_code_name: Weasel|distribution_name: ""小狼毫""|distribution_version: 0\.18\.0\.0|install_time: ""[^""]+""|installation_id: ""[A-Fa-f0-9-]{36}""|rime_version: [0-9.]+|)$"));
        }

        static bool KnownEntry(string path, string folder)
        {
            if (!Ordinary(path)) return false;
            string name = Path.GetFileName(path);
            if (Directory.Exists(path))
                return folder == "" && (name == "lua" || name == "build") &&
                    Directory.GetFileSystemEntries(path).All(child => KnownEntry(child, name));
            if (folder == "build") return IsCache(path);
            if (folder == "lua") return Files.Contains(@"lua\" + name);
            // Matou's independent settings survive even a dedicated Weasel
            // removal. Only MatouCandidates --remove-profile may erase them.
            if (name == "matou-profile.json" || name == "matou-profile.json.bak" ||
                name == "matou-user.tsv") return true;
            return name == StampName || Files.Contains(name) || name == DefaultName || HostState(path);
        }

        public static bool CanRemoveHost(string userDir, out string reason)
        {
            reason = "未能确认小狼毫数据仅由马头输入法生成。";
            try
            {
                string root = Root(userDir);
                var stamp = ReadManifest(Path.Combine(root, StampName));
                if (stamp == null || !stamp.wasEmpty || !Files.All(k => Matches(Path.Combine(root, k), stamp.hashes[k])))
                    return false;
                string config = Path.Combine(root, DefaultName);
                if (!Ordinary(config) || !File.Exists(config) || !Original(File.ReadAllText(config, Utf8))) return false;
                if (!Directory.GetFileSystemEntries(root).All(p => KnownEntry(p, "")))
                {
                    reason = "检测到其他小狼毫方案、词库或自定义文件。";
                    return false;
                }
                reason = "";
                return true;
            }
            catch (Exception) { return false; } // Fail closed on invalid data and unreadable directories.
        }

        static void RestoreDefault(string path, Manifest stamp, bool cleanHost, Action<string> log)
        {
            if (!Ordinary(path) || !File.Exists(path)) return;
            byte[] bytes = File.ReadAllBytes(path);
            bool bom = bytes.Take(3).SequenceEqual(Encoding.UTF8.GetPreamble());
            string old = Utf8.GetString(bytes, bom ? 3 : 0, bytes.Length - (bom ? 3 : 0));
            string next = Marker.Replace(old, "");
            if (next == old) return;
            if (stamp.wasEmpty && Original(old))
            {
                if (stamp.created || cleanHost) { File.Delete(path); return; }
                next = "";
            }
            // Replace the file atomically rather than truncating a potential hard link.
            string tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            using (var stream = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write))
            using (var writer = new StreamWriter(stream, new UTF8Encoding(bom))) writer.Write(next);
            try
            {
                if (!Ordinary(path) || !File.ReadAllBytes(path).SequenceEqual(bytes))
                    throw new IOException("小狼毫配置已变化，请重试。");
                File.Replace(tmp, path, null);
                log("已恢复小狼毫的其他配置。");
            }
            finally { if (Ordinary(tmp)) File.Delete(tmp); }
        }

        static void RemoveEmpty(string path)
        {
            if (Ordinary(path) && Directory.Exists(path) && Directory.GetFileSystemEntries(path).Length == 0)
                Directory.Delete(path, false);
        }

        public static void RemoveProfile(string userDir, bool hostRemoved, Action<string> log)
        {
            if (log == null) log = delegate { };
            if (!Directory.Exists(userDir)) return;
            string root = Root(userDir);
            string marker = Path.Combine(root, StampName);
            var stamp = ReadManifest(marker);
            if (stamp == null) { log("找不到有效安装清单，已保留小狼毫用户文件。"); return; }
            string reason;
            bool cleanHost = hostRemoved && CanRemoveHost(root, out reason);
            RestoreDefault(Path.Combine(root, DefaultName), stamp, cleanHost, log);
            foreach (string name in Files)
            {
                string file = Path.Combine(root, name);
                if (Matches(file, stamp.hashes[name])) File.Delete(file);
                else if (File.Exists(file)) log("保留已修改或链接的文件 " + name);
            }
            string build = Path.Combine(root, "build");
            if (Ordinary(build) && Directory.Exists(build))
                foreach (var file in Directory.GetFiles(build))
                    if ((cleanHost || Path.GetFileName(file).StartsWith("mafu.", StringComparison.Ordinal)) &&
                        Ordinary(file) && IsCache(file)) File.Delete(file);
            foreach (var file in Directory.GetFiles(root))
            {
                string name = Path.GetFileName(file);
                if (Ordinary(file) && (cleanHost || Backup.IsMatch(name)) && HostState(file)) File.Delete(file);
            }
            RemoveEmpty(Path.Combine(root, "lua"));
            if (cleanHost) RemoveEmpty(build);
            if (Ordinary(marker)) File.Delete(marker);
            if (cleanHost) RemoveEmpty(root);
        }
    }
}
