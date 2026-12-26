using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace SpicaUpdater.Tests
{
    // 任務 1：設計稿第 4 節的每一條規則
    static class PlanTests
    {
        static readonly byte[] Old = Make.Jar("alpha", "1.0"), New = Make.Jar("alpha", "2.0"), Newer = Make.Jar("alpha", "3.0");
        static readonly byte[] Main = Make.Jar("bridging", "2"), MainOld = Make.Jar("bridging", "1"), Lib = Make.Jar("yacl", "2"), LibOld = Make.Jar("yacl", "1");

        static Plan Plan(GamePaths g, M m, State s = null)
        {
            var cache = HashCache.Load(g);
            return Planner.Make(m.Parse(), ModScan.Scan(g.Mods, cache), PackState.Read(g, cache), s ?? new State());
        }

        static string Installs(Plan p)
        {
            return string.Join(",", p.Installs.Select(i => i.Target + (i.From == null ? "" : "<" + Path.GetFileName(i.From))).OrderBy(x => x, StringComparer.Ordinal));
        }

        static string Backups(Plan p) { return string.Join(",", p.ToBackup.Select(Path.GetFileName).OrderBy(x => x, StringComparer.Ordinal)); }

        static M Required() { return new M().Mod("alpha", "alpha-2.jar", New); }
        static M Optional(bool recommended = false)
        {
            return new M().Option("bridge", Make.Entry("bridging", "bridge-2.jar", Main), recommended, Make.Entry("yacl", "yacl-2.jar", Lib));
        }

        [Test]
        static void 占著清單檔名的壞檔移走_其他壞檔不碰()
        {
            var half = New.Take(New.Length / 2).ToArray();
            var g = Sandbox.Game();
            Make.Put(g.Mods, "Alpha-2.jar", half);
            Make.Put(g.Mods, "別的壞檔.jar", half);
            var p = Plan(g, Required());
            Check.Eq("alpha-2.jar", Installs(p), "用原檔名");
            Check.Eq("Alpha-2.jar", Backups(p), "壞的移走");

            // 之前已經另外裝成 -spica 的，壞檔一樣要移走
            Make.Put(g.Mods, "alpha-2-spica.jar", New);
            p = Plan(g, Required());
            Check.Eq("", Installs(p), "有好的了");
            Check.Eq("Alpha-2.jar", Backups(p), "壞的移走");

            // 手動下載的項目也一樣：壞檔留著遊戲開不了
            g = Sandbox.Game();
            Make.Put(g.Mods, "alpha-2.jar", half);
            p = Plan(g, new M().Mod("alpha", "alpha-2.jar", New, null, "https://modrinth.com/x"));
            Check.True(Backups(p) == "alpha-2.jar" && p.ManualMissing.Count == 1, "手動");

            // 打得開、只是沒有代號的不算壞
            g = Sandbox.Game();
            Make.Put(g.Mods, "alpha-2.jar", Make.Zip("a.txt", "沒有代號"));
            p = Plan(g, Required());
            Check.True(Installs(p) == "alpha-2-spica.jar" && Backups(p) == "", "沒代號的不碰");
        }

        [Test]
        static void 裡面檔名是亂碼的也算壞檔()
        {
            var g = Sandbox.Game();
            var data = Make.Zip("aQb.txt", "x");
            for (int i = 0; i + 2 < data.Length; i++)
                if (data[i] == 'a' && data[i + 1] == 'Q' && data[i + 2] == 'b') data[i + 1] = 1;
            Check.True(JarInfo.Broken(Make.Put(g.Mods, "x.jar", data)), "亂碼");
        }

        [Test]
        static void 必裝缺了就裝()
        {
            var p = Plan(Sandbox.Game(), Required());
            Check.Eq("alpha-2.jar", Installs(p), "裝");
            Check.Eq("", Backups(p), "沒東西移走");
        }

        [Test]
        static void 必裝被關掉_版本對就打開_版本舊就裝新的()
        {
            var g = Sandbox.Game();
            Make.Put(g.Mods, "我改的名字.jar.disabled", New);
            var p = Plan(g, Required());
            Check.Eq("我改的名字.jar<我改的名字.jar.disabled", Installs(p), "打開就好");
            g = Sandbox.Game();
            Make.Put(g.Mods, "alpha-1.jar.disabled", Old);
            p = Plan(g, Required());
            Check.Eq("alpha-2.jar", Installs(p), "裝清單版");
            Check.Eq("alpha-1.jar.disabled", Backups(p), "舊的移走");
        }

        [Test]
        static void 必裝指紋不同就換_玩家自己換新版也一樣()
        {
            foreach (var mine in new[] { Old, Newer })
            {
                var g = Sandbox.Game();
                Make.Put(g.Mods, "alpha-x.jar", mine);
                var p = Plan(g, Required());
                Check.Eq("alpha-2.jar", Installs(p), "裝清單版");
                Check.Eq("alpha-x.jar", Backups(p), "舊的移走");
            }
        }

        [Test]
        static void 改過檔名但內容對_什麼都不做()
        {
            var g = Sandbox.Game();
            Make.Put(g.Mods, "隨便取 的名字.jar", New);
            Check.True(Plan(g, Required()).Empty, "沒事");
        }

        [Test]
        static void 兩份以上只留清單那一版()
        {
            var g = Sandbox.Game();
            Make.Put(g.Mods, "a-old.jar", Old);
            Make.Put(g.Mods, "b-new.jar", New);
            Make.Put(g.Mods, "c-new-copy.jar", New);
            var p = Plan(g, Required());
            Check.Eq("", Installs(p), "不用裝");
            Check.Eq("a-old.jar,c-new-copy.jar", Backups(p), "其他移走");
        }

        [Test]
        static void 選裝有勾就跟著更新_前置也是()
        {
            var g = Sandbox.Game();
            Make.Put(g.Mods, "bridge-1.jar", MainOld);
            Make.Put(g.Mods, "yacl-1.jar", LibOld);
            var p = Plan(g, Optional());
            Check.Eq("bridge-2.jar,yacl-2.jar", Installs(p), "更新");
            Check.Eq("bridge-1.jar,yacl-1.jar", Backups(p), "舊的移走");
            Check.True(p.NewChoices["bridge"], "第一次：主檔在就當有勾");
        }

        [Test]
        static void 選裝沒勾就不碰()
        {
            var g = Sandbox.Game();
            var p = Plan(g, Optional());
            Check.True(p.Empty && !p.NewChoices["bridge"], "沒裝的不裝，記成沒勾");
            Make.Put(g.Mods, "bridge-1.jar", MainOld);
            var s = new State();
            s.Choices["bridge"] = false;
            Check.True(Plan(g, Optional(), s).Empty, "記住沒勾之後自己放進去的不碰");
        }

        [Test]
        static void 剛取消勾選只移主檔()
        {
            var g = Sandbox.Game();
            Make.Put(g.Mods, "bridge-2.jar", Main);
            Make.Put(g.Mods, "yacl-1.jar", LibOld);
            var s = new State();
            s.Choices["bridge"] = true;
            s.Choose("bridge", false);
            var p = Plan(g, Optional(), s);
            Check.Eq("bridge-2.jar", Backups(p), "只移主檔");
            Check.Eq("", Installs(p), "前置不動");
        }

        [Test]
        static void 建議的預設勾()
        {
            var p = Plan(Sandbox.Game(), Optional(true));
            Check.Eq("bridge-2.jar,yacl-2.jar", Installs(p), "直接裝");
            Check.True(p.NewChoices["bridge"], "記成有勾");
        }

        [Test]
        static void 啟動器關掉的當作不要_打開後照常()
        {
            var g = Sandbox.Game();
            var path = Make.Put(g.Mods, "bridge-1.jar.disabled", MainOld);
            var p = Plan(g, Optional(true));
            Check.True(p.Empty && !p.NewChoices.ContainsKey("bridge"), "建議的也不裝，也不替他記");
            var s = new State();
            s.Choices["bridge"] = true;
            Check.True(Plan(g, Optional(), s).Empty, "勾過的被關掉也不碰");
            File.Move(path, Path.Combine(g.Mods, "bridge-1.jar"));
            Check.Eq("bridge-2.jar,yacl-2.jar", Installs(Plan(g, Optional(), s)), "打開後又會更新");
        }

        [Test]
        static void 要移走只移一次()
        {
            var g = Sandbox.Game();
            Make.Put(g.Mods, "citadel.jar", Make.Jar("citadel", "1"));
            var m = new M().Drop("citadel");
            var p = Plan(g, m);
            Check.Eq("citadel.jar", Backups(p), "移走");
            Check.Eq("citadel", string.Join(",", p.Removed), "記下來");
            var s = new State();
            s.RemovedOnce.Add("citadel");
            Check.True(Plan(g, m, s).Empty, "玩家放回去就不再動");
        }

        [Test]
        static void force每次都移()
        {
            var g = Sandbox.Game();
            Make.Put(g.Mods, "citadel.jar", Make.Jar("citadel", "1"));
            var s = new State();
            s.RemovedOnce.Add("citadel");
            Check.Eq("citadel.jar", Backups(Plan(g, new M().Drop("citadel", true), s)), "再移一次");
        }

        [Test]
        static void 清單沒寫的完全不碰()
        {
            var g = Sandbox.Game();
            Make.Put(g.Mods, "alpha-2.jar", New);
            Make.Put(g.Mods, "我的小地圖.jar", Make.Jar("mymap", "1"));
            Make.Put(g.Mods, "我的小地圖 舊.jar", Make.Jar("mymap", "0"));
            Make.Put(g.Mods, "壞掉.jar", new byte[] { 9 });
            Check.True(Plan(g, Required()).Empty, "沒事");
        }

        static M Manual() { return new M().Mod("alpha", "alpha-2.jar", New, page: "https://www.curseforge.com/a"); }

        [Test]
        static void 手動的版本不同不動_缺了才列出來()
        {
            var g = Sandbox.Game();
            var p = Plan(g, Manual());
            Check.Eq("alpha", string.Join(",", p.ManualMissing.Select(x => x.Id)), "缺");
            Check.True(!p.Empty && p.Installs.Count == 0, "有事要做但不是下載");
            var s = new State { ManualSkipped = Manual().Version };
            Check.True(Plan(g, Manual(), s).Empty, "這一版放棄過就不再問");
            Make.Put(g.Mods, "a-old.jar", Old);
            Make.Put(g.Mods, "a-newer.jar", Newer);
            Check.True(Plan(g, Manual()).Empty, "版本不同不動");
        }

        [Test]
        static void 手動的被關掉就打開()
        {
            var g = Sandbox.Game();
            Make.Put(g.Mods, "alpha-1.jar.disabled", Old);
            var p = Plan(g, Manual());
            Check.Eq("alpha-1.jar<alpha-1.jar.disabled", Installs(p), "打開");
            Check.Eq(0, p.ManualMissing.Count, "不用下載");
        }

        // 容易漏 3
        [Test]
        static void 目標檔名被別的模組占用就改名()
        {
            var g = Sandbox.Game();
            Make.Put(g.Mods, "ALPHA-2.jar", Make.Jar("other", "1"));
            var p = Plan(g, Required());
            Check.Eq("alpha-2-spica.jar", Installs(p), "改用 -spica");
            Check.Eq("", Backups(p), "占用的那個不動");
            Make.Put(g.Mods, "alpha-2-spica.jar", new byte[] { 1 });
            Check.Eq("alpha-2-spica2.jar", Installs(Plan(g, Required())), "-spica 也被占用");
        }

        [Test]
        static void 清單代號跟jar裡讀到的不同_不會每次重裝()
        {
            var g = Sandbox.Game();
            Make.Put(g.Mods, "alpha-2.jar", New);
            Check.True(Plan(g, new M().Mod("寫錯的代號", "alpha-2.jar", New)).Empty, "指紋一樣就算有");
        }

        static readonly byte[] Pack17 = { 17 }, Pack18 = { 18, 18 };
        static M Packs() { return new M().WithPack("SPICA-pack-v18.zip", Pack18); }
        static void Options(GamePaths g, string applied)
        {
            File.WriteAllText(g.Options, "version:3465\r\nresourcePacks:[\"vanilla\"" + applied + "]\r\nlang:zh_tw\r\n");
        }

        [Test]
        static void 材質包_有舊版預設勾_換檔並改設定()
        {
            var g = Sandbox.Game();
            Make.Put(g.Packs, "SPICA-pack-v17.zip", Pack17);
            Make.Put(g.Packs, "SPICA-pack-v19-test.zip", Pack17);
            Make.Put(g.Packs, "玩家的.zip", Pack17);
            Options(g, ",\"file/SPICA-pack-v17.zip\"");
            var p = Plan(g, Packs());
            Check.True(p.NewChoices[State.PackKey] && p.Pack.Download != null && !p.Pack.Append, "下載新的");
            Check.Eq("SPICA-pack-v17.zip", Backups(p), "只移舊版，測試包不碰");
        }

        [Test]
        static void 材質包_沒有的人預設不勾_第一次勾選才套用()
        {
            var g = Sandbox.Game();
            Options(g, "");
            var p = Plan(g, Packs());
            Check.True(p.Empty && !p.NewChoices[State.PackKey], "不裝");
            var s = new State();
            s.Choose(State.PackKey, true);
            p = Plan(g, Packs(), s);
            Check.True(p.Pack.Download != null && p.Pack.Append, "裝並套用");
        }

        [Test]
        static void 材質包_裝了沒套用不幫套用_取消勾選移走()
        {
            var g = Sandbox.Game();
            Make.Put(g.Packs, "SPICA-pack-v17.zip", Pack17);
            Options(g, "");
            var p = Plan(g, Packs());
            Check.True(p.Pack.Download != null && !p.Pack.Append, "只換檔");
            var s = new State();
            s.Choices[State.PackKey] = true;
            s.Choose(State.PackKey, false);
            Options(g, ",\"file/SPICA-pack-v17.zip\"");
            p = Plan(g, Packs(), s);
            Check.True(p.Pack.Unapply && p.Pack.Download == null, "取消套用");
            Check.Eq("SPICA-pack-v17.zip", Backups(p), "移走");
            s.PendingUncheck.Clear();
            Check.True(Plan(g, Packs(), s).Empty, "沒勾之後不碰");
        }
    }
}
