using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;

namespace SpicaUpdater
{
    interface IUpdateHost : IHost
    {
        bool WantsAdvanced { get; }
    }

    interface IUi
    {
        string Ask(Screen screen, Func<bool> until = null);
        void Show(Screen screen, Action<string> onChoice = null);
        void Close();
        AdvancedExit Advanced(AdvancedData data);
        IUpdateHost Host(bool advancedLink);
    }

    // 各個進入點。畫面、行程、網路都從外面給，測試才換得掉
    partial class App
    {
        readonly Roots roots;
        readonly IUi ui;
        readonly IMachine machine;
        readonly Http http;
        Game current; // 這次在處理哪個遊戲，回報和紀錄用
        readonly List<string> looked = new List<string>(); // 找遊戲時看過哪些地方，回報用
        string listVersion; // 還沒裝好、設定裡沒有時給回報用

        public string Self;                             // 正在執行的 exe
        public string ManifestUrl;                      // 測試版指定的清單
        public string InstanceMcDir;                    // Prism 給的 INST_MC_DIR
        public bool Relaunched;                         // 是更新完自己以後再開起來的
        public IList<string> ExtraArgs = new string[0]; // 重開自己、建捷徑時要一起帶的
        public TimeSpan FindPoll = TimeSpan.FromSeconds(3), GamePoll = TimeSpan.FromSeconds(1);
        public TimeSpan FirstBudget = TimeSpan.FromMinutes(5); // 第一次要算全部指紋
        public TimeSpan SelfUpdateBudget = TimeSpan.FromSeconds(10);

        public App(Roots roots, IUi ui, IMachine machine, Http http)
        {
            this.roots = roots;
            this.ui = ui;
            this.machine = machine;
            this.http = http;
        }

        string Home { get { return roots.Home; } }
        string Installed { get { return SelfUpdate.Installed(Home); } }

        public void Run(string verb)
        {
            SelfUpdate.Clean(Home);
            if (verb == "hook") Hook();
            else if (verb == "recover") Recover();
            else if (verb == "play") Play();
            else if (verb != "install" && Same(Self, Installed) && FromSettings(Load()) != null) ShowAdvanced();
            else Install();
            ui.Close();
        }

        // 沒料到的錯：開遊戲前的兩個指令安靜結束，其他告訴玩家遊戲照樣能玩
        public void Crashed(Exception e, string verb)
        {
            if (current != null) Io.Log(current.Paths, "出錯：" + e);
            Remember(s => s.LastResult = Stamp("出錯：" + e.Message));
            if (verb == "hook" || verb == "recover") return;
            ui.Ask(Screens.Problem());
            ui.Close();
            if (verb == "play" && current != null) Launch(current);
        }

        void Hook()
        {
            Settings s;
            // 設定讀不懂就不知道玩家有沒有按暫停，什麼都不做
            if (!Readable(out s)) return;
            var root = string.IsNullOrEmpty(InstanceMcDir) ? s.GameRoot : InstanceMcDir;
            if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) return;
            current = new Game { Kind = s.Kind, Name = s.GameName, Paths = new GamePaths(root) };
            var engine = NewEngine(current.Paths, ui.Host(false));
            // 在 Prism 複製遊戲時指令會一起複製，那份可能已經改成別的模組包
            if (!Same(root, s.GameRoot)) engine.Accepts = m => GameFinder.Qualifies(current, m);
            RunUpdate(engine, "hook", CancellationToken.None);
        }

        void Recover()
        {
            Settings s;
            var root = !string.IsNullOrEmpty(InstanceMcDir) ? InstanceMcDir : Readable(out s) ? s.GameRoot : null;
            if (!string.IsNullOrEmpty(root) && Directory.Exists(root)) Engine.Recover(new GamePaths(root));
        }

        void Play()
        {
            var game = current = FromSettings(Load());
            if (game == null)
            {
                Install();
                return;
            }
            var host = ui.Host(true);
            if (RunUpdate(NewEngine(game.Paths, host), "play", CancellationToken.None)) return;
            if (host.WantsAdvanced && ShowAdvanced() != AdvancedExit.Closed) return;
            Launch(game);
        }

        Engine NewEngine(GamePaths game, IHost host)
        {
            var s = Load(); // 這份只給這次用，不存回去
            s.ManifestUrl = ManifestUrl ?? Config.ManifestUrl(s.Channel);
            s.DownloadsDir = s.DownloadsDir ?? roots.Downloads;
            return new Engine(game, s, host, http, () => machine.GameRunning(game)) { GamePoll = GamePoll };
        }

