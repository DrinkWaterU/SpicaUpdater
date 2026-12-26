using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace SpicaUpdater
{
    // 指紋、原子寫入、JSON、紀錄檔
    static class Io
    {
        public static readonly Encoding Utf8 = new UTF8Encoding(false);

        public static JavaScriptSerializer Json() { return new JavaScriptSerializer { MaxJsonLength = int.MaxValue }; }

        // 給具名鎖用的短指紋
        public static string Hash(string text)
        {
            using (var sha = new SHA256Cng())
                return BitConverter.ToString(sha.ComputeHash(Utf8.GetBytes(text)), 0, 12).Replace("-", "");
        }

        public static string Sha256(string path, CancellationToken ct = default(CancellationToken))
        {
            using (var sha = new SHA256Cng())
            using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                var buffer = new byte[1 << 16];
                int n;
                while ((n = file.Read(buffer, 0, buffer.Length)) > 0)
                {
                    ct.ThrowIfCancellationRequested();
                    sha.TransformBlock(buffer, 0, n, null, 0);
                }
                sha.TransformFinalBlock(buffer, 0, 0);
                return BitConverter.ToString(sha.Hash).Replace("-", "").ToLowerInvariant();
            }
        }

        // 防毒常會短暫占住剛寫好、剛改名的檔，等一下再試；一直占著就照樣丟錯
        public static void Patient(Action act)
        {
            for (int tries = 0; ; tries++)
            {
                try
                {
                    act();
                    return;
                }
                catch (Exception e) when (tries < 10 && (e is IOException || e is UnauthorizedAccessException)
                    && !(e is FileNotFoundException) && !(e is DirectoryNotFoundException))
                {
                    Thread.Sleep(100);
                }
            }
        }

        public static void Move(string from, string to) { Patient(() => File.Move(from, to)); }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
        static extern bool MoveFileExW(string from, string to, uint flags);

        // 一步蓋過去。File.Replace 會先把舊檔改成別的名字，剛好斷電的話檔案就不見了
        static void Over(string from, string to)
        {
            const uint ReplaceAndFlush = 0x1 | 0x8;
            if (MoveFileExW(from, to, ReplaceAndFlush)) return;
            var error = new Win32Exception();
            if (error.NativeErrorCode == 5) throw new UnauthorizedAccessException(error.Message + "：" + to);
            throw new IOException(error.Message + "：" + to);
        }

        // 先寫進磁碟再換名字：任何時候被關掉，檔案不是舊的就是新的
        public static void WriteAtomic(string path, byte[] data)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            var tmp = path + ".spica-tmp";
            try
            {
                using (var file = new FileStream(tmp, FileMode.Create, FileAccess.Write))
                {
                    file.Write(data, 0, data.Length);
                    file.Flush(true);
                }
                Patient(() => Over(tmp, path));
            }
            finally
            {
                // 換不上去就不要把暫存檔留在玩家的遊戲裡
                if (File.Exists(tmp)) File.Delete(tmp);
            }
        }

        public static void WriteJson(string path, object value) { WriteAtomic(path, Utf8.GetBytes(Json().Serialize(value))); }

        // 沒有檔案或內容壞掉都回 null
        public static T ReadJson<T>(string path) where T : class
        {
            if (!File.Exists(path)) return null;
            try { return Json().Deserialize<T>(File.ReadAllText(path, Utf8)); }
            catch (ArgumentException) { return null; }
            catch (InvalidOperationException) { return null; }
        }

        public static void Log(GamePaths game, string line)
        {
            try
            {
                var path = Path.Combine(game.Work, "updater.log");
                Directory.CreateDirectory(game.Work);
                var info = new FileInfo(path);
                if (info.Exists && info.Length > 1 << 20) info.Delete();
                File.AppendAllText(path, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss ") + line + "\r\n", Utf8);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
