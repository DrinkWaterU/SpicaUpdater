using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace SpicaUpdater.Tests
{
    // 任務 3：Prism 設定檔、找遊戲、捷徑、行程、自我更新、回報
    static class SystemTests
    {
        const string HookLine = @"PreLaunchCommand=cmd /d /c cd /d %LOCALAPPDATA%\\SpicaUpdater & .\\SpicaUpdater.exe hook & .\\SpicaUpdater.exe recover & exit 0";

        static string Cfg(string dir, string text) { return Make.Put(dir, "instance.cfg", Encoding.UTF8.GetBytes(text)); }
        static string Read(string path) { return Encoding.UTF8.GetString(File.ReadAllBytes(path)); }

        [Test]
        static void 掛上再拿掉逐位元組相同()
        {
            var samples = new[]
            {
                "[General]\nConfigVersion=1.2\nOverrideCommands=false\nPreLaunchCommand=\nWrapperCommand=\nPostExitCommand=\nname=斯碧卡 學院\n\n[UI]\nmods_Page\\Columns=abc\n",
                "[General]\nConfigVersion=1.2\nname=斯碧卡 學院\niconKey=default\n",
                "[General]\nname=斯碧卡 學院\n\n[UI]\nx=1\n",
                "[General]\nname=斯碧卡 學院",
                "[General]\nPreLaunchCommand=\nname=斯碧卡 學院",
                "\uFEFF[General]\nname=a\n",
                "name=很舊的檔沒有段名\nInstanceType=OneSix\n",
                "[General]\n"
            };
            foreach (var sample in samples)
                foreach (var eol in new[] { "\n", "\r\n" })
                {
                    var dir = Sandbox.Dir();
                    var text = sample.Replace("\n", eol);
                    var cfg = Cfg(dir, text);
                    var before = File.ReadAllBytes(cfg);
                    var backup = Path.Combine(dir, "備份", "instance.cfg.bak");
                    var r = PrismConfig.Hook(cfg, Path.Combine(dir, "沒有這個檔"), backup);
                    var after = Read(cfg);
                    var what = text.Replace("\r", "\\r").Replace("\n", "\\n");
                    Check.Eq(HookStatus.Hooked, r.Status, what);
                    var lines = after.Split(new[] { eol }, StringSplitOptions.None).ToList();
                    Check.True(lines.Contains(HookLine) && lines.Contains("OverrideCommands=true"), "兩行寫進去了：" + what);
                    int ui = lines.IndexOf("[UI]");
                    Check.True(ui < 0 || (lines.IndexOf(HookLine) < ui && lines.IndexOf("OverrideCommands=true") < ui), "在 General 段：" + what);
                    Check.True(eol == "\r\n" ? !after.Replace("\r\n", "").Contains("\n") : !after.Contains("\r"), "換行照舊：" + what);
                    Check.Eq(Encoding.UTF8.GetString(before), Read(backup), "有備份");
                    Check.Eq(HookStatus.AlreadyHooked, PrismConfig.Hook(cfg, "沒有").Status, "再掛一次");
                    Check.Eq(after, Read(cfg), "不重複寫");
                    PrismConfig.Unhook(cfg, r.Undo);
                    Check.True(before.SequenceEqual(File.ReadAllBytes(cfg)), "拿掉後一樣：" + what + " → " + Read(cfg).Replace("\r", "\\r").Replace("\n", "\\n"));
                }
        }

        [Test]
        static void 已有自訂指令就一個字都不改()
        {
            foreach (var key in new[] { "PreLaunchCommand", "WrapperCommand", "PostExitCommand" })
            {
                var dir = Sandbox.Dir();
                var cfg = Cfg(dir, "[General]\nOverrideCommands=false\n" + key + "=\"C:\\\\我的 程式\\\\a.exe, b\"\n");
                var before = File.ReadAllBytes(cfg);
                Check.Eq(HookStatus.HasCustom, PrismConfig.Hook(cfg, "沒有").Status, "實例 " + key);
                Check.True(before.SequenceEqual(File.ReadAllBytes(cfg)), "沒動");

                cfg = Cfg(dir, "[General]\nname=a\n");
                before = File.ReadAllBytes(cfg);
                var global = Make.Put(dir, "prismlauncher.cfg", Encoding.UTF8.GetBytes("[General]\n" + key + "=notify.exe\n"));
                Check.Eq(HookStatus.HasCustom, PrismConfig.Hook(cfg, global).Status, "全域 " + key);
                Check.True(before.SequenceEqual(File.ReadAllBytes(cfg)), "沒動");
                Make.Put(dir, "prismlauncher.cfg", Encoding.UTF8.GetBytes("[General]\n" + key + "=\n"));
                Check.Eq(HookStatus.Hooked, PrismConfig.Hook(cfg, global).Status, "全域是空的");
            }
        }

        [Test]
        static void 玩家改過的指令不動_紀錄不見也能拿掉()
        {
            var dir = Sandbox.Dir();
            var cfg = Cfg(dir, "[General]\nname=a\n");
            PrismConfig.Hook(cfg, "沒有");
            PrismConfig.Unhook(cfg, null);
            Check.Eq("[General]\nname=a\nOverrideCommands=false\nPreLaunchCommand=\n", Read(cfg), "紀錄不見就清空、關掉");

            var r = PrismConfig.Hook(cfg, "沒有");
            var mine = Read(cfg) + "WrapperCommand=mangohud\n";
            Cfg(dir, mine);
            PrismConfig.Unhook(cfg, r.Undo);
            Check.True(Read(cfg).Contains("OverrideCommands=true") && !Read(cfg).Contains("SpicaUpdater"), "玩家後來加的指令還要生效");

            Cfg(dir, "[General]\nOverrideCommands=true\nPreLaunchCommand=my.bat\n");
            PrismConfig.Unhook(cfg, r.Undo);
            Check.True(Read(cfg).Contains("my.bat") && Read(cfg).Contains("=true"), "不是我們的就不動");
        }

        // 一個看起來像斯碧卡的遊戲
        public static void Spica(string mods, int filler = 40, params string[] ids)
        {
            Directory.CreateDirectory(mods);
            foreach (var id in ids.Length == 0 ? new[] { "customnpcs", "mts" } : ids) Make.Put(mods, id + ".jar", Make.Jar(id, "1"));
            for (int i = 0; i < filler; i++) Make.Put(mods, "f" + i + ".jar", Make.Jar("filler" + i, "1"));
        }

        static Game GameAt(string mods)
        {
            return new Game { Kind = Game.CurseForge, Name = "x", Paths = new GamePaths(Path.GetDirectoryName(mods)) };
        }

        [Test]
        static void 合格要有四十個jar_兩個招牌模組_一半必裝()
        {
            var m = new M().Mod("customnpcs", "c.jar", Make.Jar("customnpcs", "1")).Mod("mts", "m.jar", Make.Jar("mts", "1"))
                .Mod("a", "a.jar", Make.Jar("a", "1")).Mod("b", "b.jar", Make.Jar("b", "1")).Mod("c", "cc.jar", Make.Jar("c", "1"))
                .Mod("d", "d.jar", Make.Jar("d", "1")).Parse();
            Func<int, string[], bool> ok = (filler, ids) =>
            {
                var mods = Path.Combine(Sandbox.Dir(), "mods");
                Spica(mods, filler, ids);
                var g = GameAt(mods);
                var result = GameFinder.Qualifies(g, m);
                Check.True(!Directory.Exists(g.Paths.Work), "只讀不寫");
                return result;
            };
            Check.True(ok(37, new[] { "customnpcs", "mts", "a" }), "剛好 40 個、一半");
            Check.True(!ok(36, new[] { "customnpcs", "mts", "a" }), "39 個");
            Check.True(ok(40, new[] { "customnpcs", "a", "b" }), "缺 mts 的玩家也認得");
            Check.True(ok(40, new[] { "mts", "a", "b" }), "缺 customnpcs 的玩家也認得");
            Check.True(!ok(40, new[] { "customnpcs", "mts" }), "必裝不到一半");
        }

        [Test]
        static void 找遊戲_兩種啟動器_最近玩的在前()
        {
            var roots = Roots.Under(Sandbox.Dir());
            var data = Path.Combine(roots.AppData, "PrismLauncher");
            var instances = Path.Combine(data, "instances");
            Action<string, string, int> prism = (name, sub, daysAgo) =>
            {
                var dir = Path.Combine(instances, name);
                Make.Put(dir, "instance.cfg", Encoding.UTF8.GetBytes("[General]\nname=顯示名 " + name + "\n"));
                Directory.CreateDirectory(Path.Combine(dir, sub, "mods"));
                var log = Make.Put(Path.Combine(dir, sub, "logs"), "latest.log", new byte[0]);
                File.SetLastWriteTime(log, DateTime.Now.AddDays(-daysAgo));
            };
            prism("舊的", ".minecraft", 9);
            prism("新的 一個", "minecraft", 1);
            Directory.CreateDirectory(Path.Combine(instances, "_LAUNCHER_TEMP"));
            var curse = Path.Combine(roots.UserProfile, "curseforge", "minecraft", "Instances", "Aden");
            Directory.CreateDirectory(Path.Combine(curse, "mods"));
            File.SetLastWriteTime(Make.Put(Path.Combine(curse, "logs"), "latest.log", new byte[0]), DateTime.Now.AddDays(-3));

            var found = GameFinder.Find(roots);
            Check.Eq("顯示名 新的 一個,Aden,顯示名 舊的", string.Join(",", found.Select(g => g.Name)), "順序和名稱");
            Check.Eq("新的 一個", found[0].Id, "代號是資料夾名");
            Check.True(found[0].Paths.Root.EndsWith("\\minecraft") && found[2].Paths.Root.EndsWith("\\.minecraft"), "遊戲位置");
            Check.Eq(Game.CurseForge, found[1].Kind, "種類");

            // 實例放在別處：相對和絕對
            foreach (var setting in new[] { "別處", Path.Combine(data, "別處").Replace('\\', '/') })
            {
                Make.Put(data, "prismlauncher.cfg", Encoding.UTF8.GetBytes("[General]\nInstanceDir=" + setting + "\n"));
                instances = Path.Combine(data, "別處");
                prism("搬家的", "minecraft", 0);
                Check.Eq("顯示名 搬家的", GameFinder.Find(roots)[0].Name, setting);
            }
        }

        // CurseForge 讓玩家把遊戲放到別的硬碟；設定檔的值是包在字串裡的 JSON
        static string Storage(string root)
        {
            var inner = Io.Json().Serialize(new Dictionary<string, object> { { "minecraftRoot", root }, { "preferredRelease", 0 } });
            return Io.Json().Serialize(new Dictionary<string, object> { { "session-counter", 3 }, { "minecraft-settings", inner } });
        }

        [Test]
        static void 找CurseForge搬到別處的遊戲()
        {
            Action<string, string> pack = (root, name) => Directory.CreateDirectory(Path.Combine(root, "Instances", name, "mods"));
            Func<Roots, string> names = r => string.Join(",", GameFinder.Find(r).Select(g => g.Name).OrderBy(n => n, StringComparer.Ordinal));

            var roots = Roots.Under(Sandbox.Dir());
            var moved = Path.Combine(Sandbox.Dir(), "D 槽", "CurseForge", "minecraft");
            pack(moved, "Aden");
            Check.Eq("", names(roots), "沒有線索");

            var app = Path.Combine(roots.AppData, "CurseForge");
            Make.Put(app, "storage.json", Encoding.UTF8.GetBytes(Storage(moved)));
            Check.Eq("Aden", names(roots), "storage.json");
            Check.Eq(Game.CurseForge, GameFinder.Find(roots)[0].Kind, "種類");

            // 兩邊都有、預設位置也有，同一個只算一次
            roots.CurseForgeSetting = moved.Replace('\\', '/') + "/";
            pack(Path.Combine(roots.UserProfile, "curseforge", "minecraft"), "Old");
            Check.Eq("Aden,Old", names(roots), "不重複");

            // 設定檔壞掉或格式變了，還有登錄檔和預設位置
            foreach (var bad in new[] { "{", "[]", "{\"minecraft-settings\":\"{\"}", "{\"minecraft-settings\":5}", "{\"minecraft-settings\":{\"minecraftRoot\":\"a|b<\"}}" })
            {
                Make.Put(app, "storage.json", Encoding.UTF8.GetBytes(bad));
                Check.Eq("Aden,Old", names(roots), bad);
            }
            roots.CurseForgeSetting = null;
            Check.Eq("Old", names(roots), "只剩預設位置");
        }

        // XMCL 的遊戲資料放哪寫在 root 檔，從別處匯入的寫在 instances.json
        public static void XmclGame(string dir, string name)
        {
            Directory.CreateDirectory(Path.Combine(dir, "mods"));
            Make.Put(dir, "instance.json", Encoding.UTF8.GetBytes("{\"name\":\"" + name + "\",\"runtime\":{\"minecraft\":\"1.20.1\",\"forge\":\"47.4.28\"}}"));
        }

        [Test]
        static void 找XMCL的遊戲()
        {
            var roots = Roots.Under(Sandbox.Dir());
            var app = Path.Combine(roots.AppData, "xmcl");
            var data = Path.Combine(Sandbox.Dir(), "D 槽", ".minecraftx");
            Func<string> names = () => string.Join(",", GameFinder.Find(roots).Select(g => g.Name).OrderBy(n => n, StringComparer.Ordinal));

            XmclGame(Path.Combine(data, "instances", "aden"), "斯碧卡 A");
            Check.Eq("", names(), "沒有線索");
            Make.Put(app, "root", Encoding.UTF8.GetBytes(data + "\r\n"));
            Check.Eq("斯碧卡 A", names(), "root 檔");
            Check.Eq(Game.Xmcl, GameFinder.Find(roots)[0].Kind, "種類");
            Check.Eq(Path.Combine(data, "instances", "aden"), GameFinder.Find(roots)[0].Paths.Root, "遊戲就在那層");

            // 匯入的：絕對路徑，或相對於 instances。同一個只算一次
            var other = Path.Combine(Sandbox.Dir(), "匯入的");
            XmclGame(other, "B");
            var list = Io.Json().Serialize(new Dictionary<string, object> { { "selectedInstance", "aden" }, { "instances", new[] { "aden", other.Replace('\\', '/'), Path.Combine(data, "不見了") } } });
            Make.Put(data, "instances.json", Encoding.UTF8.GetBytes(list));
            Check.Eq("B,斯碧卡 A", names(), "舊版的清單在遊戲資料那邊");
            File.Delete(Path.Combine(data, "instances.json"));
            Make.Put(app, "instances.json", Encoding.UTF8.GetBytes(list));
            Check.Eq("B,斯碧卡 A", names(), "新版的清單在 AppData");
            foreach (var bad in new[] { "{", "[]", "{\"instances\":5}", "{\"instances\":[1,null,\"a|b<\"]}" })
            {
                Make.Put(app, "instances.json", Encoding.UTF8.GetBytes(bad));
                Check.Eq("斯碧卡 A", names(), bad);
            }

            // 沒有 root 檔就是放在 AppData；商店版的 AppData 在另一個地方
            File.Delete(Path.Combine(app, "root"));
            XmclGame(Path.Combine(app, "instances", "c"), "C");
            XmclGame(Path.Combine(roots.LocalAppData, "Packages", "XMCL_abc", "LocalCache", "Roaming", "xmcl", "instances", "d"), "D");
            Check.Eq("C,D", names(), "預設位置和商店版");
        }

        [Test]
        static void 從java命令列認遊戲()
        {
            var dir = Sandbox.Dir();
            var curse = Path.Combine(dir, "我的 整合包");
            Directory.CreateDirectory(Path.Combine(curse, "mods"));
            var prism = Path.Combine(dir, "instances", "斯碧卡 一");
            Make.Put(prism, "instance.cfg", Encoding.UTF8.GetBytes("[General]\nname=名字\n"));
            Directory.CreateDirectory(Path.Combine(prism, "minecraft", "mods"));

            var g = GameFinder.FromRunningJava(new[] { "java -jar server.jar nogui", "\"C:\\java\\javaw.exe\" -Xmx4G cpw.mods.Main --gameDir \"" + curse + "\" --version 1" });
            Check.Eq(Game.Other, g.Kind, "認不出是哪個啟動器");
            Make.Put(curse, "minecraftinstance.json", Encoding.UTF8.GetBytes("{}"));
            Check.Eq(Game.CurseForge, GameFinder.FromRunningJava(new[] { "javaw --gameDir \"" + curse + "\"" }).Kind, "CurseForge");
            var x = Path.Combine(dir, "x m c l");
            XmclGame(x, "名");
            var found = GameFinder.FromRunningJava(new[] { "javaw --gameDir \"" + x.Replace('\\', '/') + "\" --assetsDir a" });
            Check.True(found.Kind == Game.Xmcl && found.Name == "名" && found.Paths.Root == x, "XMCL 給的是斜線");
            Make.Put(x, "instance.json", Encoding.UTF8.GetBytes("{\"launcher\":{\"name\":\"a\"}}"));
            Check.Eq(Game.Other, GameFinder.FromRunningJava(new[] { "javaw --gameDir \"" + x + "\"" }).Kind, "ATLauncher 也有 instance.json");
            Check.Eq(curse, g.Paths.Root, "位置");
            g = GameFinder.FromRunningJava(new[] { "javaw \"-Djava.library.path=" + prism.Replace('\\', '/') + "/natives\" -cp a;NewLaunch.jar org.prismlauncher.EntryPoint" });
            Check.Eq(Game.Prism, g.Kind, "natives");
            Check.Eq("名字", g.Name, "名稱");
            g = GameFinder.FromRunningJava(new[] { "javaw --gameDir \"" + Path.Combine(prism, "minecraft") + "\"" });
            Check.Eq(Game.Prism, g.Kind, "指到 Prism 裡面的 gameDir");
            Check.True(GameFinder.FromRunningJava(new[] { "javaw -jar x.jar", "", "javaw -Djava.library.path=C:\\x\\bin", "java --gameDir " + Path.Combine(dir, "沒有") }) == null, "認不出來");
            Check.True(GameFinder.FromRunningJava(new[] { "java --gameDir \"" + curse + "\" nogui" }) == null, "伺服器");
        }

        [Test]
        static void 遊戲開著看latest_log()
        {
            var g = Sandbox.Game();
            Check.True(!GameWatch.IsRunning(g), "沒有紀錄檔");
            var log = Make.Put(Path.Combine(g.Root, "logs"), "latest.log", new byte[] { 1 });
            Check.True(!GameWatch.IsRunning(g), "關著");
            using (new FileStream(log, FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
                Check.True(GameWatch.IsRunning(g), "開著");
        }

        [Test]
        static void 捷徑_中文路徑()
        {
            var dir = Sandbox.Dir();
            var target = Make.Put(Path.Combine(dir, "程式 資料夾"), "SpicaUpdater.exe", new byte[] { 1 });
            var lnk = Path.Combine(dir, "桌面", "斯碧卡更新.lnk");
            Shortcut.Create(lnk, target, "play --roots \"a b\"");
            string to, args;
            Check.True(Shortcut.Read(lnk, out to, out args), "讀得回來");
            Check.Eq(target, to, "目標");
            Check.Eq("play --roots \"a b\"", args, "參數");
            Check.True(Shortcut.Target(Path.Combine(dir, "沒有.lnk")) == null, "沒有的");
            Check.Eq("\"a b\\\\\"", App.Quote("a b\\"), "結尾反斜線");
            Check.Eq("\"a\\\"b\"", App.Quote("a\"b"), "引號");
        }

        // 假的別人行程：把測試執行檔複製一份開起來
        public static Process Fake(string exe)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(exe));
            File.Copy(System.Reflection.Assembly.GetExecutingAssembly().Location, exe);
            var ready = Path.Combine(Path.GetDirectoryName(exe), "ready");
            var p = Process.Start(new ProcessStartInfo(exe, "--fake-window \"" + ready + "\"") { UseShellExecute = false });
            var watch = Stopwatch.StartNew();
            while (!File.Exists(ready) && watch.ElapsedMilliseconds < 10000) Thread.Sleep(20);
            Check.True(File.Exists(ready), "假行程開起來了");
            return p;
        }

        public static void FakeWindow(string ready)
        {
            var form = new Quiet
            {
                Text = "假的", Opacity = 0, StartPosition = FormStartPosition.Manual,
                Location = new Point(-20000, -20000), Size = new Size(50, 50), FormBorderStyle = FormBorderStyle.FixedToolWindow
            };
            var timeout = new System.Windows.Forms.Timer { Interval = 30000 };
            timeout.Tick += (s, e) => form.Close();
            timeout.Start();
            form.Shown += (s, e) => File.WriteAllText(ready, "");
            Application.Run(form);
        }

        // 不搶走正在用的視窗
        class Quiet : Form
        {
            protected override bool ShowWithoutActivation { get { return true; } }
        }

        [Test]
        static void 只認指定位置的Prism_正常關閉()
        {
            var dir = Sandbox.Dir();
            var name = "spica-fake-prism-" + Guid.NewGuid().ToString("N").Substring(0, 6);
            var p = Fake(Path.Combine(dir, name + ".exe"));
            try
            {
                var other = new Machine { PrismName = name, Only = Sandbox.Dir() };
                Check.Eq(0, other.RunningPrism().Count, "別處的不認");
                other.ClosePrism();
                Check.True(!p.WaitForExit(300), "別處的不關");
                var machine = new Machine { PrismName = name, Only = dir };
                Check.Eq(1, machine.RunningPrism().Count, "找到");
                p.Refresh();
                machine.ClosePrism();
                Check.True(p.WaitForExit(5000), "關掉了");
                Check.True(!machine.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"))), "範圍外的不開");
            }
            finally
            {
                if (!p.HasExited) p.Kill();
                p.WaitForExit();
            }
        }

        [Test]
        static void 用WMI抓得到java命令列()
        {
            var dir = Path.Combine(Sandbox.Dir(), "假 java");
            var p = Fake(Path.Combine(dir, "java.exe"));
            try
            {
                var lines = new Machine { Only = dir }.JavaCommandLines();
                Check.True(lines.Count == 1 && lines[0].Contains("--fake-window"), "抓到自己開的那個：" + lines.Count);
            }
            finally
            {
                p.Kill();
                p.WaitForExit();
            }
        }

        [Test]
        static void 延後刪掉自己的資料夾()
        {
            var parent = Path.Combine(Sandbox.Dir(), "Local & (測試) %x");
            var home = Path.Combine(parent, "SpicaUpdater");
            Make.Put(home, "SpicaUpdater.exe", new byte[] { 1 });
            Make.Put(parent, "別人的.txt", new byte[] { 1 });
            Check.Throws<InvalidOperationException>(() => new Machine().DeleteLater(parent), "名字不對不刪");
            new Machine().DeleteLater(home);
            var watch = Stopwatch.StartNew();
            while (Directory.Exists(home) && watch.ElapsedMilliseconds < 15000) Thread.Sleep(100);
            Check.True(!Directory.Exists(home), "刪掉了");
            Check.True(File.Exists(Path.Combine(parent, "別人的.txt")), "別的不動");
            Thread.Sleep(5000); // 等那個 cmd 結束，才清得掉暫存
        }

        [Test]
        static void 換掉執行中的自己()
        {
            var home = Path.Combine(Sandbox.Dir(), "SpicaUpdater");
            var exe = Path.Combine(home, "SpicaUpdater.exe");
            var p = Fake(exe);
            try
            {
                SelfUpdate.Place(home, new byte[] { 7, 7 });
                Check.Eq(Make.Sha(new byte[] { 7, 7 }), Io.Sha256(exe), "換好了");
                Check.Eq(1, Directory.GetFiles(home, "*.old").Length, "舊的改名");
                SelfUpdate.Clean(home);
                Check.Eq(1, Directory.GetFiles(home, "*.old").Length, "還在跑，下次再刪");
                SelfUpdate.Place(home, new byte[] { 8 });
            }
            finally
            {
                p.Kill();
                p.WaitForExit();
            }
            Thread.Sleep(200);
            SelfUpdate.Clean(home);
            Check.Eq(0, Directory.GetFiles(home, "*.old").Length, "清掉");
        }

        [Test]
        static void 下載新版更新器()
        {
            using (var server = new Server())
            {
                var home = Path.Combine(Sandbox.Dir(), "SpicaUpdater");
                var exe = Make.Put(home, "SpicaUpdater.exe", new byte[] { 1 });
                var next = new byte[] { 2, 2, 2 };
                server.Serve("new.exe", next);
                var info = new UpdaterInfo { Version = Config.Version + 1, Url = server.Url("new.exe"), Sha256 = Make.Sha(new byte[] { 3 }), Size = 3 };
                Check.True(SelfUpdate.Newer(new Manifest { Updater = info }), "比較新");
                Check.True(!SelfUpdate.Newer(new Manifest { Updater = new UpdaterInfo { Version = Config.Version } }), "一樣就不用");
                Check.True(!SelfUpdate.Fetch(World.FastHttp(), info, home, TimeSpan.FromSeconds(5), x => true), "指紋不對");
                Check.Eq(1, Directory.GetFiles(home).Length, "舊的沒動、不留暫存");
                info.Sha256 = Make.Sha(next);
                server.Route("new.exe", n => new Reply { Delay = 3000, Body = next });
                var watch = Stopwatch.StartNew();
                Check.True(!SelfUpdate.Fetch(World.FastHttp(), info, home, TimeSpan.FromMilliseconds(300), x => true), "超過時限");
                Check.True(watch.ElapsedMilliseconds < 2000, "沒有等");
                server.Serve("new.exe", next);
                Check.True(!SelfUpdate.Fetch(World.FastHttp(), info, home, TimeSpan.FromSeconds(5), x => false), "開不起來的不換");
                Check.True(Io.Sha256(exe) == Make.Sha(new byte[] { 1 }) && Directory.GetFiles(home).Length == 1, "舊的還在");
                Check.True(SelfUpdate.Fetch(World.FastHttp(), info, home, TimeSpan.FromSeconds(5), x => true), "換好");
                Check.Eq(Make.Sha(next), Io.Sha256(exe), "內容");
            }
        }

        [Test]
        static void 下載資料夾問Windows()
        {
            var at = Roots.Real().Downloads;
            Check.True(Path.IsPathRooted(at) && Directory.Exists(at), "找得到");
        }

        [Test]
        static void 回報遮掉使用者資料夾_只留最後五十行()
        {
            var g = Sandbox.Game();
            var roots = Roots.Under(Sandbox.Dir());
            var p = roots.UserProfile;
            for (int i = 0; i < 70; i++) Io.Log(g, "第" + i + "行 " + p.ToUpperInvariant() + "\\a " + p.Replace('\\', '/').ToLowerInvariant() + "/b " + p.Replace("\\", "\\\\"));
            var game = new Game { Kind = Game.Prism, Name = "Aden", Paths = g };
            var text = Report.Make(roots, new Settings { ListVersion = "v9", LastResult = "讀不到 " + p + "\\x" }, game);
            Check.True(text.IndexOf(p, StringComparison.OrdinalIgnoreCase) < 0 && text.IndexOf(p.Replace('\\', '/'), StringComparison.OrdinalIgnoreCase) < 0
                && !text.Contains(p.Replace("\\", "\\\\")), "遮掉了");
            foreach (var part in new[] { "更新器版本：" + Config.Version, "清單版本：v9", "啟動器：Prism", "遊戲名稱：Aden", "遊戲位置：" + g.Root, "最後一次結果：讀不到 <使用者>\\x", "第20行 <使用者>\\a <使用者>/b", "第69行" })
                Check.True(text.Contains(part), part);
            Check.True(!text.Contains("第19行"), "只留 50 行");
        }
    }
}
