using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text.RegularExpressions;

namespace SpicaUpdater
{
    class JarMeta
    {
        public string Id, Version;
    }

    static class JarInfo
    {
        // 打不開的壓縮檔（多半是下載到一半的）。只是被占住、沒有代號的都不算
        public static bool Broken(string path)
        {
            try
            {
                using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var zip = new ZipArchive(file, ZipArchiveMode.Read))
                    return zip.Entries.Count == 0;
            }
            catch (InvalidDataException) { return true; }
            catch (ArgumentException) { return true; } // 裡面的檔名是亂碼
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }

        // 發布工具要用同一套讀法，順序改了兩邊一起改
        public static JarMeta Read(string path)
        {
            try
            {
                using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var zip = new ZipArchive(file, ZipArchiveMode.Read))
                {
                    var manifest = Attributes(Text(zip, "META-INF/MANIFEST.MF"));
                    var meta = Toml(Text(zip, "META-INF/mods.toml")) ?? Fabric(Text(zip, "fabric.mod.json"));
                    if (meta == null)
                    {
                        string name;
                        if (!manifest.TryGetValue("Automatic-Module-Name", out name)) return null;
                        meta = new JarMeta { Id = name };
                    }
                    if (meta.Version == null || meta.Version == "${file.jarVersion}") manifest.TryGetValue("Implementation-Version", out meta.Version);
                    meta.Id = meta.Id.ToLowerInvariant();
                    return meta;
                }
            }
            catch (IOException) { return null; }
            catch (InvalidDataException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
            catch (NotSupportedException) { return null; }
            catch (ArgumentException) { return null; }
        }

        static string Text(ZipArchive zip, string name)
        {
            var entry = zip.GetEntry(name);
            if (entry == null || entry.Length > 1 << 20) return null;
            using (var reader = new StreamReader(entry.Open(), Io.Utf8, true)) return reader.ReadToEnd();
        }

        // 只要第一個 [[mods]] 的 modId 和 version；多行字串裡長得像表頭的不能當真
        static JarMeta Toml(string text)
        {
            if (text == null) return null;
            var meta = new JarMeta();
            string inString = null;
            bool inMods = false;
            foreach (var raw in text.Split('\n'))
            {
                var line = raw.Trim();
                if (inString != null)
                {
                    if (line.Contains(inString)) inString = null;
                    continue;
                }
                if (line.StartsWith("#")) continue;
                var open = Regex.Match(line, "^[^=#]+=\\s*(\"\"\"|''')");
                if (open.Success)
                {
                    var quote = open.Groups[1].Value;
                    if (line.IndexOf(quote, open.Length, StringComparison.Ordinal) < 0) inString = quote;
                    continue;
                }
                if (line.StartsWith("["))
                {
                    if (inMods) break;
                    inMods = Regex.IsMatch(line, @"^\[\[\s*mods\s*\]\]");
                    continue;
                }
                if (!inMods) continue;
                var kv = Regex.Match(line, "^[\"']?(modId|version)[\"']?\\s*=\\s*(?:\"([^\"]*)\"|'([^']*)')");
                if (!kv.Success) continue;
                var value = kv.Groups[2].Success ? kv.Groups[2].Value : kv.Groups[3].Value;
                if (kv.Groups[1].Value == "modId") meta.Id = value;
                else meta.Version = value;
            }
            return string.IsNullOrEmpty(meta.Id) ? null : meta;
        }

        static JarMeta Fabric(string text)
        {
            if (text == null) return null;
            try
            {
                var d = Io.Json().DeserializeObject(text) as Dictionary<string, object>;
                object id, version;
                if (d == null || !d.TryGetValue("id", out id) || !(id is string) || (string)id == "") return null;
                d.TryGetValue("version", out version);
                return new JarMeta { Id = (string)id, Version = version as string };
            }
            catch (ArgumentException) { return null; }
            catch (InvalidOperationException) { return null; }
        }

        // MANIFEST.MF 超過 72 位元組會折行，下一行以空格開頭
        static Dictionary<string, string> Attributes(string text)
        {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (text == null) return map;
            var unfolded = Regex.Replace(text, "(\r\n|\r|\n) ", "");
            foreach (var line in unfolded.Split('\r', '\n'))
            {
                if (line.Length == 0) continue;
                var colon = line.IndexOf(':');
                if (colon <= 0) continue;
                var key = line.Substring(0, colon);
                if (!map.ContainsKey(key)) map[key] = line.Substring(colon + 1).Trim();
            }
            return map;
        }
    }
}
