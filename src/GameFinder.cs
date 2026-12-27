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
        public const string Prism = "prism", CurseForge = "curseforge";

        public string Kind, Id, Name, InstanceDir;
        public GamePaths Paths;
        public DateTime LastPlayed;
    }

    static class GameFinder
    {
        public const int MinJars = 40; // 比這少的不用打開來看

        // 全部找得到的遊戲，最近玩的在前面（還沒挑合不合格）
        public static List<Game> Find(Roots roots)
        {
            var games = new List<Game>();
            var data = Path.Combine(roots.AppData, "PrismLauncher");
            foreach (var dir in Folders(PrismInstances(data)))
                if (File.Exists(Path.Combine(dir, "instance.cfg"))) Add(games, Game.Prism, dir);
            foreach (var dir in CurseForgeInstances(roots).SelectMany(Folders)) Add(games, Game.CurseForge, dir);
            return games.OrderByDescending(g => g.LastPlayed).ToList();
        }

        // CurseForge 可以把遊戲放到別的硬碟。位置記在登錄檔和 storage.json，不同版本不一定兩邊都有
        public static List<string> CurseForgeInstances(Roots roots)
        {
            var found = new List<string>();
            foreach (var root in new[] { roots.CurseForgeSetting, CurseForgeStorage(roots), Path.Combine(roots.UserProfile, "curseforge", "minecraft") })
            {
                if (string.IsNullOrWhiteSpace(root)) continue;
                try { found.Add(Path.GetFullPath(Path.Combine(root.Trim(), "Instances"))); }
                catch (Exception e) when (e is ArgumentException || e is NotSupportedException || e is IOException || e is SecurityException) { }
            }
            return found.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }

        // minecraft-settings 的值是包在字串裡的 JSON
        static string CurseForgeStorage(Roots roots)
        {
            try
            {
                var all = Io.ReadJson<Dictionary<string, object>>(Path.Combine(roots.AppData, "CurseForge", "storage.json"));
                object value;
                if (all == null || !all.TryGetValue("minecraft-settings", out value)) return null;
                var set = value is string ? Io.Json().DeserializeObject((string)value) : value;
                return set is Dictionary<string, object> && ((Dictionary<string, object>)set).TryGetValue("minecraftRoot", out value) ? value as string : null;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is ArgumentException || e is InvalidOperationException) { return null; }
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

        static void Add(List<Game> games, string kind, string dir)
        {
            var game = At(kind, dir);
            if (game != null) games.Add(game);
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
                var name = kind == Game.Prism ? PrismConfig.Value(Path.Combine(instanceDir, "instance.cfg"), "name") : "";
                var log = Path.Combine(paths.Root, "logs", "latest.log");
                return new Game
                {
                    Kind = kind, Id = id, Name = name == "" ? id : name, InstanceDir = Path.GetFullPath(instanceDir), Paths = paths,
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

        static string[] Split(string line)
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
                        game = At(prism ? Game.Prism : Game.CurseForge, prism ? parent : dir);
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
            var about = g.Kind + "｜" + g.Paths.Root + "｜";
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
