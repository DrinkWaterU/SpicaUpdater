using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace SpicaUpdater
{
    // 暫存區裡的檔一律用指紋當名字；在那裡的都是核對過的
    static class Downloader
    {
        public static string Dir(GamePaths game) { return Path.Combine(game.Work, "staging"); }

        public static bool Ready(string path, string sha) { return File.Exists(path) && Io.Sha256(path) == sha; }

        static void Get(Http http, string url, string sha, long size, string dir, Action<long> received, Func<bool> stop, CancellationToken ct)
        {
            var final = Path.Combine(dir, sha);
            if (Ready(final, sha)) return;
            Directory.CreateDirectory(dir);
            var part = final + ".part";
            using (var file = new FileStream(part, FileMode.Create, FileAccess.Write))
                http.Download(url, size, file, received, stop, ct);
            Accept(part, final, sha, () => new ContentException("指紋不對：" + url));
        }

        static void Accept(string part, string final, string sha, Func<Exception> wrong)
        {
            if (Io.Sha256(part) != sha)
            {
                File.Delete(part);
                throw wrong();
            }
            if (File.Exists(final)) Io.Patient(() => File.Delete(final));
            Io.Move(part, final);
        }

        // 讓 staging/<sha256> 變成最後要放進遊戲的檔；要組裝的先抓齊原版和要放進去的檔
        public static void Fetch(Http http, ModEntry e, string dir, Action<double> part, Func<bool> stop, CancellationToken ct)
        {
            if (Ready(Path.Combine(dir, e.Sha256), e.Sha256)) return;
            if (e.Base == null)
            {
                Get(http, e.Url, e.Sha256, e.Size, dir, n => part((double)n / e.Size), stop, ct);
                return;
            }
            double total = e.Base.Size + e.Add.Sum(a => a.Size);
            Get(http, e.Base.Url, e.Base.Sha256, e.Base.Size, dir, n => part(n / total), stop, ct);
            FetchAdds(http, e, dir, n => part((e.Base.Size + n) / total), stop, ct);
            Assemble(e, dir);
        }

        public static void FetchAdds(Http http, ModEntry e, string dir, Action<long> received, Func<bool> stop, CancellationToken ct)
        {
            long before = 0;
            foreach (var a in e.Add)
            {
                Get(http, a.Url, a.Sha256, a.Size, dir, n => received(before + n), stop, ct);
                before += a.Size;
            }
        }

        public static void Assemble(ModEntry e, string dir)
        {
            var final = Path.Combine(dir, e.Sha256);
            if (Ready(final, e.Sha256)) return;
            var part = final + ".part";
            var add = e.Add.Select(a => new KeyValuePair<string, string>(a.Path, Path.Combine(dir, a.Sha256))).ToList();
            JarPatch.Build(Path.Combine(dir, e.Base.Sha256), e.Drop, add, part);
            Accept(part, final, e.Sha256, () => new PatchException("組裝結果不對：" + e.Id));
        }

        // 玩家自己從網頁下載的檔：只看大小和指紋，檔名不管；原檔留著
        public static bool TakeFromFolder(string folder, string sha, long size, string dir)
        {
            var final = Path.Combine(dir, sha);
            if (Ready(final, sha)) return true;
            if (!Directory.Exists(folder)) return false;
            foreach (var f in new DirectoryInfo(folder).EnumerateFiles().Where(f => f.Length == size))
            {
                try
                {
                    if (Io.Sha256(f.FullName) != sha) continue;
                    Directory.CreateDirectory(dir);
                    File.Copy(f.FullName, final + ".part", true);
                    File.SetAttributes(final + ".part", FileAttributes.Normal);
                    Accept(final + ".part", final, sha, () => new IOException("複製後指紋不對"));
                    return true;
                }
                // 瀏覽器還占著就下次再看
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            return false;
        }
    }
}
