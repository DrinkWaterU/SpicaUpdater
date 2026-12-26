using System;
using System.IO;

namespace SpicaUpdater
{
    static class Config
    {
        public const string Repo = "OWNER/REPO";
        public const int Version = 1; // 跟清單的 updater.version 比

        public static string ManifestUrl(string channel)
        {
            return "https://raw.githubusercontent.com/" + Repo + "/main/lists/" + (channel == "test" ? "test" : "stable") + ".json";
        }
    }

    // 遊戲資料夾以外會碰到的位置全部在這裡，測試才換得掉
    class Roots
    {
        public const string HomeName = "SpicaUpdater"; // 掛上的指令和移除時的檢查都認這個名字

        public string UserProfile, AppData, LocalAppData, Desktop, StartMenu, CommonStartMenu, ProgramFiles, ProgramFilesX86;

        public string Home { get { return Path.Combine(LocalAppData, HomeName); } }
        public string Downloads { get { return Path.Combine(UserProfile, "Downloads"); } }

        public static Roots Real()
        {
            Func<Environment.SpecialFolder, string> at = Environment.GetFolderPath;
            return new Roots
            {
                UserProfile = at(Environment.SpecialFolder.UserProfile),
                AppData = at(Environment.SpecialFolder.ApplicationData),
                LocalAppData = at(Environment.SpecialFolder.LocalApplicationData),
                Desktop = at(Environment.SpecialFolder.DesktopDirectory),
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
                StartMenu = Path.Combine(appData, "Microsoft", "Windows", "Start Menu"),
                CommonStartMenu = Path.Combine(dir, "ProgramData", "Start Menu"),
                ProgramFiles = Path.Combine(dir, "Program Files"),
                ProgramFilesX86 = Path.Combine(dir, "Program Files (x86)")
            };
        }
#endif
    }
}
