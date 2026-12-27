using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;

namespace SpicaUpdater
{
    // 安裝、換遊戲、進階、移除
    partial class App
    {
        // 可以重跑：重裝走同一條路
        void Install()
        {
            var m = FetchManifest();
            if (m == null) return;
            if (m.NeedsNewerUpdater)
            {
                if (Relaunch(m.Updater, "install")) return;
                ui.Ask(Screens.Problem());
                return;
            }
            var busy = Busy(Text.Caption);
            var game = Look().FirstOrDefault(g => !busy.IsCancellationRequested && GameFinder.Qualifies(g, m, Looked));
            if (busy.IsCancellationRequested) return;
            if (game == null) game = WaitForGame(m);
            while (game != null)
            {
                current = game;
                var pressed = ui.Ask(Screens.Install(game.Name));
                if (pressed == Text.Install)
                {
                    Apply(game);
                    return;
                }
                if (pressed == Text.WrongName) game = Choose(m);
                else if (pressed == Text.Advanced)
                {
                    var exit = Advanced(game, m);
                    if (exit == AdvancedExit.ChangeGame) game = Choose(m);
                    else if (exit == AdvancedExit.Uninstall)
                    {
                        Uninstall();
                        return;
                    }
                }
                else return;
            }
        }

        // 做事時先放會動的畫面；玩家按 X 就當作不做了
        CancellationTokenSource Busy(string title)
        {
            var quit = new CancellationTokenSource();
            ui.Show(Screens.Loading(title), x => quit.Cancel());
            return quit;
        }

        List<Game> Look()
        {
            foreach (var p in GameFinder.Places(roots)) Looked(p.Key + "｜" + p.Value + "｜" + (Directory.Exists(p.Value) ? "有這個資料夾" : "沒有這個資料夾"));
            return GameFinder.Find(roots);
        }

        void Looked(string line)
        {
            lock (looked)
                if (looked.Count < 30 && !looked.Contains(line)) looked.Add(line);
        }

        string ListUrl() { return ManifestUrl ?? Config.ManifestUrl(Load().Channel); }

        // 回 null 表示玩家不裝了
        Manifest FetchManifest()
        {
            while (true)
            {
                var quit = Busy(Text.Caption);
                for (int tries = 0; tries <= http.Retries && !quit.IsCancellationRequested; tries++)
                {
                    try
                    {
                        var m = Manifest.Parse(http.GetText(ListUrl(), quit.Token));
                        listVersion = m.Version;
                        return m;
                    }
                    catch (OperationCanceledException) { return null; }
                    catch (NetworkException) { }
                    catch (ContentException) { }
                    quit.Token.WaitHandle.WaitOne(http.RetryDelay);
                }
                if (quit.IsCancellationRequested || ui.Ask(Screens.Network()) != Text.Retry) return null;
            }
        }

        // 進階頁用：抓不到就算了，只是少了選裝項目
        Manifest TryManifest()
        {
            try { return Manifest.Parse(http.GetText(ListUrl(), CancellationToken.None)); }
            catch (Exception e) when (e is NetworkException || e is ContentException || e is ManifestException) { return null; }
        }

        Game Choose(Manifest m)
        {
            var busy = Busy(Text.Caption);
            var games = Look().Where(g => !busy.IsCancellationRequested && GameFinder.Qualifies(g, m, Looked)).ToList();
            if (busy.IsCancellationRequested) return null;
            if (games.Count >= 2)
            {
                var pressed = ui.Ask(Screens.PickGame(games.Select(g => new GameChoice
                {
                    Name = g.Name, Launcher = g.Launcher, Key = g.Paths.Root, LastPlayed = g.LastPlayed
                }).ToList()));
                var picked = games.FirstOrDefault(g => g.Paths.Root == pressed);
                if (picked != null) return picked;
            }
            return WaitForGame(m);
        }

