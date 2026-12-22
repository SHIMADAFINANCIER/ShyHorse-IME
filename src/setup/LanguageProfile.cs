using System;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Mafu.Setup
{
    // The language profile belongs to Mafu. The text service, its classes,
    // and its other profiles belong to Weasel and are left in place.
    public static class LanguageProfile
    {
        private const ushort Chinese = 0x0804;
        private const string ServiceId = "{A3F4CDED-B1E9-41EE-9CA6-7B4D0DE6CB0A}";
        private const string WeaselId = "{3D02CAB6-2B8E-4781-BA20-1C9267529467}";
        private const string MafuId = "{EBBDEC02-3DE0-4695-971B-80D9BB6C871E}";
        private const string ProfileRoot = @"SOFTWARE\Microsoft\CTF\TIP\" + ServiceId +
                                           @"\LanguageProfile\0x00000804\";
        public const string TipId = "0804:" + ServiceId + MafuId;
        public const string BaseTipId = "0804:" + ServiceId + WeaselId;
        public const string RegistryPath = ProfileRoot + MafuId;
        public const string DisplayName = "马头输入法";

        // The unused entries preserve the vtable ordering in msctf.h.
        [ComImport, Guid("71C6E74C-0F28-11D8-A82A-00065B84435C"),
         InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface ITfInputProcessorProfileMgr
        {
            void ActivateProfile();
            void DeactivateProfile();
            void GetProfile();
            void EnumProfiles();
            void ReleaseInputProcessor();
            [PreserveSig]
            int RegisterProfile([In] ref Guid clsid, ushort langId, [In] ref Guid profile,
                [MarshalAs(UnmanagedType.LPWStr)] string name, uint nameLength,
                [MarshalAs(UnmanagedType.LPWStr)] string icon, uint iconLength, uint index,
                IntPtr substitute, uint preferredLayout, [MarshalAs(UnmanagedType.Bool)] bool enabledByDefault,
                uint flags);
            [PreserveSig]
            int UnregisterProfile([In] ref Guid clsid, ushort langId, [In] ref Guid profile, uint flags);
        }

        [ComImport, Guid("1F02B6C5-7842-4EE6-8A0B-9A24183A95CA"),
         InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface ITfInputProcessorProfiles
        {
            void Register();
            void Unregister();
            void AddLanguageProfile();
            void RemoveLanguageProfile();
            void EnumInputProcessorInfo();
            void GetDefaultLanguageProfile();
            void SetDefaultLanguageProfile();
            void ActivateLanguageProfile();
            void GetActiveLanguageProfile();
            [PreserveSig]
            int GetLanguageProfileDescription([In] ref Guid clsid, ushort langId, [In] ref Guid profile,
                [MarshalAs(UnmanagedType.BStr)] out string description);
        }

        private static object CreateProfiles()
        {
            var id = new Guid("33C53A50-F456-4884-B049-85FD643ECFED");
            return Activator.CreateInstance(Type.GetTypeFromCLSID(id, true));
        }

        private static void RequireSuccess(string method, int result)
        {
            if (result != 0)
                throw new COMException(method + " (HRESULT 0x" + result.ToString("X8") + ")", result);
        }

        public static bool IsRegistered()
        {
            using (var key = Registry.LocalMachine.OpenSubKey(RegistryPath))
                return key != null;
        }

        public static void Register(string iconPath)
        {
            var file = Path.GetFullPath(iconPath);
            if (!File.Exists(file)) throw new FileNotFoundException("找不到马头输入法图标。", file);
            using (var original = Registry.LocalMachine.OpenSubKey(ProfileRoot + WeaselId))
                if (original == null) throw new InvalidOperationException("请先安装小狼毫的简体中文输入法。");

            // Avoid disturbing an existing activation during a repeat installation.
            using (var key = Registry.LocalMachine.OpenSubKey(RegistryPath))
                if (key != null && (key.GetValue("Description") as string) == DisplayName &&
                    string.Equals(key.GetValue("IconFile") as string, file, StringComparison.OrdinalIgnoreCase) &&
                    object.Equals(key.GetValue("IconIndex"), 0)) return;

            var clsid = new Guid(ServiceId);
            var profile = new Guid(MafuId);
            var obj = CreateProfiles();
            try
            {
                // The installer separately enables this profile for the requesting user.
                var mgr = (ITfInputProcessorProfileMgr)obj;
                RequireSuccess("RegisterProfile", mgr.RegisterProfile(ref clsid, Chinese, ref profile,
                    DisplayName, (uint)DisplayName.Length, file, (uint)file.Length, 0, IntPtr.Zero, 0, false, 0));
            }
            finally { Marshal.ReleaseComObject(obj); }
        }

        public static void Unregister()
        {
            if (!IsRegistered()) return;
            var clsid = new Guid(ServiceId);
            var profile = new Guid(MafuId);
            var obj = CreateProfiles();
            try
            {
                var mgr = (ITfInputProcessorProfileMgr)obj;
                RequireSuccess("UnregisterProfile", mgr.UnregisterProfile(ref clsid, Chinese, ref profile, 0));
            }
            finally { Marshal.ReleaseComObject(obj); }
        }

        public static string Description()
        {
            if (!IsRegistered()) return string.Empty;
            var clsid = new Guid(ServiceId);
            var profile = new Guid(MafuId);
            var obj = CreateProfiles();
            try
            {
                string text;
                var profiles = (ITfInputProcessorProfiles)obj;
                RequireSuccess("GetLanguageProfileDescription",
                    profiles.GetLanguageProfileDescription(ref clsid, Chinese, ref profile, out text));
                return text;
            }
            finally { Marshal.ReleaseComObject(obj); }
        }
    }
}
