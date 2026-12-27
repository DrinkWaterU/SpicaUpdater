using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace SpicaUpdater
{
    // 「問管理員」複製的文字
    static class Report
    {
        const int Lines = 50;

        public static string Make(Roots roots, Settings s, Game game, IEnumerable<string> looked = null)
        {
            var text = new StringBuilder();
            Action<string, object> add = (name, value) => text.Append(name).Append('：').Append(value ?? "不知道").Append("\r\n");
            add("更新器版本", Config.Version);
            add("清單版本", s.ListVersion);
            add("啟動器", game == null ? null : game.Kind == Game.Prism ? "Prism" : "CurseForge");
            add("遊戲名稱", game == null ? null : game.Name);
            add("遊戲位置", game == null ? null : game.Paths.Root);
            add("最後一次結果", s.LastResult);
            if (looked != null && looked.Any())
            {
                text.Append("找過：\r\n");
                foreach (var line in looked) text.Append(line).Append("\r\n");
            }
            if (game != null)
            {
                text.Append("紀錄：\r\n");
                foreach (var line in Tail(Path.Combine(game.Paths.Work, "updater.log"))) text.Append(line).Append("\r\n");
            }
            return Hide(text.ToString(), roots.UserProfile);
        }

        static IEnumerable<string> Tail(string path)
        {
            try
            {
                if (!File.Exists(path)) return new string[0];
                var all = File.ReadAllLines(path, Io.Utf8);
                return all.Skip(Math.Max(0, all.Length - Lines));
            }
            catch (IOException) { return new string[0]; }
            catch (UnauthorizedAccessException) { return new string[0]; }
        }

        // 使用者資料夾裡有 Windows 使用者名稱
        public static string Hide(string text, string profile)
        {
            var parts = (profile ?? "").Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2) return text;
            return Regex.Replace(text, string.Join(@"[\\/]+", parts.Select(Regex.Escape)), "<使用者>", RegexOptions.IgnoreCase);
        }
    }
}