        // 請玩家把遊戲打開，從正在跑的 java 認出是哪一個
        Game WaitForGame(Manifest m)
        {
            Game found = null;
            var rejected = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var since = new Stopwatch();
            Func<bool> look = () =>
            {
                if (since.IsRunning && since.Elapsed < FindPoll) return false;
                since.Restart();
                foreach (var line in machine.JavaCommandLines())
                {
                    var game = GameFinder.FromRunningJava(new[] { line });
                    // 命令列裡有登入資料，不能整行記下來
                    if (game == null) Looked("開著的 java｜" + (line == "" ? "看不到它的指令" : "讀不到位置"));
                    if (game == null || rejected.Contains(game.Paths.Root)) continue;
                    if (GameFinder.Qualifies(game, m, Looked))
                    {
                        found = game;
                        return true;
                    }
                    rejected.Add(game.Paths.Root);
                }
                return false;
            };
            if (ui.Ask(Screens.FindGame(), look) != AppWindow.Arrived) return null;
            return WaitClosed(found.Paths) ? found : null;
        }

        bool WaitClosed(GamePaths game)
        {
            return !machine.GameRunning(game) || ui.Ask(Screens.CloseGame(), () => !machine.GameRunning(game)) == AppWindow.Arrived;
        }

        // Prism 開著改它的設定會被蓋回去
        bool ClosePrism()
        {
            Func<bool> closed = () => machine.RunningPrism().Count == 0;
            var screen = Screens.ClosePrism();
            while (!closed())
            {
                var pressed = ui.Ask(screen, closed);
                if (pressed == AppWindow.Arrived) break;
                if (pressed != Text.CloseForMe) return false;
                machine.ClosePrism();
                screen.Waiting = true;
            }
            return true;
        }

        void Apply(Game game)
        {
            if (!WaitClosed(game.Paths)) return;
            var s = Load();
            bool same = Same(s.InstanceDir, game.InstanceDir), dropOld = s.Hooked && !same;
            var prism = machine.RunningPrism().FirstOrDefault(p => p != ""); // 關掉之前記下它在哪
            if ((game.Kind == Game.Prism || dropOld) && !ClosePrism()) return;

            Busy(Text.Updating);
            if (!Same(Self, Installed)) SelfUpdate.Place(Home, File.ReadAllBytes(Self));
            if (dropOld) Unhook(s);
            if (!same)
            {
                s.Hooked = s.HookKnown = false;
                s.HookOverride = s.HookPreLaunch = null;
            }
            s.Kind = game.Kind;
            s.GameId = game.Id;
            s.GameName = game.Name;
            s.InstanceDir = game.InstanceDir;
            s.GameRoot = game.Paths.Root;
            if (prism != null) s.PrismExe = prism;
            s.Save(Home);

            HookGame(game, s);
            s.Save(Home);
            MakeShortcuts(s.Hooked);

            var engine = NewEngine(game.Paths, ui.Host(false));
            engine.CheckBudget = FirstBudget;
            var quit = Busy(Text.Updating);
            if (RunUpdate(engine, "install", quit.Token)) return;

            var done = !s.Hooked ? Screens.DoneShortcut(game.Kind == Game.CurseForge ? string.Format(Text.PressPlay, game.Name) : game.Kind == Game.Xmcl ? string.Format(Text.PressLaunch, game.Name) : null, Path.GetFileNameWithoutExtension(PlayLink()))
                : Launcher.Find(roots, game, s.PrismExe) != null ? Screens.DonePrism() : Screens.DoneNoLauncher();
            var pressed = ui.Ask(done);
            ui.Close();
            if (pressed == Text.StartPlay) Launch(game);
        }

        void HookGame(Game game, Settings s)
        {
            if (game.Kind != Game.Prism)
            {
                s.Hooked = false;
                return;
            }
            var result = PrismConfig.Hook(InstanceCfg(game.InstanceDir), GlobalCfg(game.InstanceDir), Path.Combine(Home, "instance.cfg.bak"));
            s.Hooked = result.Status == HookStatus.Hooked || result.Status == HookStatus.AlreadyHooked;
            if (result.Status != HookStatus.Hooked) return;
            s.HookKnown = true;
            s.HookOverride = result.Undo.Override;
            s.HookPreLaunch = result.Undo.PreLaunch;
        }