        // 跑一次更新，順便更新自己。回 true 表示整件事已經交給新版做完了
        bool RunUpdate(Engine engine, string verb, CancellationToken ct)
        {
            var outcome = engine.Run(ct);
            ui.Close();
            var latest = engine.Latest;
            Remember(s =>
            {
                s.LastResult = Stamp(Describe(outcome));
                if (latest != null && latest.Version != null) s.ListVersion = latest.Version;
            });
            if (outcome == Outcome.NeedUpdater) return Relaunch(latest.Updater, verb);
            if (SelfUpdate.Newer(latest) && File.Exists(Installed)) SelfUpdate.Fetch(http, latest.Updater, Home, SelfUpdateBudget, machine.Works);
            return false;
        }

        bool Relaunch(UpdaterInfo u, string verb)
        {
            if (Relaunched || u == null || !SelfUpdate.Fetch(http, u, Home, SelfUpdateBudget, machine.Works)) return false;
            var info = new ProcessStartInfo(Installed, Join(new[] { verb }.Concat(ExtraArgs))) { UseShellExecute = false };
            info.EnvironmentVariables[SelfUpdate.Marker] = "1";
            machine.Wait(info);
            return true;
        }

        void Launch(Game game)
        {
            var info = Launcher.Find(roots, game, Load().PrismExe);
            if (info != null && machine.Start(info)) return;
            ui.Ask(Screens.DoneNoLauncher());
            ui.Close();
        }

        static string Describe(Outcome outcome)
        {
            switch (outcome)
            {
                case Outcome.Nothing: return "沒有要更新的";
                case Outcome.Updated: return "更新好了";
                case Outcome.Skipped: return "這次跳過";
                case Outcome.Offline: return "連不上";
                case Outcome.Paused: return "暫停中";
                case Outcome.NeedUpdater: return "更新器太舊";
                default: return "沒更新到";
            }
        }

        static string Stamp(string what) { return what + "（" + DateTime.Now.ToString("yyyy-MM-dd HH:mm") + "）"; }

        public string ReportText()
        {
            // 在畫面執行緒呼叫，丟例外會整個關掉
            try
            {
                var s = Load();
                var game = current ?? FromSettings(s);
                s.ListVersion = s.ListVersion ?? listVersion;
                if (game == null) s.LastResult = s.LastResult ?? "找不到遊戲";
                lock (looked) return Report.Make(roots, s, game, looked);
            }
            catch (Exception e) { return Report.Hide("回報產生不了：" + e.Message, roots.UserProfile); }
        }

        Settings Load()
        {
            Settings s;
            return Readable(out s) ? s : new Settings();
        }

        bool Readable(out Settings s)
        {
            s = null;
            try { s = Io.ReadJson<Settings>(Path.Combine(Home, "settings.json")); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            return s != null;
        }

        // 改一兩個欄位。讀不懂的設定檔不蓋掉
        void Remember(Action<Settings> change)
        {
            Settings s;
            if (!Readable(out s))
            {
                if (File.Exists(Path.Combine(Home, "settings.json"))) return;
                s = new Settings();
            }
            change(s);
            try { s.Save(Home); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        static Game FromSettings(Settings s)
        {
            if (string.IsNullOrEmpty(s.GameRoot)) return null;
            // 第 1 版把 Prism 以外的都記成 CurseForge，重新認一次
            var kind = s.Kind == Game.Prism ? s.Kind : GameFinder.KindOf(s.GameRoot, s.Kind);
            return new Game { Kind = kind, Id = s.GameId, Name = s.GameName, InstanceDir = s.InstanceDir, Paths = new GamePaths(s.GameRoot) };
        }

        static bool Same(string a, string b)
        {
            return a != null && b != null && string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);
        }

        static string Join(IEnumerable<string> args) { return string.Join(" ", args.Where(a => a != "").Select(Quote)); }

        // Windows 命令列的引號規則
        public static string Quote(string arg)
        {
            if (arg.Length > 0 && arg.IndexOfAny(new[] { ' ', '\t', '"' }) < 0) return arg;
            return "\"" + Regex.Replace(Regex.Replace(arg, @"(\\*)""", "$1$1\\\""), @"(\\+)$", "$1$1") + "\"";
        }
    }
}
