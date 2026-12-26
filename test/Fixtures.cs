using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;

namespace SpicaUpdater.Tests
{
    // 所有測試資料都在系統暫存的一個新資料夾；名稱故意含中文和空格
    static class Sandbox
    {
        public static readonly string Root = Path.Combine(Path.GetTempPath(), "斯碧卡 測試 " + Guid.NewGuid().ToString("N").Substring(0, 8));
        static int next;

        public static string Dir()
        {
            var d = Path.Combine(Root, "玩家 王小明 " + (++next));
            Directory.CreateDirectory(d);
            return d;
        }

        public static GamePaths Game()
        {
            var g = new GamePaths(Path.Combine(Dir(), "我的 遊戲", "minecraft"));
            Directory.CreateDirectory(g.Mods);
            Directory.CreateDirectory(g.Packs);
            return g;
        }

        public static void Clean()
        {
            // 防毒可能正好在裡面放暫存檔，刪不掉就等一下
            for (int tries = 0; Directory.Exists(Root); tries++)
            {
                try { Directory.Delete(Root, true); }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                {
                    if (tries >= 10)
                    {
                        Console.WriteLine("暫存資料夾沒清掉：" + Root);
                        return;
                    }
                    System.Threading.Thread.Sleep(200);
                }
            }
        }
    }

    static class Make
    {
        // 時間固定，同樣內容產生一模一樣的位元組，指紋才比得起來
        public static byte[] Zip(params string[] namesAndTexts)
        {
            var ms = new MemoryStream();
            using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, true))
                for (int i = 0; i < namesAndTexts.Length; i += 2)
                {
                    var e = zip.CreateEntry(namesAndTexts[i]);
                    e.LastWriteTime = new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero);
                    using (var w = new StreamWriter(e.Open(), new UTF8Encoding(false))) w.Write(namesAndTexts[i + 1]);
                }
            return ms.ToArray();
        }

        public static byte[] Jar(string id, string version)
        {
            return Zip("META-INF/mods.toml", "modLoader=\"javafml\"\n[[mods]]\nmodId=\"" + id + "\"\nversion=\"" + version + "\"\n");
        }

        public static string Sha(byte[] data)
        {
            using (var s = SHA256.Create()) return BitConverter.ToString(s.ComputeHash(data)).Replace("-", "").ToLowerInvariant();
        }

        public static string Put(string dir, string name, byte[] data)
        {
            var p = Path.Combine(dir, name);
            Directory.CreateDirectory(Path.GetDirectoryName(p));
            File.WriteAllBytes(p, data);
            return p;
        }

        public static Dictionary<string, object> Entry(string id, string file, byte[] data, string url = null, string page = null)
        {
            var d = new Dictionary<string, object> { { "id", id }, { "name", id }, { "file", file }, { "sha256", Sha(data) }, { "size", data.Length } };
            if (page != null) d["page"] = page;
            else d["url"] = url ?? "https://cdn.modrinth.com/" + file;
            return d;
        }

        public static string Json(object o) { return new JavaScriptSerializer().Serialize(o); }
    }

    // 測試裡手寫清單用
    class M
    {
        public string Version = "2027-01-03.1";
        public int Format = 1;
        public List<object> Notes = new List<object> { "修好一個當掉" };
        public List<object> Mods = new List<object>(), Options = new List<object>(), Remove = new List<object>();
        public object Pack, Updater;

        public M Mod(string id, string file, byte[] data, string url = null, string page = null)
        {
            Mods.Add(Make.Entry(id, file, data, url, page));
            return this;
        }

        public M Option(string key, Dictionary<string, object> main, bool recommended = false, params Dictionary<string, object>[] needs)
        {
            Options.Add(new Dictionary<string, object> { { "key", key }, { "name", key }, { "desc", "說明" }, { "recommended", recommended },
                { "main", main }, { "needs", needs.Cast<object>().ToArray() } });
            return this;
        }

        public M Drop(string id, bool force = false)
        {
            Remove.Add(new Dictionary<string, object> { { "id", id }, { "force", force } });
            return this;
        }

        public M WithPack(string file, byte[] data, string url = null)
        {
            var d = Make.Entry("pack", file, data, url);
            d.Remove("id");
            d.Remove("name");
            d["desc"] = "材質包";
            Pack = d;
            return this;
        }

        public string Json()
        {
            var d = new Dictionary<string, object> { { "format", Format }, { "version", Version }, { "notes", Notes },
                { "mods", Mods }, { "options", Options }, { "remove", Remove } };
            if (Pack != null) d["pack"] = Pack;
            if (Updater != null) d["updater"] = Updater;
            return Make.Json(d);
        }

        public Manifest Parse() { return Manifest.Parse(Json()); }
    }
}