        static string InstanceCfg(string instanceDir) { return Path.Combine(instanceDir, "instance.cfg"); }

        // 可攜版 Prism 的全域設定在實例資料夾上兩層；找不到就是一般安裝
        string GlobalCfg(string instanceDir)
        {
            const string Name = "prismlauncher.cfg";
            var up = Path.GetDirectoryName(Path.GetDirectoryName(instanceDir));
            var near = up == null ? null : Path.Combine(up, Name);
            return near != null && File.Exists(near) ? near : Path.Combine(roots.AppData, "PrismLauncher", Name);
        }

        void Unhook(Settings s)
        {
            if (s.InstanceDir == null) return;
            try
            {
                PrismConfig.Unhook(InstanceCfg(s.InstanceDir),
                    s.HookKnown ? new HookUndo { Override = s.HookOverride, PreLaunch = s.HookPreLaunch } : null);
            }
            // 改不了也沒關係：掛著的指令找不到程式一樣照常開遊戲
            catch (IOException e) { if (current != null) Io.Log(current.Paths, "拿不掉指令：" + e.Message); }
            catch (UnauthorizedAccessException e) { if (current != null) Io.Log(current.Paths, "拿不掉指令：" + e.Message); }
        }

        string Link(string name) { return Path.Combine(roots.Desktop, name + ".lnk"); }

        bool Ours(string link) { return string.Equals(Shortcut.Target(link), Installed, StringComparison.OrdinalIgnoreCase); }

        // 桌面上已經有玩家自己的「斯碧卡」時換一個名字，不蓋掉他的
        string PlayLink()
        {
            var link = Link(Text.ShortcutCurseForge);
            return !File.Exists(link) || Ours(link) ? link : Link(Text.ShortcutTaken);
        }

        // 掛上指令的人點捷徑是開進階；沒掛的人點捷徑是玩
        void MakeShortcuts(bool hooked)
        {
            if (hooked)
            {
                try { Shortcut.Create(Link(Text.ShortcutPrism), Installed, Join(ExtraArgs)); }
                // 少了這個捷徑一樣會自動更新
                catch (Exception e) { if (current != null) Io.Log(current.Paths, "建不了捷徑：" + e.Message); }
                RemoveShortcut(Text.ShortcutCurseForge);
                RemoveShortcut(Text.ShortcutTaken);
                return;
            }
            Shortcut.Create(PlayLink(), Installed, Join(new[] { "play" }.Concat(ExtraArgs)));
            RemoveShortcut(Text.ShortcutPrism);
        }

