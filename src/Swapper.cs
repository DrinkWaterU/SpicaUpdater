using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace SpicaUpdater
{
    // 路徑都是相對於遊戲位置，遊戲資料夾改名了也還原得回來
    class Step
    {
        public string From, To;
        public string Sha; // 有值表示是從暫存區放進來的新檔
    }

    // options.txt 的一整行；Old 是 null 表示原本沒有，New 是 null 表示拿掉
    class Edit
    {
        public string Key, Old, New;
    }

    class Journal
    {
        public string Folder; // 備份資料夾；還原上次更新時是 null
        public string Version;
        public List<Step> Steps = new List<Step>();
        public List<Edit> Options = new List<Edit>();
        public List<string> Removed = new List<string>();
    }

    // 換檔：先把要做的事寫進 journal，任何時候被關掉都能倒著做回去
    static class Swapper
    {
        const string Half = ".spica-new";

        public static string JournalPath(GamePaths game) { return Path.Combine(game.Work, "journal.json"); }

        public static string Full(GamePaths game, string relative)
        {
            var full = Path.GetFullPath(Path.Combine(game.Root, relative));
            if (!full.StartsWith(game.Root + "\\", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("路徑跑到遊戲外面：" + relative);
            return full;
        }

        public static string Relative(GamePaths game, string full) { return full.Substring(game.Root.Length + 1); }

        // 丟例外時不自己收拾，由呼叫的人叫 Recover（跟程式被關掉走同一條路）
        public static void Apply(GamePaths game, Journal journal, Action<string> point)
        {
            Io.WriteJson(JournalPath(game), journal);
            point("journal");
            for (int i = 0; i < journal.Steps.Count; i++)
            {
                var s = journal.Steps[i];
                string from = Full(game, s.From), to = Full(game, s.To);
                Directory.CreateDirectory(Path.GetDirectoryName(to));
                if (s.Sha != null)
                {
                    // 正式檔名底下永遠只會是完整的檔（mods 在別顆硬碟時，搬移是邊複製邊寫）
                    Io.Move(from, to + Half);
                    point("half " + i);
                    Io.Move(to + Half, to);
                }
                else Io.Move(from, to);
                point("step " + i);
            }
            if (journal.Options.Count > 0)
            {
                OptionsFile.Apply(game.Options, journal.Options);
                point("options");
            }
            if (journal.Folder != null)
            {
                Record(game, journal);
                point("list");
            }
            File.Delete(JournalPath(game));
        }

        public static string ListPath(GamePaths game, string folder) { return Path.Combine(Full(game, folder), "list.json"); }

        // 這次換了什麼。同一次更新分兩段做時接在後面
        static void Record(GamePaths game, Journal journal)
        {
            var path = ListPath(game, journal.Folder);
            var all = Io.ReadJson<Journal>(path) ?? new Journal { Folder = journal.Folder };
            all.Version = journal.Version;
            all.Steps.AddRange(journal.Steps);
            all.Options.AddRange(journal.Options);
            all.Removed.AddRange(journal.Removed);
            Io.WriteJson(path, all);
        }

        // 有沒做完的就倒著還原。重複跑結果一樣。回傳 false 表示還沒還原乾淨
        public static bool Recover(GamePaths game, Action<string> point)
        {
            var path = JournalPath(game);
            if (!File.Exists(path)) return true;
            Journal journal;
            try
            {
                journal = Io.ReadJson<Journal>(path);
                if (journal == null) throw new InvalidDataException("journal 讀不懂");
                foreach (var s in journal.Steps)
                {
                    Full(game, s.From);
                    Full(game, s.To);
                }
            }
            catch (Exception e) when (e is InvalidDataException || e is ArgumentException)
            {
                // 照著做比不做更危險；擺一邊，下次更新照實際檔案重新決定
                Io.Log(game, "journal 不能用：" + e.Message);
                if (File.Exists(path + ".bad")) File.Delete(path + ".bad");
                File.Move(path, path + ".bad");
                return false;
            }

            bool clean = Try(game, () => OptionsFile.Revert(game.Options, journal.Options));
            for (int i = journal.Steps.Count - 1; i >= 0; i--)
            {
                var step = journal.Steps[i];
                clean &= Try(game, () => Undo(game, step));
                point("undo " + i);
            }
            if (!clean) return false;
            try { File.Delete(path); }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
            Try(game, () => DropEmpty(game, journal.Folder));
            return true;
        }

        static bool Try(GamePaths game, Action act)
        {
            try
            {
                act();
                return true;
            }
            catch (IOException e) { Io.Log(game, "還原不了：" + e.Message); return false; }
            catch (UnauthorizedAccessException e) { Io.Log(game, "還原不了：" + e.Message); return false; }
        }

        // 只搬得回「確定是那一步弄的」狀態：原位置空著才搬回去，新檔要指紋對才收走
        static void Undo(GamePaths game, Step s)
        {
            string from = Full(game, s.From), to = Full(game, s.To);
            if (s.Sha == null)
            {
                if (File.Exists(from) || !File.Exists(to)) return;
                // 玩家可能把整個資料夾刪掉重建過
                Directory.CreateDirectory(Path.GetDirectoryName(from));
                Io.Move(to, from);
                return;
            }
            if (File.Exists(to + Half)) File.Delete(to + Half);
            if (!File.Exists(to) || Io.Sha256(to) != s.Sha) return;
            Directory.CreateDirectory(Path.GetDirectoryName(from));
            if (File.Exists(from)) File.Delete(from);
            Io.Move(to, from);
        }

        static void DropEmpty(GamePaths game, string folder)
        {
            if (folder == null) return;
            var dir = Full(game, folder);
            if (Directory.Exists(dir) && !Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Any())
                Directory.Delete(dir, true);
        }

        // 「還原上次更新」要做的步驟：原本的步驟倒過來，做不到的略過
        public static Journal Inverse(GamePaths game, Journal done)
        {
            var back = new Journal();
            var moved = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            Func<string, bool> exists = p => moved.ContainsKey(p) ? moved[p] : File.Exists(Full(game, p));
            foreach (var s in Enumerable.Reverse(done.Steps))
            {
                if (!exists(s.To)) continue;
                if (s.Sha != null)
                {
                    if (Io.Sha256(Full(game, s.To)) != s.Sha) continue;
                    // 暫存區那份是快取，可以蓋掉
                    if (File.Exists(Full(game, s.From))) File.Delete(Full(game, s.From));
                }
                else if (exists(s.From)) continue;
                back.Steps.Add(new Step { From = s.To, To = s.From });
                moved[s.To] = false;
                moved[s.From] = true;
            }
            foreach (var e in Enumerable.Reverse(done.Options))
            {
                var edit = new Edit { Key = e.Key, Old = e.New, New = e.Old };
                if (OptionsFile.Applicable(game.Options, edit)) back.Options.Add(edit);
            }
            return back;
        }
    }
}
