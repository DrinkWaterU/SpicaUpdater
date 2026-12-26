using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace SpicaUpdater.Tests
{
    // 任務 1：清單規則、讀 jar、掃 mods
    static class ReadTests
    {
        static readonly byte[] A = Make.Jar("alpha", "1.0");

        [Test]
        static void 清單_每個欄位都讀得到()
        {
            var m = new M().Mod("Alpha", "alpha.jar", A).Mod("manual", "manual.jar", A.Concat(new byte[] { 1 }).ToArray(), page: "https://www.curseforge.com/x")
                .Option("bridging", Make.Entry("bridgingmod", "b.jar", new byte[] { 2 }), true, Make.Entry("yacl", "y.jar", new byte[] { 3 }))
                .Drop("Citadel", true).WithPack("SPICA-pack-v18.zip", new byte[] { 4 });
            m.Updater = new Dictionary<string, object> { { "version", 3 }, { "url", "https://github.com/a/b/releases/download/v3/u.exe" }, { "sha256", Make.Sha(A) }, { "size", 5 } };
            var p = m.Parse();
            Check.Eq("2027-01-03.1", p.Version, "版本");
            Check.Eq("修好一個當掉", p.Notes[0], "說明");
            Check.Eq("alpha", p.Mods[0].Id, "代號轉小寫");
            Check.Eq((long)A.Length, p.Mods[0].Size, "大小");
            Check.True(!p.Mods[0].Manual && p.Mods[1].Manual, "只有 page 的是手動");
            Check.Eq("bridgingmod", p.Options[0].Main.Id, "選裝主檔");
            Check.Eq("yacl", p.Options[0].Needs[0].Id, "前置");
            Check.True(p.Options[0].Recommended && p.Remove[0].Force && p.Remove[0].Id == "citadel", "建議與強制移走");
            Check.Eq("SPICA-pack-v18.zip", p.Pack.File, "材質包");
            Check.Eq(3, p.Updater.Version, "更新器版本");
            Check.True(!p.NeedsNewerUpdater, "format 1");
        }

        static void Rejected(M m, string what) { Check.Throws<ManifestException>(() => m.Parse(), what); }

        [Test]
        static void 清單_檔名帶路徑或副檔名不對整份不用()
        {
            foreach (var name in new[] { "a/b.jar", "..\\a.jar", "C:a.jar", "a..jar", "a.exe", "con.jar", "nul.x.jar", "a?.jar", "", " .jar " })
                Rejected(new M().Mod("alpha", name, A, "https://cdn.modrinth.com/a.jar"), "檔名 " + name);
            foreach (var name in new[] { "x.jar", "..\\SPICA-pack-v1.zip", "SPICA-pack-v1-test.zip", "other.zip" })
                Rejected(new M().WithPack(name, A, "https://cdn.modrinth.com/p.zip"), "材質包檔名 " + name);
        }

        [Test]
        static void 清單_只收https和指定主機()
        {
            foreach (var url in new[] { "http://cdn.modrinth.com/a.jar", "https://example.com/a.jar", "https://cdn.modrinth.com.evil.com/a.jar",
                "https://github.com@evil.com/a.jar", "https://objects.githubusercontent.com/a.jar", "file:///c:/a.jar", "ftp://github.com/a.jar", "https://github.com:8443/a.jar" })
                Rejected(new M().Mod("alpha", "a.jar", A, url), url);
            foreach (var page in new[] { "http://www.curseforge.com/x", "https://curseforge.evil.com/x", "https://cdn.modrinth.com/x" })
                Rejected(new M().Mod("alpha", "a.jar", A, page: page), page);
            Rejected(new M().WithPack("SPICA-pack-v1.zip", A, "http://github.com/p.zip"), "材質包 http");
            var m = new M();
            m.Updater = new Dictionary<string, object> { { "version", 2 }, { "url", "http://github.com/u.exe" }, { "sha256", Make.Sha(A) }, { "size", 5 } };
            Rejected(m, "更新器 http");
        }

        [Test]
        static void 清單_轉址只多放行githubusercontent()
        {
            Check.True(UrlRules.Redirect(new Uri("https://objects.githubusercontent.com/x")), "GitHub 檔案主機");
            Check.True(!UrlRules.Redirect(new Uri("https://githubusercontent.com.evil.com/x")), "假冒");
            Check.True(!UrlRules.Redirect(new Uri("https://evilgithubusercontent.com/x")), "假冒 2");
            Check.True(!UrlRules.Redirect(new Uri("http://objects.githubusercontent.com/x")), "轉到 http");
        }

        [Test]
        static void 清單_自相矛盾或缺欄位整份不用()
        {
            Rejected(new M().Mod("alpha", "a.jar", A).Drop("alpha"), "同代號在必裝與移走");
            Rejected(new M().Option("o", Make.Entry("alpha", "a.jar", A)).Drop("alpha"), "同代號在選裝與移走");
            Rejected(new M().Option("o", Make.Entry("beta", "b.jar", A), false, Make.Entry("lib", "l.jar", new byte[] { 1 })).Drop("lib"), "前置被移走");
            Rejected(new M().Mod("alpha", "a.jar", A).Mod("alpha", "b.jar", A), "代號重複");
            Rejected(new M().Mod("alpha", "a.jar", A).Mod("beta", "A.jar", new byte[] { 1 }), "檔名重複");
            Rejected(new M().Option("o", Make.Entry("x", "x.jar", A)).Option("o", Make.Entry("y", "y.jar", new byte[] { 1 })), "選裝 key 重複");
            var bad = new M().Mod("alpha", "a.jar", A);
            ((Dictionary<string, object>)bad.Mods[0])["sha256"] = "abc";
            Rejected(bad, "指紋格式");
            bad = new M().Mod("alpha", "a.jar", A);
            ((Dictionary<string, object>)bad.Mods[0]).Remove("url");
            Rejected(bad, "沒有 url 也沒有 page");
            bad = new M().Mod("alpha", "a.jar", A);
            ((Dictionary<string, object>)bad.Mods[0])["size"] = "12";
            Rejected(bad, "大小不是數字");
            foreach (var junk in new[] { "", "<html>", "[]", "{}", "null", "{\"format\":1}" })
                Check.Throws<ManifestException>(() => Manifest.Parse(junk), "亂七八糟 " + junk);
        }

        [Test]
        static void 清單_format2要先更新自己()
        {
            var m = new M { Format = 2 };
            m.Mods.Add("看不懂的新格式");
            m.Updater = new Dictionary<string, object> { { "version", 9 }, { "url", "https://github.com/u.exe" }, { "sha256", Make.Sha(A) }, { "size", 5 } };
            var p = m.Parse();
            Check.True(p.NeedsNewerUpdater && p.Updater.Version == 9 && p.Mods.Count == 0, "只讀更新器那一段");
        }

        static JarMeta Read(byte[] data) { return JarInfo.Read(Make.Put(Sandbox.Dir(), "x.jar", data)); }

        [Test]
        static void 清單_看不懂但有新版更新器就先更新自己()
        {
            var m = new M { Updater = new { version = Config.Version + 1, url = "https://github.com/a/b/releases/download/files/x.exe", sha256 = Make.Sha(new byte[] { 1 }), size = 1 } };
            m.Mod("a", "../a.jar", new byte[] { 1 });
            var got = m.Parse();
            Check.True(got.NeedsNewerUpdater && got.Updater.Version == Config.Version + 1 && got.Mods.Count == 0, "只留更新器");
            m.Updater = new { version = Config.Version, url = "https://github.com/a/b/releases/download/files/x.exe", sha256 = Make.Sha(new byte[] { 1 }), size = 1 };
            Rejected(m, "更新器已經是最新的，就是清單真的壞了");
        }

        [Test]
        static void 讀jar_取第一個mods的代號_多行說明不誤認()
        {
            var j = Read(Make.Zip("META-INF/mods.toml",
                "modLoader='javafml' # [[mods]]\nlicense=\"\"\"\n[[mods]]\nmodId=\"假的\"\n\"\"\"\n  [[mods]] # 第一個\n  modId = \"First\" #x\n  version='2.5'\n" +
                "  description='''\n[[dependencies.x]]\n'''\n[[mods]]\nmodId=\"second\"\n[[dependencies.first]]\nmodId=\"forge\"\n"));
            Check.Eq("first", j.Id, "代號");
            Check.Eq("2.5", j.Version, "版本");
        }

        [Test]
        static void 讀jar_版本取自MANIFEST()
        {
            var j = Read(Make.Zip("META-INF/mods.toml", "[[mods]]\nmodId=\"a\"\nversion=\"${file.jarVersion}\"\n",
                "META-INF/MANIFEST.MF", "Manifest-Version: 1.0\r\nImplementation-Version: 3.1.4\r\n"));
            Check.Eq("3.1.4", j.Version, "版本");
        }

        [Test]
        static void 讀jar_fabric和模組名稱()
        {
            var f = Read(Make.Zip("fabric.mod.json", "{\"id\":\"McDw\",\"version\":\"7\"}", "META-INF/MANIFEST.MF", "Automatic-Module-Name: other\r\n"));
            Check.Eq("mcdw", f.Id, "fabric 優先於 MANIFEST");
            Check.Eq("7", f.Version, "fabric 版本");
            var k = Read(Make.Zip("META-INF/MANIFEST.MF", "Manifest-Version: 1.0\r\nAutomatic-Module-Name: thedarkcolour.kotlinforforge.very.long.nam\r\n e.Tail\r\n"));
            Check.Eq("thedarkcolour.kotlinforforge.very.long.name.tail", k.Id, "折行的模組名稱");
        }

        [Test]
        static void 讀jar_怎麼壞都回null()
        {
            var good = Make.Jar("alpha", "1");
            var dir = Sandbox.Dir();
            for (int i = 0; i < good.Length; i++)
            {
                var bad = (byte[])good.Clone();
                bad[i] ^= 0xFF;
                JarInfo.Read(Make.Put(dir, "x.jar", bad)); // 只要不丟例外
            }
            Check.True(JarInfo.Read(Path.Combine(dir, "沒有.jar")) == null, "不存在");
        }

        // 容易漏 2
        [Test]
        static void 掃mods_壞jar和雜檔和子資料夾都略過()
        {
            var g = Sandbox.Game();
            Make.Put(g.Mods, "好的 模組.jar", A);
            Make.Put(g.Mods, "關掉.jar.disabled", Make.Jar("off", "1"));
            Make.Put(g.Mods, "壞掉.jar", new byte[] { 1, 2, 3 });
            Make.Put(g.Mods, "不是模組.jar", Make.Zip("a.txt", "a"));
            Make.Put(g.Mods, "說明.txt", new byte[] { 1 });
            Make.Put(g.Mods, "子資料夾\\深的.jar", Make.Jar("deep", "1"));
            Directory.CreateDirectory(Path.Combine(g.Mods, "資料夾.jar"));
            var found = ModScan.Scan(g.Mods, HashCache.Load(g));
            Check.Eq("alpha,off", string.Join(",", found.Where(x => x.Id != null).Select(x => x.Id).OrderBy(x => x)), "認得的模組");
            Check.True(found.Single(x => x.Id == "off").Disabled, "關掉的有標記");
            Check.True(found.Any(x => x.Name == "壞掉.jar" && x.Id == null), "壞的只占名字");
            Check.True(found.Any(x => x.Name == "資料夾.jar" && x.Id == null), "資料夾也占名字");
            Check.True(!found.Any(x => x.Id == "deep" || x.Name == "說明.txt"), "子資料夾與雜檔不看");
        }

        [Test]
        static void 指紋_算過就記住_時間或大小變了才重算()
        {
            var g = Sandbox.Game();
            var p = Make.Put(g.Mods, "a.jar", A);
            var cache = HashCache.Load(g);
            Check.Eq(Make.Sha(A), ModScan.Scan(g.Mods, cache)[0].Sha256(), "指紋");
            cache.Save();
            var stamp = File.GetLastWriteTimeUtc(p);
            var other = (byte[])A.Clone();
            other[other.Length - 1] ^= 1;
            File.WriteAllBytes(p, other);
            File.SetLastWriteTimeUtc(p, stamp);
            Check.Eq(Make.Sha(A), ModScan.Scan(g.Mods, HashCache.Load(g))[0].Sha256(), "名稱大小時間都沒變就用記住的");
            File.SetLastWriteTimeUtc(p, stamp.AddSeconds(5));
            Check.Eq(Make.Sha(other), ModScan.Scan(g.Mods, HashCache.Load(g))[0].Sha256(), "時間變了重算");
            File.WriteAllText(Path.Combine(g.Work, "cache.json"), "壞掉");
            Check.Eq(Make.Sha(other), ModScan.Scan(g.Mods, HashCache.Load(g))[0].Sha256(), "快取壞掉照樣能用");
        }

        [Test]
        static void 狀態_存了讀得回來()
        {
            var g = Sandbox.Game();
            var s = new State { LastVersion = "v1", SkipVersion = "v0", ManualSkipped = "v2" };
            s.Choose("bridging", true);
            s.Choose(State.PackKey, false);
            s.RemovedOnce.Add("citadel");
            s.OwnedSha.Add("aa");
            s.Save(g);
            var r = State.Load(g);
            Check.True(r.Choices["bridging"] && !r.Choices[State.PackKey], "選擇");
            Check.True(r.PendingCheck.Contains("bridging") && r.PendingUncheck.Contains(State.PackKey), "剛改的");
            Check.True(r.RemovedOnce.Contains("citadel") && r.OwnedSha.Contains("aa"), "集合");
            Check.Eq("v1|v0|v2", r.LastVersion + "|" + r.SkipVersion + "|" + r.ManualSkipped, "版本");
            File.WriteAllText(Path.Combine(g.Work, "state.json"), "{壞");
            Check.Eq(0, State.Load(g).Choices.Count, "壞掉就重來");
            var settings = new Settings { ManifestUrl = "u", Paused = true, AskFirst = true };
            settings.Save(g.Root);
            var back = Settings.Load(g.Root);
            Check.True(back.Paused && back.AskFirst && back.ManifestUrl == "u", "設定");
        }
    }
}
