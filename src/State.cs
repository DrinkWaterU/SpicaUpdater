using System;
using System.Collections.Generic;
using System.IO;

namespace SpicaUpdater
{
    class GamePaths
    {
        public readonly string Root, Mods, Packs, Options, Work;

        public GamePaths(string root)
        {
            Root = Path.GetFullPath(root).TrimEnd('\\', '/');
            Mods = Path.Combine(Root, "mods");
            Packs = Path.Combine(Root, "resourcepacks");
            Options = Path.Combine(Root, "options.txt");
            Work = Path.Combine(Root, ".spica-updater");
        }
    }

    // 更新器自己的設定，放在更新器的資料夾，不放進遊戲
    class Settings
    {
#pragma warning disable 0649 // 由 settings.json 填
        public string ManifestUrl, DownloadsDir;
        public bool Paused, AskFirst;
        public string Channel; // "test" 讀測試清單，只給管理員手改
        public string Kind, GameId, GameName, InstanceDir, GameRoot, PrismExe;
        // 有沒有掛到 Prism、掛之前那兩行長怎樣
        public bool Hooked, HookKnown;
        public string HookOverride, HookPreLaunch;
        public string ListVersion, LastResult;
#pragma warning restore 0649

        public static Settings Load(string dir) { return Io.ReadJson<Settings>(Path.Combine(dir, "settings.json")) ?? new Settings(); }

        public void Save(string dir) { Io.WriteJson(Path.Combine(dir, "settings.json"), this); }
    }

    // 每個遊戲各一份
    class State
    {
        public const string PackKey = "@pack";

        public Dictionary<string, bool> Choices = new Dictionary<string, bool>();
        // 在「進階」改過、還沒套用到檔案上的
        public HashSet<string> PendingCheck = new HashSet<string>(), PendingUncheck = new HashSet<string>();
        public HashSet<string> RemovedOnce = new HashSet<string>(), OwnedSha = new HashSet<string>();
        public string LastVersion, SkipVersion, ManualSkipped, LastBackup;

        public void Choose(string key, bool on)
        {
            bool old;
            if (Choices.TryGetValue(key, out old) && old == on) return;
            Choices[key] = on;
            (on ? PendingCheck : PendingUncheck).Add(key);
            (on ? PendingUncheck : PendingCheck).Remove(key);
        }

        // JavaScriptSerializer 讀不回 HashSet，存的時候用陣列
        class Saved
        {
            public Dictionary<string, bool> Choices;
            public string[] PendingCheck, PendingUncheck, RemovedOnce, OwnedSha;
            public string LastVersion, SkipVersion, ManualSkipped, LastBackup;
        }

        static string PathOf(GamePaths game) { return Path.Combine(game.Work, "state.json"); }

        public static State Load(GamePaths game)
        {
            var s = new State();
            var saved = Io.ReadJson<Saved>(PathOf(game));
            if (saved == null) return s;
            if (saved.Choices != null) s.Choices = saved.Choices;
            s.PendingCheck.UnionWith(saved.PendingCheck ?? new string[0]);
            s.PendingUncheck.UnionWith(saved.PendingUncheck ?? new string[0]);
            s.RemovedOnce.UnionWith(saved.RemovedOnce ?? new string[0]);
            s.OwnedSha.UnionWith(saved.OwnedSha ?? new string[0]);
            s.LastVersion = saved.LastVersion;
            s.SkipVersion = saved.SkipVersion;
            s.ManualSkipped = saved.ManualSkipped;
            s.LastBackup = saved.LastBackup;
            return s;
        }

        public void Save(GamePaths game)
        {
            Io.WriteJson(PathOf(game), new Saved
            {
                Choices = Choices,
                PendingCheck = ToArray(PendingCheck), PendingUncheck = ToArray(PendingUncheck),
                RemovedOnce = ToArray(RemovedOnce), OwnedSha = ToArray(OwnedSha),
                LastVersion = LastVersion, SkipVersion = SkipVersion, ManualSkipped = ManualSkipped, LastBackup = LastBackup
            });
        }

        static string[] ToArray(HashSet<string> set)
        {
            var a = new string[set.Count];
            set.CopyTo(a);
            return a;
        }
    }
}
