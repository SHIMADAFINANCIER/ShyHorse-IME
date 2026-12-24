using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;
using Mafu.Setup;

// Run from the project directory. All inputs are mock data under a unique
// .build subfolder. This test never calls Weasel or accesses the user profile.
internal static class RimeFilesTest
{
    static string sandbox;
    const string Backup = "default.custom.yaml.before-mafu-20261221-165810-270";
    const string Config = "default.custom.yaml";
    const string Stamp = "mafu-installed.json";
    const string Entry = "  \"schema_list/@before 0\": { schema: mafu }  # mafu-profile\r\n";
    static void Require(bool ok, string label)
    {
        if (!ok) throw new Exception(label);
        Console.WriteLine("PASS " + label);
    }

    static void Write(string folder, string rel, string text)
    {
        File.WriteAllText(Path.Combine(folder, rel), text, new UTF8Encoding(false));
    }
    static string Mock(string id, bool shared = false)
    {
        string root = Path.Combine(sandbox, id, "Rime");
        Directory.CreateDirectory(Path.Combine(root, "build"));
        Directory.CreateDirectory(Path.Combine(root, "lua"));
        var hashes = new Dictionary<string,string>();
        foreach (string name in new[] { "mafu.schema.yaml","mafu_phrase.txt",@"lua\mafu_engine.lua",
                                         @"lua\mafu_data.lua",@"lua\mafu_filter.lua" })
        {
            string dest = Path.Combine(root, name);
            File.Copy(Path.Combine(".build", "package", "rime", name), dest);
            using (var sha = SHA256.Create())
                hashes[name] = BitConverter.ToString(sha.ComputeHash(File.ReadAllBytes(dest))).Replace("-","");
        }
        Write(root, Stamp, new JavaScriptSerializer().Serialize(new { created=false, wasEmpty=!shared, hashes=hashes }));
        Write(root, Config, shared ? "patch:\r\n" + Entry + "  menu/page_size: 8\r\n" :
            "patch:\n  schema_list:\n    - schema: mafu  # mafu-profile\n    - schema: luna_pinyin_simp\n    - schema: luna_pinyin\n    - schema: bopomofo\n    - schema: cangjie5\n    - schema: stroke\n    - schema: terra_pinyin\n");
        Write(root, Backup, shared ? "patch:\r\n  menu/page_size: 8\r\n" : "");
        Write(root, "weasel.custom.yaml", "");
        Write(root, "user.yaml", "var:\n  last_build_time: 1797843491\n  previously_selected_schema: mafu\n  schema_access_time:\n    mafu: 1797843676\n");
        Write(root, "installation.yaml",
            "backup_config_files: true\ndistribution_code_name: Weasel\ndistribution_name: \"小狼毫\"\ndistribution_version: 0.18.0.0\n" +
            "install_time: \"Mon Dec 21 16:55:40 2026\"\ninstallation_id: \"" + Guid.NewGuid() +
            "\"\nrime_version: 1.18.0\nsync_dir: \"" + Path.Combine(root, "sync").Replace("\\","\\\\") + "\"\n");
        foreach (string n in new[] {"bopomofo","cangjie5","luna_pinyin","luna_pinyin_simp","luna_quanpin","mafu","stroke","terra_pinyin"})
        {
            Write(root, "build\\"+n+".schema.yaml", "__build_info:\r\n");
            Write(root, "build\\"+n+".prism.bin", "Rime::Prism/5.0\0");
        }
        Write(root, @"build\default.yaml", "__build_info:\n");
        Write(root, @"build\weasel.yaml", "__build_info:\n");
        Write(root, @"build\luna_pinyin.table.bin", "Rime::Table/4.0\0");
        Write(root, @"build\luna_pinyin.reverse.bin", "Rime::Reverse/3.1\0");
        return root;
    }
    public static void Main()
    {
        sandbox = Path.GetFullPath(Path.Combine(".build", "RimeFiles-" + Guid.NewGuid().ToString("N")));
        string why;
        string clean = Mock("Owned");
        Require(RimeFiles.CanRemoveHost(clean, out why), "fresh dedicated install allows host removal");
        RimeFiles.RemoveProfile(clean,true,Console.WriteLine);
        Require(!Directory.Exists(clean), "clean install leaves no Rime directory or backups");

        string retained = Mock("KeepPreferences");
        var data = new[] { "matou-profile.json", "matou-profile.json.bak", "matou-user.tsv" };
        foreach (var name in data) Write(retained, name, "retained " + name);
        Require(RimeFiles.CanRemoveHost(retained, out why), "independent preferences do not imply a shared host");
        RimeFiles.RemoveProfile(retained,true,Console.WriteLine);
        Require(data.All(n => File.ReadAllText(Path.Combine(retained,n)) == "retained " + n),
            "removing a dedicated host must not remove personal settings");
        RimeFiles.RemoveProfile(clean,true,null);

        string keep = Mock("Keep");
        RimeFiles.RemoveProfile(keep,false,null);
        Require(new FileInfo(Path.Combine(keep,Config)).Length==0 && !File.Exists(Path.Combine(keep, Backup)) &&
           File.Exists(Path.Combine(keep,"installation.yaml")) && !Directory.Exists(Path.Combine(keep,"lua")) &&
           !File.Exists(Path.Combine(keep,@"build\mafu.prism.bin")), "restore originally empty default when keeping host");

        string shared = Mock("Shared",true);
        Require(!RimeFiles.CanRemoveHost(shared, out why), "preexisting config prevents host removal");
        File.AppendAllText(Path.Combine(shared, Config), "  new_setting: 42\r\n");
        RimeFiles.RemoveProfile(shared,false,null);
        Require(File.ReadAllText(Path.Combine(shared, Config))=="patch:\r\n  menu/page_size: 8\r\n  new_setting: 42\r\n" &&
                File.Exists(Path.Combine(shared,Backup)), "retain custom changes and nonempty backup");

        foreach (var pair in new Dictionary<string,string> {
            {"words", "custom_phrase.txt"}, {"newLua", @"lua\my.lua"}, {"cache", @"build\custom.schema.yaml"},
            {"settings","weasel.custom.yaml"}, {"sync","installation.yaml"}, {"modified","mafu_phrase.txt"},
            {"newSchema","user.yaml"}, {"extraBackup","default.custom.yaml.before-mafu-20261222-123456-000"},
            {"editedCache",@"build\mafu.schema.yaml"}
        })
        {
            string d = Mock(pair.Key);
            Write(d,pair.Value,"user data");
            Require(!RimeFiles.CanRemoveHost(d,out why), "protect " + pair.Value);
            RimeFiles.RemoveProfile(d, true, null);
            Require(File.ReadAllText(Path.Combine(d,pair.Value))=="user data" &&
                !File.Exists(Path.Combine(d,"mafu.schema.yaml")), "only remove owned files, keeping " + pair.Value);
        }
        string dict = Mock("Dict");
        Directory.CreateDirectory(Path.Combine(dict,"custom.userdb"));
        Require(!RimeFiles.CanRemoveHost(dict,out why), "detect dictionary");
        string learned = Mock("Pinyin");
        string db = Path.Combine(learned, "mafu_pinyin.userdb");
        Directory.CreateDirectory(db);
        Write(db, "CURRENT", "MANIFEST-000001");
        Require(!RimeFiles.CanRemoveHost(learned,out why), "preserve Weasel with pinyin learning data");
        RimeFiles.RemoveProfile(learned,false,null);
        Require(File.ReadAllText(Path.Combine(db, "CURRENT")) == "MANIFEST-000001" &&
                !File.Exists(Path.Combine(learned, "mafu.schema.yaml")), "keep pinyin history when removing schema");
        string forged = Mock("Bad");
        File.WriteAllText(Path.Combine(forged,Stamp),File.ReadAllText(Path.Combine(forged,Stamp)).Replace("mafu_phrase.txt","../foreign.txt"));
        RimeFiles.RemoveProfile(forged,true,null);
        Require(File.Exists(Path.Combine(forged, "mafu.schema.yaml")), "reject forged manifest");
    }
}