        // 只刪指向自己的，同名的可能是玩家自己的
        void RemoveShortcut(string name)
        {
            var link = Link(name);
            if (!Ours(link)) return;
            try { File.Delete(link); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        // 模組和備份在遊戲裡，不動
        void Uninstall()
        {
            var s = Load();
            if (s.Hooked && !ClosePrism()) return;
            if (s.Hooked) Unhook(s);
            RemoveShortcut(Text.ShortcutPrism);
            RemoveShortcut(Text.ShortcutCurseForge);
            RemoveShortcut(Text.ShortcutTaken);
            var settings = Path.Combine(Home, "settings.json");
            if (File.Exists(settings)) File.Delete(settings); // 先刪：資料夾晚點才清得掉
            ui.Ask(Screens.Removed());
            ui.Close();
            // 自己還在跑刪不掉自己，放到最後
            if (Directory.Exists(Home)) machine.DeleteLater(Home);
        }

        AdvancedExit ShowAdvanced()
        {
            var game = current = FromSettings(Load());
            if (game != null && !machine.GameRunning(game.Paths)) Engine.Recover(game.Paths);
            Busy(Text.Caption);
            var exit = Advanced(game, TryManifest());
            if (exit == AdvancedExit.ChangeGame)
            {
                var m = FetchManifest();
                if (m != null && m.NeedsNewerUpdater) Relaunch(m.Updater, "install");
                else if (m != null)
                {
                    var next = Choose(m);
                    if (next != null) Apply(current = next);
                }
            }
            else if (exit == AdvancedExit.Uninstall) Uninstall();
            return exit;
        }

        AdvancedExit Advanced(Game game, Manifest m)
        {
            var s = Load();
            var data = new AdvancedData
            {
                AskFirst = s.AskFirst, Paused = s.Paused, Report = ReportText,
                SetAskFirst = on => Remember(x => x.AskFirst = on),
                SetPaused = on => Remember(x => x.Paused = on)
            };
            if (game != null)
            {
                data.GameName = game.Name;
                if (Directory.Exists(game.Paths.Root)) Fill(data, game.Paths, m);
            }
            return ui.Advanced(data);
        }

        void Fill(AdvancedData data, GamePaths game, Manifest m)
        {
            var state = State.Load(game);
            data.CanRestore = state.LastBackup != null;
            data.Changes = Changes(game, state.LastBackup);
            if (m != null && !m.NeedsNewerUpdater)
            {
                var cache = HashCache.Load(game);
                var mods = ModScan.Scan(game.Mods, cache);
                foreach (var o in m.Options)
                    data.Options.Add(new OptionRow { Key = o.Key, Name = o.Name, Desc = o.Desc, On = Planner.IsChosen(o, mods, state) });
                if (m.Pack != null)
                {
                    bool on;
                    if (!state.Choices.TryGetValue(State.PackKey, out on)) on = PackState.Read(game, cache).Files.Count > 0;
                    data.Options.Add(new OptionRow { Key = State.PackKey, Name = Text.PackName, Desc = m.PackDesc, On = on });
                }
            }
            data.SetOption = (key, on) =>
            {
                try
                {
                    var now = State.Load(game);
                    // 在啟動器關掉的模組，記的是「有勾」而畫面是「沒勾」；先忘掉，重新勾才算數
                    if (key != State.PackKey) now.Choices.Remove(key);
                    now.Choose(key, on);
                    now.Save(game);
                }
                catch (IOException e) { Io.Log(game, "存不了勾選：" + e.Message); }
                catch (UnauthorizedAccessException e) { Io.Log(game, "存不了勾選：" + e.Message); }
            };
            data.GameOpen = () => machine.GameRunning(game);
            data.Restore = () => NewEngine(game, new SilentHost()).RestoreLast() == Outcome.Updated;
        }

        static List<string> Changes(GamePaths game, string backup)
        {
            var lines = new List<string>();
            if (backup == null) return lines;
            Journal done;
            try { done = Io.ReadJson<Journal>(Swapper.ListPath(game, ".spica-updater\\backup\\" + backup)); }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { return lines; }
            if (done == null) return lines;
            foreach (var step in done.Steps)
                lines.Add(step.To.StartsWith(".spica-updater", StringComparison.OrdinalIgnoreCase)
                    ? string.Format(Text.ChangeOut, Path.GetFileName(step.From))
                    : string.Format(Text.ChangeIn, Path.GetFileName(step.To)));
            return lines;
        }

        // 進階頁的還原在畫面執行緒跑，不能開視窗也不能等
        class SilentHost : IHost
        {
            public bool SkipRequested { get { return true; } }
            public void Begin(IList<string> notes, int files) { }
            public void Progress(int done, int total, double part) { }
            public bool AskFirst(IList<string> notes) { return false; }
            public void WaitGameClosed(bool waiting) { }
            public void WaitOther(bool waiting) { }
            public bool RetryNetwork() { return false; }
            public bool ManualFile(ModEntry m, Func<bool> arrived) { return false; }
            public void Problem() { }
        }
    }
}
