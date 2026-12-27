using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security;

namespace SpicaUpdater
{
    class Game
    {
        // Other：認不出來的啟動器，照樣更新，只是不能幫忙打開它
        public const string Prism = "prism", CurseForge = "curseforge", Xmcl = "xmcl", Other = "other";

        public string Kind, Id, Name, InstanceDir;
        public GamePaths Paths;
        public DateTime LastPlayed;

        public string Launcher { get { return Kind == Prism ? "Prism" : Kind == CurseForge ? "CurseForge" : Kind == Xmcl ? "XMCL" : "其他啟動器"; } }
    }

    static class GameFinder
    {
        public const int MinJars = 40; // 比這少的不用打開來看

        // 全部找得到的遊戲，最近玩的在前面（還沒挑合不合格）
        public static List<Game> Find(Roots roots)
        {
            return Places(roots).SelectMany(p => Folders(p.Value).Select(dir => At(p.Key, dir)))
                .Concat(XmclData(roots).SelectMany(XmclImported).Select(dir => At(Game.Xmcl, dir)))
                .Where(g => g != null)
                // XMCL 可以把別的啟動器的遊戲加進來，算原本那個的
                .GroupBy(g => g.Paths.Root, StringComparer.OrdinalIgnoreCase).Select(same => same.First())
                .OrderByDescending(g => g.LastPlayed).ToList();
        }

        // 每個啟動器放遊戲的資料夾，一層就是一個遊戲
        public static List<KeyValuePair<string, string>> Places(Roots roots)
        {
            Func<string, IEnumerable<string>, IEnumerable<KeyValuePair<string, string>>> of = (kind, dirs) =>
                dirs.Distinct(StringComparer.OrdinalIgnoreCase).Select(d => new KeyValuePair<string, string>(kind, d));
            return of(Game.Prism, new[] { PrismInstances(Path.Combine(roots.AppData, "PrismLauncher")) })
                .Concat(of(Game.CurseForge, CurseForgeInstances(roots)))
                .Concat(of(Game.Xmcl, XmclData(roots).Select(d => Join(d.Value, "instances")).Where(d => d != null))).ToList();
        }

        // 設定裡寫的位置可能是壞的，壞的回 null
        static string Join(string root, string name)
        {
            try { return string.IsNullOrWhiteSpace(root) ? null : Path.GetFullPath(Path.Combine(root.Trim(), name)); }
            catch (Exception e) when (e is ArgumentException || e is NotSupportedException || e is IOException || e is SecurityException) { return null; }
        }

        // 別的程式的設定檔：讀不到、壞掉、格式變了都回 null
        static Dictionary<string, object> Setting(string path)
        {
            try { return path == null ? null : Io.ReadJson<Dictionary<string, object>>(path); }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { return null; }
        }

        static object Get(Dictionary<string, object> set, string key)
        {
            object value;
            return set != null && set.TryGetValue(key, out value) ? value : null;
        }
        // CurseForge 可以把遊戲放到別的硬碟。位置記在登錄檔和 storage.json，不同版本不一定兩邊都有
        static IEnumerable<string> CurseForgeInstances(Roots roots)
        {
            return new[] { roots.CurseForgeSetting, CurseForgeStorage(roots), Path.Combine(roots.UserProfile, "curseforge", "minecraft") }
                .Select(root => Join(root, "Instances")).Where(d => d != null);
        }

        // minecraft-settings 的值是包在字串裡的 JSON
        static string CurseForgeStorage(Roots roots)
        {
            var value = Get(Setting(Path.Combine(roots.AppData, "CurseForge", "storage.json")), "minecraft-settings");
            try { return Get((value is string ? Io.Json().DeserializeObject((string)value) : value) as Dictionary<string, object>, "minecraftRoot") as string; }
            catch (Exception e) when (e is ArgumentException || e is InvalidOperationException) { return null; }
        }

