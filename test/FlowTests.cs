using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace SpicaUpdater.Tests
{
    class UiHost : FakeHost, IUpdateHost
    {
        public bool Advanced;
        public bool WantsAdvanced { get { return Advanced; } }
    }

    // 沒指定答案時：大按鈕照按，等待中的畫面等條件成立，其他當作按 X
    class FakeUi : IUi
    {
        public readonly List<Screen> Asked = new List<Screen>();
        public readonly Dictionary<string, Queue<Func<Screen, Func<bool>, string>>> Answers = new Dictionary<string, Queue<Func<Screen, Func<bool>, string>>>();
        public readonly UiHost Updating = new UiHost();
        public readonly List<bool> Links = new List<bool>();
        public readonly Queue<Func<AdvancedData, AdvancedExit>> OnAdvanced = new Queue<Func<AdvancedData, AdvancedExit>>();
        public AdvancedData Data;
        public int Advances;

        public void On(string title, params string[] presses)
        {
            foreach (var p in presses)
            {
                var press = p;
                On(title, (s, u) => press);
            }
        }

        public void On(string title, Func<Screen, Func<bool>, string> answer)
        {
            if (!Answers.ContainsKey(title)) Answers[title] = new Queue<Func<Screen, Func<bool>, string>>();
            Answers[title].Enqueue(answer);
        }

        public bool Saw(string title) { return Asked.Any(s => s.Title == title); }

        public string Ask(Screen screen, Func<bool> until = null)
        {
            Asked.Add(screen);
            Check.True(Asked.Count < 40, "畫面一直跳：" + screen.Title);
            Queue<Func<Screen, Func<bool>, string>> queue;
            if (Answers.TryGetValue(screen.Title, out queue) && queue.Count > 0) return queue.Dequeue()(screen, until);
            if (screen.Button == Text.Install || screen.Button == Text.StartPlay) return screen.Button;
            if (until != null)
                for (var watch = Stopwatch.StartNew(); watch.ElapsedMilliseconds < 3000; Thread.Sleep(5))
                    if (until()) return AppWindow.Arrived;
            return screen.OnClose;
        }

        public void Show(Screen screen, Action<string> onChoice = null) { }
        public void Close() { }

        public AdvancedExit Advanced(AdvancedData data)
        {
            Data = data;
            Advances++;
            return OnAdvanced.Count > 0 ? OnAdvanced.Dequeue()(data) : AdvancedExit.Closed;
        }

        public IUpdateHost Host(bool advancedLink)
        {
            Links.Add(advancedLink);
            return Updating;
        }
    }

    class FakeMachine : IMachine
    {
        public readonly List<string> Java = new List<string>(), Prism = new List<string>(), Deleted = new List<string>();
        public readonly List<ProcessStartInfo> Started = new List<ProcessStartInfo>(), Waited = new List<ProcessStartInfo>();
        public Func<GamePaths, bool> Running = g => false;
        public int Closes;

        public IList<string> JavaCommandLines() { return Java; }
        public IList<string> RunningPrism() { return Prism.ToList(); }
        public void ClosePrism() { Closes++; Prism.Clear(); }
        public bool GameRunning(GamePaths game) { return Running(game); }
        public bool Start(ProcessStartInfo info) { Started.Add(info); return true; }
        public void Wait(ProcessStartInfo info) { Waited.Add(info); }
        public bool Works(string exe) { return true; }
        public void DeleteLater(string dir) { Deleted.Add(dir); }
    }

    // 一台假電腦：換掉所有位置、假清單伺服器、下載來的安裝檔
    class Pc : IDisposable
    {
        public static readonly byte[] Npc = Make.Jar("customnpcs", "1"), Mts = Make.Jar("mts", "1"), Old = Make.Jar("alpha", "1"), New = Make.Jar("alpha", "2");
        public static readonly byte[] Exe = Encoding.UTF8.GetBytes("MZ 假的更新器");

        public readonly Roots Roots = Roots.Under(Sandbox.Dir());
        public readonly Server Server = new Server();
        public readonly M List = new M();
        public readonly FakeUi Ui = new FakeUi();
        public readonly FakeMachine Machine = new FakeMachine();
        public readonly string Download, PrismExe;
        public string InstanceMcDir;
        public bool Relaunched;
        public App App;

        public Pc()
        {
            Download = Make.Put(Roots.Downloads, "點我安裝-斯碧卡更新器.exe", Exe);
            PrismExe = Make.Put(Path.Combine(Roots.LocalAppData, "Programs", "PrismLauncher"), "prismlauncher.exe", new byte[] { 1 });
            Server.Route("manifest.json", n => new Reply { Body = Encoding.UTF8.GetBytes(List.Json()) });
            List.Mod("customnpcs", "customnpcs.jar", Npc, Server.Url("n.jar")).Mod("mts", "mts.jar", Mts, Server.Url("m.jar"))
                .Mod("alpha", "alpha-2.jar", New, Server.Url("alpha-2.jar"));
            Server.Serve("alpha-2.jar", New);
        }

        public string Installed { get { return Path.Combine(Roots.Home, "SpicaUpdater.exe"); } }
        public Settings Settings { get { return Settings.Load(Roots.Home); } }
        public string Desktop(string name) { return Path.Combine(Roots.Desktop, name + ".lnk"); }

        public void Run(string verb, bool fromInstalled = false)
        {
            App = new App(Roots, Ui, Machine, World.FastHttp())
            {
                Self = fromInstalled ? Installed : Download, ManifestUrl = Server.Url("manifest.json"),
                InstanceMcDir = InstanceMcDir, Relaunched = Relaunched, FindPoll = TimeSpan.Zero, GamePoll = TimeSpan.FromMilliseconds(5)
            };
            App.Run(verb);
        }

        static void Fill(string root, int daysAgo)
        {
            var mods = Path.Combine(root, "mods");
            SystemTests.Spica(mods, 40);
            Make.Put(mods, "alpha-1.jar", Old);
            var log = Make.Put(Path.Combine(root, "logs"), "latest.log", new byte[0]);
            File.SetLastWriteTime(log, DateTime.Now.AddDays(-daysAgo));
        }

        public string Prism(string name, int daysAgo = 0, string extra = "")
        {
            var dir = Path.Combine(Roots.AppData, "PrismLauncher", "instances", name);
            Make.Put(dir, "instance.cfg", Encoding.UTF8.GetBytes("[General]\r\nname=" + name + "\r\n" + extra + "\r\n[UI]\r\na=1\r\n"));
            Fill(Path.Combine(dir, "minecraft"), daysAgo);
            return dir;
        }

        public string CurseForge(string dir = null, int daysAgo = 0)
        {
            dir = dir ?? Path.Combine(Roots.UserProfile, "curseforge", "minecraft", "Instances", "Aden 的包");
            Fill(dir, daysAgo);
            return dir;
        }

        public static string Cfg(string instance) { return Encoding.UTF8.GetString(File.ReadAllBytes(Path.Combine(instance, "instance.cfg"))); }
        public static bool Updated(string root) { return File.Exists(Path.Combine(root, "mods", "alpha-2.jar")) && !File.Exists(Path.Combine(root, "mods", "alpha-1.jar")); }

        public void Dispose() { Server.Dispose(); }
    }

    static class FlowTests
    {
        static string Done(string shortcut) { return string.Format(Text.DoneShortcut, shortcut); }

        [Test]
        static void 桌面已經有玩家的斯碧卡_不蓋掉也不刪掉()
        {
            using (var pc = new Pc())
            {
                pc.CurseForge();
                var his = pc.Desktop(Text.ShortcutCurseForge);
                Shortcut.Create(his, pc.PrismExe, "他的");
                var before = Io.Sha256(his);
                pc.Run("");
                pc.Run("install");
                Check.Eq(before, Io.Sha256(his), "沒蓋掉");
                Check.Eq(pc.Installed, Shortcut.Target(pc.Desktop(Text.ShortcutTaken)), "換個名字");
                Check.True(pc.Ui.Saw(Done(Text.ShortcutTaken)), "告訴他點哪一個");
                pc.Ui.OnAdvanced.Enqueue(d => AdvancedExit.Uninstall);
                pc.Run("", true);
                Check.True(File.Exists(his) && !File.Exists(pc.Desktop(Text.ShortcutTaken)), "只移掉自己的");
            }
        }

        [Test]
        static void 複製出來改成別的模組包就不動它()
        {
            using (var pc = new Pc())
            {
                Installed(pc);
                var same = Path.Combine(pc.Prism("複製的"), "minecraft");
                var other = Path.Combine(pc.Prism("別的模組包"), "minecraft");
                foreach (var id in new[] { "customnpcs", "mts" }) File.Delete(Path.Combine(other, "mods", id + ".jar"));
                Make.Put(Path.Combine(other, "mods"), "other.jar", Make.Jar("other", "1"));
                Make.Put(Path.Combine(other, "mods"), "other2.jar", Make.Jar("other2", "1"));
                pc.InstanceMcDir = other;
                pc.Run("hook", true);
                Check.True(!Pc.Updated(other), "別的模組包不動");
                pc.InstanceMcDir = same;
                pc.Run("hook", true);
                Check.True(Pc.Updated(same), "還是斯碧卡的照常更新");
            }
        }

        [Test]
        static void Prism安裝_再裝一次_移除後設定檔原樣()
        {
            using (var pc = new Pc())
            {
                var dir = pc.Prism("斯碧卡 第一");
                var before = Pc.Cfg(dir);
                pc.Run("");
                Check.Eq(Text.InstallTitle + "," + Text.DonePrism, string.Join(",", pc.Ui.Asked.Select(s => s.Title)), "畫面");
                Check.True(pc.Ui.Asked[0].Footer.Contains("斯碧卡 第一"), "遊戲名稱");
                Check.True(File.ReadAllBytes(pc.Installed).SequenceEqual(Pc.Exe), "放好程式");
                var s = pc.Settings;
                Check.True(s.Hooked && s.Kind == Game.Prism && s.GameId == "斯碧卡 第一" && s.GameRoot == Path.Combine(dir, "minecraft"), "設定");
                Check.True(s.ManifestUrl == null && s.DownloadsDir == null, "臨時的值不存");
                Check.True(Pc.Cfg(dir).Contains("OverrideCommands=true") && Pc.Cfg(dir).Contains("SpicaUpdater.exe hook"), "掛上");
                string target, args;
                Check.True(Shortcut.Read(pc.Desktop(Text.ShortcutPrism), out target, out args) && target == pc.Installed && args == "", "進階捷徑");
                Check.True(!File.Exists(pc.Desktop(Text.ShortcutCurseForge)), "不建玩的捷徑");
                Check.True(Pc.Updated(s.GameRoot), "第一次更新");
                var start = pc.Machine.Started.Single();
                Check.Eq(pc.PrismExe, start.FileName, "開 Prism");
                Check.Eq("--launch \"斯碧卡 第一\"", start.Arguments, "開哪一個");

                pc.Run("install");
                Check.True(pc.Settings.Hooked && pc.Settings.HookKnown, "重裝還是掛著、記得原樣");

                pc.Ui.OnAdvanced.Enqueue(d => AdvancedExit.Uninstall);
                pc.Run("", true);
                Check.Eq(before, Pc.Cfg(dir), "指令拿掉後一樣");
                Check.True(!File.Exists(pc.Desktop(Text.ShortcutPrism)), "捷徑拿掉");
                Check.True(!File.Exists(Path.Combine(pc.Roots.Home, "settings.json")), "設定刪掉");
                Check.Eq(pc.Roots.Home, pc.Machine.Deleted.Single(), "延後刪資料夾");
                Check.True(pc.Ui.Saw(Text.Removed), "告訴玩家");
                Check.True(Pc.Updated(s.GameRoot) && Directory.Exists(Path.Combine(s.GameRoot, ".spica-updater", "backup")), "模組和備份留著");
            }
        }

        [Test]
        static void Prism開著要先關_不關就什麼都不寫()
        {
            using (var pc = new Pc())
            {
                var dir = pc.Prism("a");
                var before = Pc.Cfg(dir);
                pc.Machine.Prism.Add(pc.PrismExe);
                pc.Ui.On(Text.ClosePrism, (s, until) => null);
                pc.Run("");
                Check.Eq(before, Pc.Cfg(dir), "沒動");
                Check.True(!Directory.Exists(pc.Roots.Home) && !Pc.Updated(Path.Combine(dir, "minecraft")) && pc.Machine.Closes == 0, "什麼都沒做");

                var other = Make.Put(Path.Combine(pc.Roots.UserProfile, "可攜 版"), "prismlauncher.exe", new byte[] { 1 });
                pc.Machine.Prism[0] = other;
                pc.Ui.On(Text.ClosePrism, Text.CloseForMe);
                pc.Run("");
                Check.Eq(1, pc.Machine.Closes, "幫忙關");
                Check.Eq(other, pc.Settings.PrismExe, "記下位置");
                Check.Eq(other, pc.Machine.Started.Single().FileName, "用記下的開");
            }
        }

        [Test]
        static void 遊戲開著要先等()
        {
            using (var pc = new Pc())
            {
                pc.Prism("a");
                int polls = 0;
                pc.Machine.Running = g => ++polls < 4;
                pc.Run("");
                Check.True(pc.Ui.Saw(Text.CloseGame), "請他離開");
                Check.True(Pc.Updated(pc.Settings.GameRoot), "關掉後繼續");
            }
        }

        [Test]
        static void 有自訂指令就改用捷徑()
        {
            using (var pc = new Pc())
            {
                var dir = pc.Prism("a", 0, "WrapperCommand=x.exe\r\n");
                var before = Pc.Cfg(dir);
                pc.Run("");
                Check.Eq(before, Pc.Cfg(dir), "一個字都不改");
                Check.True(!pc.Settings.Hooked, "沒掛");
                string target, args;
                Check.True(Shortcut.Read(pc.Desktop(Text.ShortcutCurseForge), out target, out args) && args == "play", "玩的捷徑");
                var done = pc.Ui.Asked.Last();
                Check.True(done.Title == Done(Text.ShortcutCurseForge) && done.Under == null, "不提 CurseForge");
                Check.Eq("--launch a", pc.Machine.Started.Single().Arguments, "開 Prism");
            }
        }

        [Test]
        static void CurseForge_捷徑和打開啟動器()
        {
            using (var pc = new Pc())
            {
                pc.CurseForge();
                var lnk = Path.Combine(pc.Roots.StartMenu, "Programs", "CurseForge.lnk");
                Shortcut.Create(lnk, pc.PrismExe, "");
                pc.Run("");
                var done = pc.Ui.Asked.Last();
                Check.True(done.Title == Done(Text.ShortcutCurseForge) && done.Under.Contains("Aden 的包"), "提示按哪一個");
                Check.Eq(lnk, pc.Machine.Started.Single().FileName, "開 CurseForge");
                Check.Eq(0, pc.Machine.Closes, "不管 Prism");

                File.Delete(lnk);
                pc.Run("play", true);
                Check.True(pc.Ui.Saw(Text.Done), "找不到啟動器");
                Check.True(pc.Ui.Links.Last(), "更新視窗有進階");
            }
        }

        [Test]
        static void Prism找不到啟動器()
        {
            using (var pc = new Pc())
            {
                pc.Prism("a");
                File.Delete(pc.PrismExe);
                pc.Run("");
                Check.Eq(Text.Done, pc.Ui.Asked.Last().Title, "照平常開遊戲");
            }
        }

        [Test]
        static void 找不到遊戲_等他打開()
        {
            using (var pc = new Pc())
            {
                var custom = pc.CurseForge(Path.Combine(pc.Roots.UserProfile, "別的地方", "包"));
                var plain = Path.Combine(pc.Roots.UserProfile, "原版");
                Directory.CreateDirectory(Path.Combine(plain, "mods"));
                pc.Machine.Java.Add("java -jar server.jar nogui");
                pc.Machine.Java.Add("javaw --gameDir \"" + plain + "\"");
                int polls = 0;
                pc.Machine.Running = g => polls++ < 3;
                pc.Ui.On(Text.FindGame, (s, until) =>
                {
                    Check.True(!until(), "只有不合格的");
                    pc.Machine.Java.Add("javaw --gameDir \"" + custom + "\"");
                    Check.True(until(), "找到了");
                    return AppWindow.Arrived;
                });
                Shortcut.Create(Path.Combine(pc.Roots.StartMenu, "CurseForge.lnk"), pc.PrismExe, "");
                pc.Run("");
                Check.Eq(Text.FindGame + "," + Text.CloseGame + "," + Text.InstallTitle + "," + Done(Text.ShortcutCurseForge) + "," + Text.Done,
                    string.Join(",", pc.Ui.Asked.Select(s => s.Title)), "畫面順序");
                Check.True(pc.Machine.Started.Count == 0 && pc.Ui.Asked[3].Under == null, "不知道是哪個啟動器，不亂開別的");
                Check.Eq(custom, pc.Settings.GameRoot, "裝到找到的那個");
            }
        }

        static void Cmd(string line)
        {
            using (var p = Process.Start(new ProcessStartInfo("cmd.exe", "/d /c \"" + line + "\"") { UseShellExecute = false, CreateNoWindow = true })) p.WaitForExit();
        }

        // XMCL 的模組是跟共用庫同一份內容的硬連結，材質包資料夾可以整個連到共用的
        [Test]
        static void XMCL_換檔不弄壞共用的模組_捷徑打開XMCL()
        {
            using (var pc = new Pc())
            {
                var data = Path.Combine(pc.Roots.UserProfile, ".minecraftx");
                var game = Path.Combine(data, "instances", "aden");
                SystemTests.XmclGame(game, "斯碧卡");
                Make.Put(Path.Combine(pc.Roots.AppData, "xmcl"), "root", Encoding.UTF8.GetBytes(data));
                pc.CurseForge(game);
                var shared = Path.Combine(data, "mods", "alpha-1.jar");
                Directory.CreateDirectory(Path.GetDirectoryName(shared));
                File.Move(Path.Combine(game, "mods", "alpha-1.jar"), shared);
                Cmd("mklink /H \"" + Path.Combine(game, "mods", "alpha-1.jar") + "\" \"" + shared + "\"");
                Check.True(File.Exists(Path.Combine(game, "mods", "alpha-1.jar")), "連結建好了");
                var packs = Path.Combine(data, "resourcepacks");
                Make.Put(packs, "SPICA-pack-v1.zip", Pc.Old);
                Cmd("mklink /J \"" + Path.Combine(game, "resourcepacks") + "\" \"" + packs + "\"");
                var pack = Make.Jar("pack", "2");
                pc.Server.Serve("pack-2.zip", pack);
                pc.List.WithPack("SPICA-pack-v2.zip", pack, pc.Server.Url("pack-2.zip"));

                var exe = Make.Put(Path.Combine(pc.Roots.UserProfile, "我的程式"), "X Minecraft Launcher.exe", new byte[] { 1 });
                pc.Roots.XmclCommand = "\"" + exe + "\" \"%1\"";
                pc.Run("");
                Check.True(Pc.Updated(game), "更新好了：" + pc.App.ReportText());
                Check.True(File.ReadAllBytes(shared).SequenceEqual(Pc.Old), "共用的那份沒變");
                Check.True(File.Exists(Path.Combine(packs, "SPICA-pack-v2.zip")) && !File.Exists(Path.Combine(packs, "SPICA-pack-v1.zip")), "材質包換好了");
                var done = pc.Ui.Asked.Last();
                Check.True(done.Title == Done(Text.ShortcutCurseForge) && done.Under == string.Format(Text.PressLaunch, "斯碧卡"), "提示：" + done.Under);
                Check.Eq(exe, pc.Machine.Started.Single().FileName, "打開 XMCL");
                Check.True(!pc.Settings.Hooked && pc.Settings.Kind == Game.Xmcl, "用捷徑");

                // 第 1 版把它當成 CurseForge 記下來的，之後點捷徑也要開對
                var s = pc.Settings;
                s.Kind = Game.CurseForge;
                s.Save(pc.Roots.Home);
                pc.Run("play", true);
                Check.Eq(exe, pc.Machine.Started.Last().FileName, "舊設定");
                Check.Eq(2, pc.Machine.Started.Count, "開了兩次");
            }
        }

        [Test]
        static void 找不到遊戲_問管理員看得出找過哪裡()
        {
            using (var pc = new Pc())
            {
                var few = Path.Combine(pc.Roots.UserProfile, "curseforge", "minecraft", "Instances", "小包");
                Make.Put(Path.Combine(few, "mods"), "alpha-1.jar", Pc.Old);
                pc.Machine.Java.Add("");
                pc.Machine.Java.Add("javaw --accessToken 很秘密 -jar x.jar");
                var report = "";
                pc.Ui.On(Text.FindGame, (s, until) =>
                {
                    until();
                    until();
                    report = pc.App.ReportText();
                    return null;
                });
                pc.Run("");
                Check.True(report.Contains("小包") && report.Contains("模組 1 個"), "找到但不合格的：" + report);
                Check.True(report.Contains("讀不到位置"), "開著但認不出來的");
                Check.True(!report.Contains("很秘密"), "登入資料不能進報告");
                Check.True(!report.Contains(pc.Roots.UserProfile), "使用者資料夾遮掉");
            }
        }

        [Test]
        static void 清單抓不到_選先玩就結束_再試會繼續()
        {
            using (var pc = new Pc())
            {
                pc.Prism("a");
                pc.Server.Route("manifest.json", n => new Reply { Status = 503 });
                pc.Run("");
                Check.Eq(Text.Network, pc.Ui.Asked.Single().Title, "網路畫面");
                Check.True(pc.Server.Hits("manifest.json") > 1, "先自己重試");
                Check.True(!Directory.Exists(pc.Roots.Home), "什麼都沒做");

                pc.Ui.On(Text.Network, (s, u) =>
                {
                    pc.Server.Route("manifest.json", n => new Reply { Body = Encoding.UTF8.GetBytes(pc.List.Json()) });
                    return Text.Retry;
                });
                pc.Run("");
                Check.True(pc.Settings.Hooked, "裝好了");
            }
        }

        [Test]
        static void 名字不對_挑另一個_都不是就去找()
        {
            using (var pc = new Pc())
            {
                var recent = pc.Prism("最近的");
                var older = pc.Prism("舊的", 5);
                pc.Ui.On(Text.InstallTitle, Text.WrongName);
                pc.Ui.On(Text.PickGame, (s, u) => s.Games.Single(g => g.Name == "舊的").Key);
                pc.Run("");
                Check.Eq("舊的", pc.Settings.GameName, "挑的那個");
                Check.True(Pc.Cfg(older).Contains("SpicaUpdater") && !Pc.Cfg(recent).Contains("SpicaUpdater"), "只掛挑的");

                pc.Ui.Asked.Clear();
                pc.Ui.On(Text.InstallTitle, Text.WrongName);
                pc.Ui.On(Text.PickGame, Text.NoneOfThese);
                pc.Run("install");
                Check.True(pc.Ui.Saw(Text.FindGame), "都不是就去找");
            }
        }

        [Test]
        static void 只有一個合格的_名字不對就去找()
        {
            using (var pc = new Pc())
            {
                pc.Prism("a");
                pc.Ui.On(Text.InstallTitle, Text.WrongName);
                pc.Run("");
                Check.True(pc.Ui.Saw(Text.FindGame) && !pc.Ui.Saw(Text.PickGame), "不用挑");
            }
        }

        [Test]
        static void 換一個遊戲_舊的指令拿掉()
        {
            using (var pc = new Pc())
            {
                var a = pc.Prism("甲");
                var b = pc.Prism("乙", 5);
                var beforeA = Pc.Cfg(a);
                var curse = pc.CurseForge(null, 9);
                pc.Run("");
                Check.True(Pc.Cfg(a).Contains("SpicaUpdater"), "先裝甲");

                pc.Ui.OnAdvanced.Enqueue(d => AdvancedExit.ChangeGame);
                pc.Ui.On(Text.PickGame, (s, u) => s.Games.Single(g => g.Name == "乙").Key);
                pc.Run("", true);
                Check.Eq(beforeA, Pc.Cfg(a), "甲原樣");
                Check.True(Pc.Cfg(b).Contains("SpicaUpdater") && pc.Settings.GameName == "乙" && Pc.Updated(pc.Settings.GameRoot), "乙裝好");

                pc.Machine.Prism.Add(pc.PrismExe);
                pc.Ui.On(Text.ClosePrism, Text.CloseForMe);
                pc.Ui.OnAdvanced.Enqueue(d => AdvancedExit.ChangeGame);
                pc.Ui.On(Text.PickGame, (s, u) => s.Games.Single(g => g.Launcher == "CurseForge").Key);
                pc.Run("", true);
                Check.True(!Pc.Cfg(b).Contains("SpicaUpdater") && pc.Machine.Closes == 1, "換到 CurseForge 也要關 Prism、拿指令");
                Check.True(!pc.Settings.Hooked && pc.Settings.GameRoot == curse, "新的");
                Check.True(File.Exists(pc.Desktop(Text.ShortcutCurseForge)) && !File.Exists(pc.Desktop(Text.ShortcutPrism)), "捷徑跟著換");
            }
        }

        static string Installed(Pc pc)
        {
            pc.Prism("a");
            pc.Run("");
            var root = pc.Settings.GameRoot;
            pc.Ui.Asked.Clear();
            pc.Machine.Started.Clear();
            pc.Ui.Links.Clear();
            return root;
        }

        static void Stale(string root)
        {
            File.Delete(Path.Combine(root, "mods", "alpha-2.jar"));
            Make.Put(Path.Combine(root, "mods"), "alpha-1.jar", Pc.Old);
        }

        [Test]
        static void hook_照INST_MC_DIR更新_不開啟動器()
        {
            using (var pc = new Pc())
            {
                var root = Installed(pc);
                Stale(root);
                pc.Run("hook", true);
                Check.True(Pc.Updated(root), "用設定裡的");
                Stale(root);
                var copy = Path.Combine(pc.Prism("複製的"), "minecraft");
                pc.InstanceMcDir = copy;
                pc.Run("hook", true);
                Check.True(Pc.Updated(copy) && !Pc.Updated(root), "照環境變數");
                Check.True(pc.Machine.Started.Count == 0 && pc.Ui.Links.All(x => !x), "不開啟動器、沒有進階");
                Check.True(pc.Settings.LastResult.Contains("更新好了") && pc.Settings.ListVersion == pc.List.Version, "記結果");
            }
        }

        [Test]
        static void hook_暫停_沒設定_壞掉_位置不在_都安靜()
        {
            using (var pc = new Pc())
            {
                var root = Installed(pc);
                Stale(root);
                var file = Path.Combine(pc.Roots.Home, "settings.json");
                var good = File.ReadAllText(file);
                Action<string> quiet = what =>
                {
                    int before = pc.Server.Requests;
                    pc.Run("hook", true);
                    pc.Run("recover", true);
                    Check.Eq(before, pc.Server.Requests, what + "：不連網路");
                    Check.True(!Pc.Updated(root) && pc.Ui.Asked.Count == 0, what);
                };
                var s = pc.Settings;
                s.Paused = true;
                s.Save(pc.Roots.Home);
                quiet("暫停");
                File.WriteAllText(file, "{壞");
                quiet("壞掉");
                Check.Eq("{壞", File.ReadAllText(file), "不蓋掉");
                File.Delete(file);
                quiet("沒有設定");
                File.WriteAllText(file, good);
                pc.InstanceMcDir = Path.Combine(root, "沒有這裡");
                quiet("位置不在");
            }
        }

        [Test]
        static void play_更新完開啟動器_按過進階先開進階()
        {
            using (var pc = new Pc())
            {
                var root = Installed(pc);
                Stale(root);
                pc.Run("play", true);
                Check.True(Pc.Updated(root) && pc.Machine.Started.Count == 1 && pc.Ui.Advances == 0, "更新後開");

                pc.Ui.Updating.Advanced = true;
                pc.Run("play", true);
                Check.True(pc.Ui.Advances == 1 && pc.Machine.Started.Count == 2, "進階關掉後開");

                pc.Ui.Updating.Advanced = false;
                pc.Server.Route("manifest.json", n => new Reply { Drop = true });
                pc.Run("play", true);
                Check.Eq(3, pc.Machine.Started.Count, "斷網也開");
            }
        }

        [Test]
        static void 出意外_hook安靜_play告訴玩家再開遊戲()
        {
            using (var pc = new Pc())
            {
                Installed(pc);
                var app = new App(pc.Roots, pc.Ui, pc.Machine, World.FastHttp()) { Self = pc.Installed, ManifestUrl = pc.Server.Url("manifest.json") };
                app.Run("play");
                pc.Machine.Started.Clear();
                app.Crashed(new IOException("磁碟滿了"), "hook");
                Check.True(pc.Ui.Asked.Count == 0 && pc.Machine.Started.Count == 0, "hook 不跳視窗");
                app.Crashed(new IOException("磁碟滿了"), "play");
                Check.True(pc.Ui.Saw(Text.Problem) && pc.Machine.Started.Count == 1, "play 照樣開");
                Check.True(pc.Settings.LastResult.Contains("磁碟滿了"), "記下來");
                Check.True(app.ReportText().Contains("磁碟滿了"), "回報看得到");
            }
        }

        [Test]
        static void 還沒安裝就按完全移除()
        {
            using (var pc = new Pc())
            {
                pc.Prism("a");
                pc.Ui.On(Text.InstallTitle, Text.Advanced);
                pc.Ui.OnAdvanced.Enqueue(d => AdvancedExit.Uninstall);
                pc.Run("");
                Check.True(pc.Ui.Saw(Text.Removed) && pc.Machine.Deleted.Count == 0, "沒東西好刪也不出錯");
            }
        }

        [Test]
        static void 可攜版Prism沒開著也找得到()
        {
            using (var pc = new Pc())
            {
                pc.Prism("a");
                File.Delete(pc.PrismExe);
                var portable = Make.Put(Path.Combine(pc.Roots.AppData, "PrismLauncher"), "prismlauncher.exe", new byte[] { 1 });
                pc.Run("");
                Check.Eq(portable, pc.Machine.Started.Single().FileName, "實例上兩層");
            }
        }

        static Dictionary<string, object> Updater(Pc pc, byte[] exe)
        {
            pc.Server.Serve("new.exe", exe);
            return new Dictionary<string, object> { { "version", Config.Version + 1 }, { "url", pc.Server.Url("new.exe") }, { "sha256", Make.Sha(exe) }, { "size", exe.Length } };
        }

        [Test]
        static void 更新完順便更新自己()
        {
            using (var pc = new Pc())
            {
                Installed(pc);
                var next = new byte[] { 9, 9 };
                pc.List.Updater = Updater(pc, next);
                pc.Run("hook", true);
                Check.Eq(Make.Sha(next), Io.Sha256(pc.Installed), "換好");
                Check.Eq(0, pc.Machine.Waited.Count, "不用重開");
            }
        }

        [Test]
        static void 清單太新_更新自己後用同樣參數重開一次()
        {
            using (var pc = new Pc())
            {
                Installed(pc);
                var next = new byte[] { 9, 9 };
                pc.List.Updater = Updater(pc, next);
                pc.List.Format = 2;
                foreach (var verb in new[] { "hook", "play" })
                {
                    pc.Machine.Waited.Clear();
                    pc.Run(verb, true);
                    var info = pc.Machine.Waited.Single();
                    Check.True(info.FileName == pc.Installed && info.Arguments == verb, "同樣的參數");
                    Check.Eq("1", info.EnvironmentVariables[SelfUpdate.Marker], "記號");
                }
                Check.Eq(0, pc.Machine.Started.Count, "啟動器交給新版開");
                Check.Eq(Make.Sha(next), Io.Sha256(pc.Installed), "換好");

                pc.Machine.Waited.Clear();
                pc.Relaunched = true;
                pc.Run("play", true);
                Check.True(pc.Machine.Waited.Count == 0 && pc.Machine.Started.Count == 1, "不再重開，照樣開遊戲");

                pc.Relaunched = false;
                File.Delete(pc.Installed);
                pc.Run("install");
                Check.Eq("install", pc.Machine.Waited.Single().Arguments, "安裝中也一樣");
            }
        }

        [Test]
        static void 進階頁_每一項都接上()
        {
            using (var pc = new Pc())
            {
                var pack = new byte[] { 1, 8 };
                var tool = Make.Jar("tool", "1");
                pc.Server.Serve("tool.jar", tool);
                pc.Server.Serve("pack.zip", pack);
                pc.List.Option("tool", Make.Entry("tool", "tool.jar", tool, pc.Server.Url("tool.jar")))
                    .WithPack("SPICA-pack-v18.zip", pack, pc.Server.Url("pack.zip"));
                var root = Installed(pc);
                var mod = Path.Combine(root, "mods", "tool.jar");

                pc.Ui.OnAdvanced.Enqueue(d =>
                {
                    Check.Eq("a", d.GameName, "名稱");
                    Check.True(d.CanRestore && !d.Paused && !d.AskFirst, "狀態");
                    Check.True(d.Changes.Contains("＋ alpha-2.jar") && d.Changes.Contains("－ alpha-1.jar"), string.Join(";", d.Changes));
                    Check.Eq("tool:False," + State.PackKey + ":False", string.Join(",", d.Options.Select(o => o.Key + ":" + o.On)), "選裝");
                    d.SetOption("tool", true);
                    d.SetAskFirst(true);
                    d.SetPaused(true);
                    Check.True(d.Report().Contains("遊戲名稱：a"), "回報");
                    return AdvancedExit.Closed;
                });
                int requests = pc.Server.Requests;
                pc.Run("", true);
                Check.True(pc.Settings.Paused && pc.Settings.AskFirst, "存了");
                Check.True(!File.Exists(mod) && pc.Server.Requests == requests + 1, "關掉後不自動更新");

                var s = pc.Settings;
                s.Paused = s.AskFirst = false;
                s.Save(pc.Roots.Home);
                pc.Run("hook", true);
                Check.True(File.Exists(mod), "下次更新時生效");

                pc.Ui.OnAdvanced.Enqueue(d =>
                {
                    Check.True(d.Options[0].On, "有勾");
                    pc.Machine.Running = g => true;
                    Check.True(d.GameOpen(), "遊戲開著");
                    Check.True(!d.Restore() && File.Exists(mod), "開著不還原");
                    pc.Machine.Running = g => false;
                    Check.True(d.Restore(), "還原");
                    return AdvancedExit.Closed;
                });
                pc.Run("", true);
                Check.True(!File.Exists(mod), "回到上一步");
                pc.Run("hook", true);
                Check.True(!File.Exists(mod), "同一版不再裝");

                // 在啟動器關掉的，重新打勾要算數
                pc.List.Version = "2027-01-04.1";
                pc.Run("hook", true);
                File.Move(mod, mod + ".disabled");
                pc.Ui.OnAdvanced.Enqueue(d =>
                {
                    Check.True(!d.Options[0].On, "關掉的顯示沒勾");
                    d.SetOption("tool", true);
                    return AdvancedExit.Closed;
                });
                pc.Run("", true);
                pc.Run("hook", true);
                Check.True(File.Exists(mod), "打開了");
            }
        }

        [Test]
        static void 安裝畫面的進階_清單抓不到也開得起來()
        {
            using (var pc = new Pc())
            {
                pc.Prism("a");
                pc.Ui.On(Text.InstallTitle, Text.Advanced);
                pc.Run("");
                Check.True(pc.Ui.Advances == 1 && pc.Ui.Asked.Count(s => s.Title == Text.InstallTitle) == 2, "回到安裝畫面");

                pc.Server.Route("manifest.json", n => new Reply { Drop = true });
                pc.Run("", true);
                Check.True(pc.Ui.Advances == 2 && pc.Ui.Data.GameName == "a" && pc.Ui.Data.Options.Count == 0, "斷網");
            }
        }
    }
}
