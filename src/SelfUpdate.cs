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

        // 下載、核對、試跑、換上；超過時限或任何問題都回 false，舊的照用
        public static bool Fetch(Http http, UpdaterInfo u, string home, TimeSpan limit, Func<string, bool> works)
        {
            try
            {
                if (File.Exists(Installed(home)) && Io.Sha256(Installed(home)) == u.Sha256) return true;
                var data = new MemoryStream();
                using (var budget = new CancellationTokenSource(limit))
                    http.Download(u.Url, u.Size, data, n => { }, null, budget.Token);
                return Place(home, data.ToArray(), exe => Io.Sha256(exe) == u.Sha256 && works(exe));
            }
            catch (Exception e) when (e is NetworkException || e is ContentException || e is OperationCanceledException
                || e is IOException || e is UnauthorizedAccessException)
            {
                return false;
            }
        }

        // 整份寫好、確認能用才換名字上去，中途斷電也不會只剩半個。
        // 用內容寫出新檔（不帶「從網路下載」的記號）。正在執行的舊版刪不掉但可以改名
        public static bool Place(string home, byte[] data, Func<string, bool> works = null)
        {
            var target = Installed(home);
            var next = target + ".new";
            Io.WriteAtomic(next, data);
            if (works != null && !works(next))
            {
                Io.Patient(() => File.Delete(next));
                return false;
            }
            string old = null;
            if (File.Exists(target))
            {
                old = target + "." + DateTime.Now.Ticks + ".old";
                Io.Move(target, old);
            }
            try { Io.Move(next, target); }
            catch
            {
                if (old != null && !File.Exists(target)) Io.Move(old, target);
                throw;
            }
            return true;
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
