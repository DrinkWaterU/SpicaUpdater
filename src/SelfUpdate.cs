using System;
using System.IO;
using System.Threading;

namespace SpicaUpdater
{
    // 換掉裝好的那一份 exe
    static class SelfUpdate
    {
        public const string Name = "SpicaUpdater.exe";
        public const string Marker = "SPICA_UPDATED"; // 換過一次再開起來的記號，免得無限重開

        public static string Installed(string home) { return Path.Combine(home, Name); }

        public static bool Newer(Manifest m) { return m != null && m.Updater != null && m.Updater.Version > Config.Version; }

        // 下載、核對、換上；超過時限或任何問題都回 false，舊的照用
        public static bool Fetch(Http http, UpdaterInfo u, string home, TimeSpan limit)
        {
            try
            {
                var target = Installed(home);
                if (File.Exists(target) && Io.Sha256(target) == u.Sha256) return true;
                var data = new MemoryStream();
                using (var budget = new CancellationTokenSource(limit))
                    http.Download(u.Url, u.Size, data, n => { }, null, budget.Token);
                var tmp = target + ".new";
                Io.WriteAtomic(tmp, data.ToArray());
                try
                {
                    if (Io.Sha256(tmp) != u.Sha256) return false;
                    Place(home, data.ToArray());
                    return true;
                }
                finally { File.Delete(tmp); }
            }
            catch (Exception e) when (e is NetworkException || e is ContentException || e is OperationCanceledException
                || e is IOException || e is UnauthorizedAccessException)
            {
                return false;
            }
        }

        // 用內容寫出新檔（不帶「從網路下載」的記號）。正在執行的舊版刪不掉但可以改名
        public static void Place(string home, byte[] data)
        {
            var target = Installed(home);
            Directory.CreateDirectory(home);
            string old = null;
            if (File.Exists(target))
            {
                old = target + "." + DateTime.Now.Ticks + ".old";
                Io.Move(target, old);
            }
            try { Io.WriteAtomic(target, data); }
            catch
            {
                if (old != null && !File.Exists(target)) Io.Move(old, target);
                throw;
            }
        }

        public static void Clean(string home)
        {
            if (!Directory.Exists(home)) return;
            foreach (var old in Directory.GetFiles(home, "*.old"))
            {
                try { File.Delete(old); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { } // 還在執行，下次再刪
            }
        }
    }
}
