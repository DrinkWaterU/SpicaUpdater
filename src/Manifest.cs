using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace SpicaUpdater
{
    class ManifestException : Exception
    {
        public ManifestException(string message) : base(message) { }
    }

    // 官方原版：抓下來再組裝
    class BaseFile
    {
        public string File, Sha256, Url, Page;
        public long Size;
    }

    class AddFile
    {
        public string Path, Sha256, Url;
        public long Size;
    }

    class SameFile
    {
        public string Sha256;
        public long Size;
    }

    class ModEntry
    {
        // File、Sha256、Size 一律是最後放進 mods 的檔
        public string Id, Name, File, Sha256, Url, Page;
        public long Size;
        public BaseFile Base;
        public readonly List<string> Drop = new List<string>();
        public readonly List<AddFile> Add = new List<AddFile>();
        // 內容一樣但壓縮方式不同，也算這一版
        public readonly List<SameFile> Same = new List<SameFile>();
        public bool Manual { get { return Base != null ? Base.Url == null : Url == null; } }
    }

    class ModOption
    {
        public string Key, Name, Desc;
        public bool Recommended;
        public ModEntry Main;
        public readonly List<ModEntry> Needs = new List<ModEntry>();
    }

    class RemoveRule
    {
        public string Id;
        public bool Force;
    }

    class UpdaterInfo
    {
        public int Version;
        public string Url, Sha256;
        public long Size;
    }

    // 允許連到哪裡：清單是從網路拿的，不能讓它指到任意地方
    static class UrlRules
    {
        static readonly string[] Files = { "cdn.modrinth.com", "github.com", "raw.githubusercontent.com" };
        static readonly string[] Pages = { "www.curseforge.com", "modrinth.com", "github.com" };

        public static bool Download(Uri u) { return Safe(u) && (Files.Contains(u.Host) || Local(u)); }

        public static bool Redirect(Uri u)
        {
            return Download(u) || (Safe(u) && u.Host.EndsWith(".githubusercontent.com", StringComparison.Ordinal));
        }

        public static bool Page(Uri u) { return Safe(u) && (Pages.Contains(u.Host) || Local(u)); }

        static bool Safe(Uri u)
        {
            if (u == null || !u.IsAbsoluteUri || u.UserInfo != "") return false;
            return (u.Scheme == Uri.UriSchemeHttps && u.IsDefaultPort) || Local(u);
        }

        static bool Local(Uri u)
        {
#if TEST
            return u.Scheme == Uri.UriSchemeHttp && u.Host == "127.0.0.1";
#else
            return false;
#endif
        }
    }

    class Manifest
    {
        public const int Supported = 1;
        public static readonly Regex PackName = new Regex(@"^SPICA-pack-v\d+\.zip$");

        public int Format;
        public string Version;
        public readonly List<string> Notes = new List<string>();
        public UpdaterInfo Updater;
        public readonly List<ModEntry> Mods = new List<ModEntry>();
        public readonly List<ModOption> Options = new List<ModOption>();
        public readonly List<RemoveRule> Remove = new List<RemoveRule>();
        public ModEntry Pack;
        public string PackDesc;
        bool unreadable;
        public bool NeedsNewerUpdater { get { return unreadable || Format > Supported; } }

        public static Manifest Parse(string json)
        {
            object root;
            try { root = Io.Json().DeserializeObject(json); }
            catch (ArgumentException e) { throw new ManifestException("不是 JSON：" + e.Message); }
            catch (InvalidOperationException e) { throw new ManifestException("不是 JSON：" + e.Message); }

            var d = Object(root, "清單");
            var m = new Manifest { Format = (int)Number(d, "format") };
            if (d.ContainsKey("updater")) m.Updater = ReadUpdater(Object(d["updater"], "updater"));
            // 更新的格式看不懂，只拿更新器那一段
            if (m.NeedsNewerUpdater)
            {
                object v;
                if (d.TryGetValue("version", out v)) m.Version = v as string;
                return m;
            }

            try { m.ReadRest(d); }
            // 有新版更新器的話，看不懂可能是自己太舊：先更新自己
            catch (ManifestException) when (SelfUpdate.Newer(m))
            {
                return new Manifest { Format = m.Format, Version = m.Version, Updater = m.Updater, unreadable = true };
            }
            return m;
        }

        void ReadRest(Dictionary<string, object> d)
        {
            Version = Text(d, "version");
            foreach (var n in List(d, "notes"))
            {
                if (!(n is string)) throw new ManifestException("notes 只能是文字");
                Notes.Add((string)n);
            }
            Mods.AddRange(List(d, "mods").Select(x => ReadEntry(Object(x, "mods"))));
            foreach (var x in List(d, "options"))
            {
                var o = Object(x, "options");
                var option = new ModOption
                {
                    Key = Text(o, "key"), Name = Text(o, "name"), Desc = Optional(o, "desc") ?? "",
                    Recommended = Flag(o, "recommended"), Main = ReadEntry(Object(Get(o, "main"), "main"))
                };
                option.Needs.AddRange(List(o, "needs").Select(n => ReadEntry(Object(n, "needs"))));
                Options.Add(option);
            }
            foreach (var x in List(d, "remove"))
            {
                var r = Object(x, "remove");
                Remove.Add(new RemoveRule { Id = Text(r, "id").ToLowerInvariant(), Force = Flag(r, "force") });
            }
            if (d.ContainsKey("pack"))
            {
                var p = Object(d["pack"], "pack");
                var file = Text(p, "file");
                // 之後要靠檔名認出舊版，格式不能亂
                if (!PackName.IsMatch(file)) throw new ManifestException("材質包檔名要是 SPICA-pack-v數字.zip：" + file);
                Pack = new ModEntry { Name = file, File = file, Sha256 = Hash(p), Size = Size(p), Url = Link(Text(p, "url"), UrlRules.Download) };
                PackDesc = Optional(p, "desc") ?? "";
            }
            Check();
        }

        // 互相矛盾的清單整份不用
        void Check()
        {
            var required = new HashSet<string>(StringComparer.Ordinal);
            foreach (var e in Mods)
                if (!required.Add(e.Id)) throw new ManifestException("代號重複：" + e.Id);
            if (Options.Select(o => o.Key).Distinct().Count() != Options.Count || Options.Any(o => o.Key.StartsWith("@", StringComparison.Ordinal)))
                throw new ManifestException("選裝的 key 重複或用了保留字");
            if (Options.Select(o => o.Main.Id).Distinct().Count() != Options.Count || Options.Any(o => required.Contains(o.Main.Id)))
                throw new ManifestException("選裝主檔的代號重複");

            var all = Mods.Concat(Options.SelectMany(o => new[] { o.Main }.Concat(o.Needs))).ToList();
            if (all.GroupBy(e => e.File, StringComparer.OrdinalIgnoreCase).Any(g => g.Select(e => e.Id + e.Sha256).Distinct().Count() > 1))
                throw new ManifestException("兩個模組用同一個檔名");
            var ids = new HashSet<string>(all.Select(e => e.Id));
            foreach (var r in Remove)
                if (ids.Contains(r.Id)) throw new ManifestException("同時要裝又要移走：" + r.Id);
        }

        static ModEntry ReadEntry(Dictionary<string, object> d)
        {
            var e = new ModEntry { Id = Text(d, "id").ToLowerInvariant(), File = FileName(Text(d, "file")), Sha256 = Hash(d), Size = Size(d) };
            e.Name = Optional(d, "name") ?? e.Id;
            if (new[] { "url", "page", "base" }.Count(d.ContainsKey) != 1) throw new ManifestException("下載來源要剛好一個：" + e.Id);
            if (d.ContainsKey("base")) ReadBase(e, d);
            else
            {
                if (d.ContainsKey("drop") || d.ContainsKey("add")) throw new ManifestException("沒有 base 不能有 drop、add：" + e.Id);
                if (d.ContainsKey("url")) e.Url = Link(Text(d, "url"), UrlRules.Download);
                else e.Page = Link(Text(d, "page"), UrlRules.Page);
            }
            foreach (var x in List(d, "same"))
            {
                var same = Object(x, "same");
                e.Same.Add(new SameFile { Sha256 = Hash(same), Size = Size(same) });
            }
            return e;
        }

        static void ReadBase(ModEntry e, Dictionary<string, object> d)
        {
            var b = Object(d["base"], "base");
            if (b.ContainsKey("url") == b.ContainsKey("page")) throw new ManifestException("base 的 url 和 page 要剛好一個：" + e.Id);
            e.Base = new BaseFile { File = FileName(Text(b, "file")), Sha256 = Hash(b), Size = Size(b) };
            if (b.ContainsKey("url")) e.Base.Url = Link(Text(b, "url"), UrlRules.Download);
            else e.Page = e.Base.Page = Link(Text(b, "page"), UrlRules.Page); // 畫面一律看 e.Page
            foreach (var x in List(d, "drop")) e.Drop.Add(JarPath(x as string));
            foreach (var x in List(d, "add"))
            {
                var a = Object(x, "add");
                e.Add.Add(new AddFile { Path = JarPath(Text(a, "path")), Sha256 = Hash(a), Size = Size(a), Url = Link(Text(a, "url"), UrlRules.Download) });
            }
        }

        // jar 裡的路徑：可以有 /，但不能往外跑
        static string JarPath(string path)
        {
            if (string.IsNullOrEmpty(path) || path.StartsWith("/") || path.IndexOfAny(new[] { '\\', ':' }) >= 0 || path.Split('/').Contains(".."))
                throw new ManifestException("jar 裡的路徑不對：" + path);
            return path;
        }

        static UpdaterInfo ReadUpdater(Dictionary<string, object> d)
        {
            return new UpdaterInfo { Version = (int)Number(d, "version"), Url = Link(Text(d, "url"), UrlRules.Download), Sha256 = Hash(d), Size = Size(d) };
        }

        static string FileName(string name)
        {
            // CON、NUL 這類名字在 Windows 是裝置，加了副檔名也一樣
            if (name.Length <= 4 || !name.EndsWith(".jar", StringComparison.OrdinalIgnoreCase) || name.Contains("..") || name.StartsWith(" ")
                || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
                || Regex.IsMatch(name, @"^(con|prn|aux|nul|com\d|lpt\d)\s*\.", RegexOptions.IgnoreCase))
                throw new ManifestException("檔名不對：" + name);
            return name;
        }

        static string Link(string url, Func<Uri, bool> allowed)
        {
            Uri u;
            if (!Uri.TryCreate(url, UriKind.Absolute, out u) || !allowed(u)) throw new ManifestException("網址不允許：" + url);
            return u.AbsoluteUri;
        }

        static string Hash(Dictionary<string, object> d)
        {
            var s = Text(d, "sha256").ToLowerInvariant();
            if (!Regex.IsMatch(s, "^[0-9a-f]{64}$")) throw new ManifestException("sha256 格式不對");
            return s;
        }

        static long Size(Dictionary<string, object> d)
        {
            var n = Number(d, "size");
            if (n <= 0) throw new ManifestException("size 要大於 0");
            return n;
        }

        static object Get(Dictionary<string, object> d, string key)
        {
            object v;
            if (!d.TryGetValue(key, out v)) throw new ManifestException("少了 " + key);
            return v;
        }

        static Dictionary<string, object> Object(object v, string what)
        {
            var d = v as Dictionary<string, object>;
            if (d == null) throw new ManifestException(what + " 格式不對");
            return d;
        }

        static string Text(Dictionary<string, object> d, string key)
        {
            var s = Get(d, key) as string;
            if (string.IsNullOrEmpty(s)) throw new ManifestException(key + " 要是文字");
            return s;
        }

        static string Optional(Dictionary<string, object> d, string key)
        {
            object v;
            if (!d.TryGetValue(key, out v) || v == null) return null;
            if (!(v is string)) throw new ManifestException(key + " 要是文字");
            return (string)v;
        }

        static long Number(Dictionary<string, object> d, string key)
        {
            var v = Get(d, key);
            if (v is int) return (int)v;
            if (v is long) return (long)v;
            throw new ManifestException(key + " 要是整數");
        }

        static bool Flag(Dictionary<string, object> d, string key)
        {
            object v;
            if (!d.TryGetValue(key, out v)) return false;
            if (!(v is bool)) throw new ManifestException(key + " 要是 true 或 false");
            return (bool)v;
        }

        static IEnumerable<object> List(Dictionary<string, object> d, string key)
        {
            object v;
            if (!d.TryGetValue(key, out v)) return new object[0];
            var list = v as object[];
            if (list == null) throw new ManifestException(key + " 要是清單");
            return list;
        }
    }
}