        // XMCL 的（設定資料夾, 遊戲資料夾）。遊戲資料放哪寫在 root 檔；商店版的 AppData 被 Windows 換到 Packages 底下
        static List<KeyValuePair<string, string>> XmclData(Roots roots)
        {
            var found = new List<KeyValuePair<string, string>>();
            foreach (var app in new[] { Path.Combine(roots.AppData, "xmcl") }.Concat(Folders(Path.Combine(roots.LocalAppData, "Packages"))
                .Where(d => Path.GetFileName(d).StartsWith("XMCL_", StringComparison.OrdinalIgnoreCase)).Select(d => Path.Combine(d, "LocalCache", "Roaming", "xmcl"))))
            {
                if (!Directory.Exists(app)) continue;
                string data = null;
                try { data = File.ReadAllText(Path.Combine(app, "root"), Io.Utf8); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                found.Add(new KeyValuePair<string, string>(app, Join(data, "") ?? app));
            }
            return found;
        }

        // 從別處匯入的。新版記在設定資料夾，舊版記在遊戲資料夾；相對路徑是從 instances 算
        static IEnumerable<string> XmclImported(KeyValuePair<string, string> data)
        {
            var list = Get(Setting(Join(data.Key, "instances.json")) ?? Setting(Join(data.Value, "instances.json")), "instances") as System.Collections.IEnumerable;
            if (list == null || list is string) return new string[0];
            return list.OfType<string>().Where(p => p.Trim() != "").Select(p => Join(Join(data.Value, "instances"), p)).Where(d => d != null).ToList();
        }

        // 看遊戲資料夾裡留的檔認啟動器。ATLauncher 也有 instance.json，但沒有 runtime
        public static string KindOf(string root, string otherwise)
        {
            if (Get(Setting(Join(root, "instance.json")), "runtime") != null) return Game.Xmcl;
            return File.Exists(Path.Combine(root, "minecraftinstance.json")) ? Game.CurseForge : otherwise;
        }

        static string PrismInstances(string data)
        {
            try
            {
                var set = PrismConfig.Value(Path.Combine(data, "prismlauncher.cfg"), "InstanceDir");
                return Path.GetFullPath(Path.Combine(data, set == "" ? "instances" : set));
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is ArgumentException)
            {
                return Path.Combine(data, "instances");
            }
        }

        static string[] Folders(string dir)
        {
            try { return Directory.Exists(dir) ? Directory.GetDirectories(dir) : new string[0]; }
            catch (IOException) { return new string[0]; }
            catch (UnauthorizedAccessException) { return new string[0]; }
        }

        // 沒有 mods 或讀不了的回 null
        public static Game At(string kind, string instanceDir)
        {
            try
            {
                var root = instanceDir;
                if (kind == Game.Prism)
                {
                    root = Path.Combine(instanceDir, "minecraft");
                    if (!Directory.Exists(root)) root = Path.Combine(instanceDir, ".minecraft");
                }
                var paths = new GamePaths(root);
                if (!Directory.Exists(paths.Mods)) return null;
                var id = Path.GetFileName(instanceDir.TrimEnd('\\', '/'));
                var cfg = Path.Combine(instanceDir, "instance.cfg");
                if (kind == Game.Prism && !File.Exists(cfg)) return null;
                var name = kind == Game.Prism ? PrismConfig.Value(cfg, "name")
                    : kind == Game.Xmcl ? Get(Setting(Path.Combine(instanceDir, "instance.json")), "name") as string : null;
                var log = Path.Combine(paths.Root, "logs", "latest.log");
                return new Game
                {
                    Kind = kind, Id = id, Name = string.IsNullOrWhiteSpace(name) ? id : name, InstanceDir = Path.GetFullPath(instanceDir), Paths = paths,
                    LastPlayed = File.Exists(log) ? File.GetLastWriteTime(log) : DateTime.MinValue
                };
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is ArgumentException || e is NotSupportedException)
            {
                return null;
            }
        }

        [DllImport("shell32.dll", SetLastError = true)]
        static extern IntPtr CommandLineToArgvW([MarshalAs(UnmanagedType.LPWStr)] string line, out int count);

        [DllImport("kernel32.dll")]
        static extern IntPtr LocalFree(IntPtr memory);

        public static string[] Split(string line)
        {
            int n;
            var argv = CommandLineToArgvW(line, out n);
            if (argv == IntPtr.Zero) throw new Win32Exception();
            try { return Enumerable.Range(0, n).Select(i => Marshal.PtrToStringUni(Marshal.ReadIntPtr(argv, i * IntPtr.Size))).ToArray(); }
            finally { LocalFree(argv); }
        }

        // Prism 的命令列沒有遊戲位置，要靠 natives 那個參數認；其他啟動器給 --gameDir
        public static Game FromRunningJava(IEnumerable<string> commandLines)
        {
            const string Natives = "-Djava.library.path=";
            foreach (var line in commandLines.Where(l => !string.IsNullOrWhiteSpace(l)))
            {
                try
                {
                    var args = Split(line);
                    // 伺服器不是玩家的遊戲
                    if (args.Contains("nogui") || args.Contains("--nogui")) continue;
                    var at = Array.IndexOf(args, "--gameDir");
                    var dir = at >= 0 && at + 1 < args.Length ? args[at + 1]
                        : args.Where(a => a.StartsWith("--gameDir=")).Select(a => a.Substring(10)).FirstOrDefault();
                    Game game = null;
                    if (dir != null)
                    {
                        dir = Path.GetFullPath(dir).TrimEnd('\\');
                        var parent = Path.GetDirectoryName(dir);
                        bool prism = parent != null && File.Exists(Path.Combine(parent, "instance.cfg"));
                        game = At(prism ? Game.Prism : KindOf(dir, Game.Other), prism ? parent : dir);
                    }
                    else
                    {
                        var natives = args.Where(a => a.StartsWith(Natives)).Select(a => a.Substring(Natives.Length)).FirstOrDefault();
                        if (natives == null) continue;
                        // 中文路徑 Prism 會給短檔名，GetFullPath 會展開
                        var parent = Path.GetDirectoryName(Path.GetFullPath(natives).TrimEnd('\\'));
                        if (parent != null && File.Exists(Path.Combine(parent, "instance.cfg"))) game = At(Game.Prism, parent);
                    }
                    if (game != null) return game;
                }
                catch (Exception e) when (e is IOException || e is ArgumentException || e is NotSupportedException || e is Win32Exception) { }
            }
            return null;
        }

        // 要確定是斯碧卡，才不會把整套模組裝進別的遊戲。不指定一定要有哪個模組：缺的正好是那個的玩家會永遠裝不起來。只讀不寫
        // look：給回報用，記下這個遊戲為什麼算或不算
        public static bool Qualifies(Game g, Manifest m, Action<string> look = null)
        {
            var about = g.Launcher + "｜" + g.Paths.Root + "｜";
            Func<string, bool, bool> say = (why, ok) =>
            {
                if (look != null) look(about + why);
                return ok;
            };
            try
            {
                if (!Directory.Exists(g.Paths.Mods)) return say("沒有 mods", false);
                var jars = Directory.EnumerateFiles(g.Paths.Mods).Count(f => f.EndsWith(".jar", StringComparison.OrdinalIgnoreCase));
                if (jars < MinJars) return say("模組 " + jars + " 個，太少", false);
                var ids = new HashSet<string>(ModScan.Scan(g.Paths.Mods, HashCache.Load(g.Paths)).Where(x => x.Id != null).Select(x => x.Id));
                var hit = m.Mods.Count(e => ids.Contains(e.Id));
                return say("模組 " + jars + " 個，必裝對到 " + hit + "/" + m.Mods.Count, hit * 2 >= m.Mods.Count);
            }
            catch (IOException e) { return say("讀不了：" + e.Message, false); }
            catch (UnauthorizedAccessException e) { return say("讀不了：" + e.Message, false); }
        }
    }
}
