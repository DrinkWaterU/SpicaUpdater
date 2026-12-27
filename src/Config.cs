using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Security;
using Microsoft.Win32;

namespace SpicaUpdater
{
    static class Config
    {
        public const string Repo = "DrinkWaterU/SpicaUpdater";
        public const int Version = 2; // 跟清單的 updater.version 比
        public const int CheckOk = 42; // 其他參數出什麼事都回 0，要用不一樣的數字才認得出來。舊版會認，不能改

        public static string ManifestUrl(string channel)
        {
            return "https://raw.githubusercontent.com/" + Repo + "/main/lists/" + (channel == "test" ? "test" : "stable") + ".json";
        }
    }

    // 遊戲資料夾以外會碰到的位置全部在這裡，測試才換得掉
    class Roots
    {
        public const string HomeName = "SpicaUpdater"; // 掛上的指令和移除時的檢查都認這個名字

        public string UserProfile, AppData, LocalAppData, Desktop, Downloads, StartMenu, CommonStartMenu, ProgramFiles, ProgramFilesX86;

        // 登錄檔裡記的：CurseForge 的遊戲位置、打開 XMCL 的指令。沒有就是 null
        public string CurseForgeSetting, XmclCommand;

        public string Home { get { return Path.Combine(LocalAppData, HomeName); } }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        static extern int SHGetKnownFolderPath([MarshalAs(UnmanagedType.LPStruct)] Guid id, uint flags, IntPtr token, out IntPtr path);

        // 有人把「下載」搬到別的硬碟，要問 Windows 才知道在哪
        static string RealDownloads()
        {
            IntPtr text;
            var result = SHGetKnownFolderPath(new Guid("374DE290-123F-4565-9164-39C4925E467B"), 0, IntPtr.Zero, out text);
            try { return result == 0 ? Marshal.PtrToStringUni(text) : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"); }
            finally { Marshal.FreeCoTaskMem(text); }
        }

        static string Setting(string key, string name)
        {
            try { return Registry.GetValue(key, name, null) as string; }
            catch (SecurityException) { return null; }
            catch (IOException) { return null; }
        }

        public static Roots Real()
        {
            Func<Environment.SpecialFolder, string> at = Environment.GetFolderPath;
            return new Roots
            {
                UserProfile = at(Environment.SpecialFolder.UserProfile),
                AppData = at(Environment.SpecialFolder.ApplicationData),
                LocalAppData = at(Environment.SpecialFolder.LocalApplicationData),
                Desktop = at(Environment.SpecialFolder.DesktopDirectory),
                Downloads = RealDownloads(),
                CurseForgeSetting = Setting(@"HKEY_CURRENT_USER\Software\Overwolf\CurseForge", "minecraft_root"),
                XmclCommand = Setting(@"HKEY_CLASSES_ROOT\xmcl\shell\open\command", ""),
                StartMenu = at(Environment.SpecialFolder.StartMenu),
                CommonStartMenu = at(Environment.SpecialFolder.CommonStartMenu),
                ProgramFiles = at(Environment.SpecialFolder.ProgramFiles),
                ProgramFilesX86 = at(Environment.SpecialFolder.ProgramFilesX86)
            };
        }

#if TEST
        public static Roots Under(string dir)
        {
            dir = Path.GetFullPath(dir);
            var user = Path.Combine(dir, "user");
            var appData = Path.Combine(user, "AppData", "Roaming");
            return new Roots
            {
                UserProfile = user,
                AppData = appData,
                LocalAppData = Path.Combine(user, "AppData", "Local"),
                Desktop = Path.Combine(user, "Desktop"),
                Downloads = Path.Combine(user, "Downloads"),
                StartMenu = Path.Combine(appData, "Microsoft", "Windows", "Start Menu"),
                CommonStartMenu = Path.Combine(dir, "ProgramData", "Start Menu"),
                ProgramFiles = Path.Combine(dir, "Program Files"),
                ProgramFilesX86 = Path.Combine(dir, "Program Files (x86)")
            };
        }
#endif
    }
}
