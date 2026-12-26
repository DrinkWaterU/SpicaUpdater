using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace SpicaUpdater
{
    // 指紋和代號算過就記住，檔案沒變不重讀
    class HashCache
    {
        public class Item
        {
            public string Sha, Id, Version;
            public bool Read;
        }

        string path;
        Dictionary<string, Item> items;
        bool changed;
        public CancellationToken Cancel;

        public static HashCache Load(GamePaths game)
        {
            var path = Path.Combine(game.Work, "cache.json");
            var items = Io.ReadJson<Dictionary<string, Item>>(path) ?? new Dictionary<string, Item>();
            // 累積太多舊檔的紀錄就整份重算
            if (items.Count > 3000) items.Clear();
            return new HashCache { path = path, items = items };
        }

        public void Save()
        {
            if (!changed) return;
            try { Io.WriteJson(path, items); changed = false; }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        Item Find(FileInfo f)
        {
            var key = f.Name + "|" + f.Length + "|" + f.LastWriteTimeUtc.Ticks;
            Item item;
            if (!items.TryGetValue(key, out item) || item == null) items[key] = item = new Item();
            return item;
        }

        public string Sha(FileInfo f)
        {
            var item = Find(f);
            if (item.Sha == null)
            {
                Cancel.ThrowIfCancellationRequested();
                item.Sha = Io.Sha256(f.FullName, Cancel);
                changed = true;
            }
            return item.Sha;
        }

        public JarMeta Meta(FileInfo f)
        {
            var item = Find(f);
            if (item.Read) return new JarMeta { Id = item.Id, Version = item.Version };
            Cancel.ThrowIfCancellationRequested();
            var meta = JarInfo.Read(f.FullName);
            // 讀不到的不記：可能只是一時被別的程式占住
            if (meta == null) return null;
            item.Id = meta.Id;
            item.Version = meta.Version;
            item.Read = changed = true;
            return meta;
        }
    }

    class InstalledMod
    {
        public string Path, Id, Version;
        public long Size;
        public bool Disabled;
        public HashCache Cache;
        public string Name { get { return System.IO.Path.GetFileName(Path); } }

        public string Sha256()
        {
            var info = new FileInfo(Path);
            return Cache == null ? Io.Sha256(Path) : Cache.Sha(info);
        }

        // 先比大小，一樣才算指紋
        public bool Matches(ModEntry e)
        {
            return (Size == e.Size && Sha256() == e.Sha256) || e.Same.Any(s => Size == s.Size && Sha256() == s.Sha256);
        }
    }

    static class ModScan
    {
        public const string DisabledSuffix = ".disabled";

        // Id 是 null 的不是我們認得的模組，列出來只為了知道檔名被占用
        public static List<InstalledMod> Scan(string modsDir, HashCache cache)
        {
            var list = new List<InstalledMod>();
            if (!Directory.Exists(modsDir)) return list;
            foreach (var info in new DirectoryInfo(modsDir).EnumerateFileSystemInfos().OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase))
            {
                bool disabled = info.Name.EndsWith(".jar" + DisabledSuffix, StringComparison.OrdinalIgnoreCase);
                if (!disabled && !info.Name.EndsWith(".jar", StringComparison.OrdinalIgnoreCase)) continue;
                var mod = new InstalledMod { Path = info.FullName, Disabled = disabled, Size = -1, Cache = cache };
                var file = info as FileInfo;
                if (file != null)
                {
                    var meta = cache.Meta(file);
                    if (meta != null)
                    {
                        mod.Id = meta.Id;
                        mod.Version = meta.Version;
                    }
                    mod.Size = file.Length;
                }
                list.Add(mod);
            }
            return list;
        }
    }

    // resourcepacks 裡的 SPICA 材質包，以及 options.txt 目前套用的名字
    class PackState
    {
        public readonly List<InstalledMod> Files = new List<InstalledMod>();
        public readonly List<string> Applied = new List<string>();

        public static PackState Read(GamePaths game, HashCache cache)
        {
            var state = new PackState();
            if (Directory.Exists(game.Packs))
                foreach (var f in new DirectoryInfo(game.Packs).EnumerateFiles().Where(f => Manifest.PackName.IsMatch(f.Name)))
                    state.Files.Add(new InstalledMod { Path = f.FullName, Size = f.Length, Cache = cache });
            state.Applied.AddRange(OptionsFile.Applied(game.Options));
            return state;
        }
    }
}
