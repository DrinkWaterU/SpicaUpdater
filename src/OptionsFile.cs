using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace SpicaUpdater
{
    // options.txt 只動材質包那兩行裡的 SPICA 那一格
    static class OptionsFile
    {
        const string Selected = "resourcePacks", Incompatible = "incompatibleResourcePacks";
        static readonly Encoding Raw = Encoding.GetEncoding(28591); // 一個位元組對一個字元，沒改到的部分原封不動
        static readonly Regex Entry = new Regex("\"file/(SPICA-pack-v\\d+\\.zip)\"");

        static Match Line(string text, string key) { return Regex.Match(text, "(?m)^" + key + ":[^\r\n]*"); }

        static string Read(string path) { return Raw.GetString(File.ReadAllBytes(path)); }

        // 有人把它設成唯讀，免得遊戲改掉按鍵設定；我們只動材質包那格，寫完設回去
        static void Write(string path, string text)
        {
            var was = File.GetAttributes(path);
            bool locked = (was & FileAttributes.ReadOnly) != 0;
            if (locked) File.SetAttributes(path, was & ~FileAttributes.ReadOnly);
            try { Io.WriteAtomic(path, Raw.GetBytes(text)); }
            finally { if (locked) File.SetAttributes(path, was); }
        }

        public static List<string> Applied(string path)
        {
            if (!File.Exists(path)) return new List<string>();
            return Entry.Matches(Line(Read(path), Selected).Value).Cast<Match>().Select(x => x.Groups[1].Value).ToList();
        }

        public static List<Edit> Edits(string path, PackChange pack)
        {
            var edits = new List<Edit>();
            if (!File.Exists(path)) return edits; // 遊戲還沒產生設定檔，不替它建
            var text = Read(path);
            var token = pack.Name == null ? null : "\"file/" + Raw.GetString(Io.Utf8.GetBytes(pack.Name)) + "\"";
            foreach (var key in new[] { Selected, Incompatible })
            {
                bool append = pack.Append && key == Selected;
                var line = Line(text, key);
                if (!line.Success)
                {
                    if (append) edits.Add(new Edit { Key = key, New = key + ":[\"vanilla\",\"mod_resources\"," + token + "]" });
                    continue;
                }
                var updated = Rewrite(line.Value, token, append, pack.Unapply);
                if (updated != line.Value) edits.Add(new Edit { Key = key, Old = line.Value, New = updated });
            }
            return edits;
        }

        static string Rewrite(string line, string token, bool append, bool unapply)
        {
            var found = Entry.Matches(line).Cast<Match>().ToList();
            // 從後面改起，前面的位置才不會跑掉
            for (int i = found.Count - 1; i >= 0; i--)
            {
                var m = found[i];
                if (!unapply && i == found.Count - 1) line = line.Remove(m.Index, m.Length).Insert(m.Index, token);
                else line = Cut(line, m.Index, m.Length);
            }
            if (append && found.Count == 0)
            {
                int end = line.LastIndexOf(']');
                if (end > 0) line = line.Insert(end, (line[end - 1] == '[' ? "" : ",") + token);
            }
            return line;
        }

        // 拿掉清單裡的一項，連同一個逗號
        static string Cut(string line, int at, int length)
        {
            if (line[at - 1] == ',') return line.Remove(at - 1, length + 1);
            if (at + length < line.Length && line[at + length] == ',') return line.Remove(at, length + 1);
            return line.Remove(at, length);
        }

        static bool Fits(string text, Edit e)
        {
            var line = Line(text, e.Key);
            return e.Old == null ? !line.Success : line.Success && line.Value == e.Old;
        }

        public static bool Applicable(string path, Edit e) { return File.Exists(path) && Fits(Read(path), e); }

        public static void Apply(string path, IList<Edit> edits)
        {
            var text = Read(path);
            foreach (var e in edits)
            {
                if (!Fits(text, e)) throw new IOException("options.txt 跟剛才不一樣");
                text = Change(text, e);
            }
            Write(path, text);
        }

        // 只改回還是我們寫的那樣的行；之後遊戲改過的就不動
        public static void Revert(string path, IList<Edit> edits)
        {
            if (edits.Count == 0 || !File.Exists(path)) return;
            var text = Read(path);
            var before = text;
            foreach (var e in edits.Reverse())
            {
                var back = new Edit { Key = e.Key, Old = e.New, New = e.Old };
                if (Fits(text, back)) text = Change(text, back);
            }
            if (text != before) Write(path, text);
        }

        static string Change(string text, Edit e)
        {
            var line = Line(text, e.Key);
            if (e.Old == null)
            {
                var eol = text.Contains("\r\n") ? "\r\n" : "\n";
                if (text.Length == 0 || text.EndsWith("\n")) return text + e.New + eol;
                return text + eol + e.New;
            }
            if (e.New != null) return text.Remove(line.Index, line.Length).Insert(line.Index, e.New);
            // 拿掉整行：跟加上去時用的是同一組換行，才會一個位元組都不差
            int start = line.Index, end = line.Index + line.Length;
            if (end < text.Length)
            {
                if (text[end] == '\r') end++;
                if (end < text.Length && text[end] == '\n') end++;
            }
            else
            {
                if (start > 0 && text[start - 1] == '\n') start--;
                if (start > 0 && text[start - 1] == '\r') start--;
            }
            return text.Remove(start, end - start);
        }
    }
}
