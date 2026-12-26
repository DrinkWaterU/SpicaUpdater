using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;

namespace SpicaUpdater.Tests
{
    // 抓官方原版再組裝：清單規則、組裝結果、same
    static class PatchTests
    {
        static string Data(string name) { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "test", "patch", name); }

        // 用 JarPatch 組一個，回傳位元組
        public static byte[] Patch(byte[] baseJar, string[] drop, params string[] pathsAndTexts)
        {
            var dir = Sandbox.Dir();
            var add = new List<KeyValuePair<string, string>>();
            for (int i = 0; i < pathsAndTexts.Length; i += 2)
                add.Add(new KeyValuePair<string, string>(pathsAndTexts[i], Make.Put(dir, "add" + i, Encoding.UTF8.GetBytes(pathsAndTexts[i + 1]))));
            var output = Path.Combine(dir, "out.jar");
            JarPatch.Build(Make.Put(dir, "base.jar", baseJar), drop, add, output);
            return File.ReadAllBytes(output);
        }

        [Test]
        static void 組裝_跟發布工具的對照題逐位元組相同()
        {
            var c = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(File.ReadAllText(Data("case.json"), Encoding.UTF8));
            var baseJar = File.ReadAllBytes(Data("base.jar"));
            Check.Eq((string)c["baseSha256"], Make.Sha(baseJar), "原版指紋");
            var add = new List<string>();
            foreach (Dictionary<string, object> a in (System.Collections.ArrayList)c["add"])
            {
                add.Add((string)a["path"]);
                add.Add((string)a["text"]);
            }
            var built = Patch(baseJar, ((System.Collections.ArrayList)c["drop"]).Cast<string>().ToArray(), add.ToArray());
            Check.Eq((int)c["size"], built.Length, "大小");
            Check.Eq((string)c["sha256"], Make.Sha(built), "指紋");
        }

        [Test]
        static void 組裝_換掉同名的檔_組出來還是正常的zip()
        {
            var built = Patch(Make.Zip("a.txt", "舊", "b.txt", "留", "x/y.txt", "丟"), new[] { "x/y.txt" }, "a.txt", "新");
            using (var zip = new ZipArchive(new MemoryStream(built)))
            {
                Check.Eq("b.txt,a.txt", string.Join(",", zip.Entries.Select(e => e.FullName)), "內容");
                using (var r = new StreamReader(zip.GetEntry("a.txt").Open())) Check.Eq("新", r.ReadToEnd(), "換過");
            }
        }

        [Test]
        static void 組裝_對不上就丟錯()
        {
            var jar = Make.Zip("a.txt", "1");
            Check.Throws<PatchException>(() => Patch(jar, new[] { "沒有.txt" }), "要拿掉的不在");
            Check.Throws<PatchException>(() => Patch(jar, new string[0], "b", "1", "b", "2"), "同一路徑兩次");
            Check.Throws<PatchException>(() => Patch(new byte[] { 1, 2, 3 }, new string[0]), "不是 zip");
            Check.Throws<PatchException>(() => Patch(jar.Take(jar.Length - 1).ToArray(), new string[0]), "被截斷");
            var broken = (byte[])jar.Clone();
            broken[broken.Length - 6] ^= 1; // 目錄位置
            Check.Throws<PatchException>(() => Patch(broken, new string[0]), "目錄位置不對");
        }

        static readonly byte[] Base = Make.Jar("alpha", "1.0"), Lang = Encoding.UTF8.GetBytes("{}");

        public static Dictionary<string, object> BaseEntry(string id, string file, byte[] final, byte[] baseJar, string baseUrl = null, string page = null,
            string[] drop = null, params Dictionary<string, object>[] add)
        {
            var source = Make.Entry(id, "official-" + file, baseJar, baseUrl, page);
            source.Remove("id");
            source.Remove("name");
            return new Dictionary<string, object> { { "id", id }, { "name", id }, { "file", file }, { "sha256", Make.Sha(final) }, { "size", final.Length },
                { "base", source }, { "drop", drop ?? new string[0] }, { "add", add } };
        }

        public static Dictionary<string, object> Add(string path, byte[] data, string url = null)
        {
            return new Dictionary<string, object> { { "path", path }, { "sha256", Make.Sha(data) }, { "size", data.Length },
                { "url", url ?? "https://raw.githubusercontent.com/a/b/main/" + path } };
        }

        static M With(Dictionary<string, object> entry)
        {
            var m = new M();
            m.Mods.Add(entry);
            return m;
        }

        static Dictionary<string, object> Good(string page = null)
        {
            return BaseEntry("alpha", "alpha.jar", Base, Base, null, page, new[] { "com/x/" }, Add("assets/a/lang/zh_tw.json", Lang));
        }

        static void Rejected(Action<Dictionary<string, object>> change, string what)
        {
            var e = Good();
            change(e);
            Check.Throws<ManifestException>(() => With(e).Parse(), what);
        }

        static Dictionary<string, object> Sub(Dictionary<string, object> e, string key) { return (Dictionary<string, object>)e[key]; }
        static Dictionary<string, object> FirstAdd(Dictionary<string, object> e) { return ((Dictionary<string, object>[])e["add"])[0]; }

        [Test]
        static void 清單_base讀得到_page就是手動()
        {
            var auto = With(Good()).Parse().Mods[0];
            Check.True(!auto.Manual && auto.Base.Url != null && auto.Add.Count == 1 && auto.Drop[0] == "com/x/", "自動");
            Check.Eq("assets/a/lang/zh_tw.json", auto.Add[0].Path, "路徑");
            var manual = With(Good("https://www.curseforge.com/p")).Parse().Mods[0];
            Check.True(manual.Manual && manual.Page == "https://www.curseforge.com/p", "手動，頁面跟著原版");
        }

        [Test]
        static void 清單_來源要剛好一個()
        {
            Rejected(e => e["url"] = "https://cdn.modrinth.com/a.jar", "url 加 base");
            Rejected(e => e["page"] = "https://modrinth.com/a", "page 加 base");
            Rejected(e => e.Remove("base"), "都沒有");
            Rejected(e => Sub(e, "base").Remove("url"), "base 裡沒有來源");
            Rejected(e => Sub(e, "base")["page"] = "https://modrinth.com/a", "base 裡兩個");
            var both = Make.Entry("a", "a.jar", Base);
            both["page"] = "https://modrinth.com/a";
            Check.Throws<ManifestException>(() => With(both).Parse(), "url 加 page");
            var stray = Make.Entry("a", "a.jar", Base);
            stray["drop"] = new[] { "x" };
            Check.Throws<ManifestException>(() => With(stray).Parse(), "沒有 base 卻有 drop");
        }

        [Test]
        static void 清單_base和add的網址檔名指紋一樣要檢查()
        {
            Rejected(e => Sub(e, "base")["url"] = "http://cdn.modrinth.com/a.jar", "base http");
            Rejected(e => Sub(e, "base")["url"] = "https://evil.com/a.jar", "base 主機");
            Rejected(e => Sub(e, "base")["file"] = "..\\a.jar", "base 檔名");
            Rejected(e => Sub(e, "base")["sha256"] = "1", "base 指紋");
            Rejected(e => Sub(e, "base")["size"] = 0, "base 大小");
            Rejected(e => FirstAdd(e)["url"] = "https://evil.com/a", "add 主機");
            Rejected(e => FirstAdd(e).Remove("url"), "add 沒網址");
            Rejected(e => FirstAdd(e)["sha256"] = "zz", "add 指紋");
            foreach (var bad in new[] { "", "/a", "a\\b", "c:a", "../a", "a/../b", "a/.." })
            {
                Rejected(e => FirstAdd(e)["path"] = bad, "add 路徑 " + bad);
                Rejected(e => e["drop"] = new[] { bad }, "drop 路徑 " + bad);
            }
            var ok = Good();
            ok["drop"] = new[] { "a..b/c..", "資料/" };
            With(ok).Parse();
        }

        [Test]
        static void 清單_same()
        {
            var e = Make.Entry("alpha", "a.jar", Base);
            e["same"] = new[] { new Dictionary<string, object> { { "sha256", Make.Sha(Lang) }, { "size", Lang.Length } } };
            Check.Eq(Make.Sha(Lang), With(e).Parse().Mods[0].Same[0].Sha256, "讀到");
            e["same"] = new[] { new Dictionary<string, object> { { "sha256", "x" }, { "size", 2 } } };
            Check.Throws<ManifestException>(() => With(e).Parse(), "指紋格式");
        }

        static Plan Plan(GamePaths g, M m)
        {
            var cache = HashCache.Load(g);
            return Planner.Make(m.Parse(), ModScan.Scan(g.Mods, cache), PackState.Read(g, cache), new State());
        }

        [Test]
        static void same_算同一版_不下載不換_兩份時優先留()
        {
            var mine = Make.Zip("META-INF/mods.toml", "[[mods]]\nmodId=\"alpha\"\nversion=\"1.0\"\n# 壓縮方式不同\n");
            var e = Make.Entry("alpha", "alpha.jar", Base);
            e["same"] = new[] { new Dictionary<string, object> { { "sha256", Make.Sha(mine) }, { "size", mine.Length } } };
            var g = Sandbox.Game();
            Make.Put(g.Mods, "mine.jar", mine);
            Check.True(Plan(g, With(e)).Empty, "不動");
            Make.Put(g.Mods, "alpha.jar", Make.Jar("alpha", "0.9"));
            var p = Plan(g, With(e));
            Check.True(p.Installs.Count == 0 && p.ToBackup.Count == 1 && p.ToBackup[0].EndsWith("\\alpha.jar"), "留 same 那份");
        }

        [Test]
        static void same_關掉的直接打開()
        {
            var mine = Make.Jar("alpha", "1.0 同內容");
            var e = Make.Entry("alpha", "alpha.jar", Base);
            e["same"] = new[] { new Dictionary<string, object> { { "sha256", Make.Sha(mine) }, { "size", mine.Length } } };
            var g = Sandbox.Game();
            Make.Put(g.Mods, "mine.jar.disabled", mine);
            var p = Plan(g, With(e));
            Check.True(p.Installs.Count == 1 && p.Installs[0].From != null && p.ToBackup.Count == 0, "打開就好");
        }
    }
}
