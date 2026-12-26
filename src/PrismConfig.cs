using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace SpicaUpdater
{
    enum HookStatus { Hooked, AlreadyHooked, HasCustom, Failed }

    // 掛上之前那兩行原本的樣子；null 是原本沒有那一行
    class HookUndo
    {
        public string Override, PreLaunch;
    }

    class HookResult
    {
        public HookStatus Status;
        public HookUndo Undo; // 只有 Hooked 有
    }

    // Prism 的設定檔（Qt INI）。只換自己那兩行，其他位元組原封不動
    static class PrismConfig
    {
        // 最後的 exit 0 不能拿掉：Prism 看到指令失敗就不開遊戲
        public const string Command = @"cmd /d /c cd /d %LOCALAPPDATA%\SpicaUpdater & .\SpicaUpdater.exe hook & .\SpicaUpdater.exe recover & exit 0";
        const string Pre = "PreLaunchCommand", Override = "OverrideCommands";
        static readonly string[] Others = { "WrapperCommand", "PostExitCommand" };
        static readonly Encoding Raw = Encoding.GetEncoding(28591); // 一個位元組對一個字元

        class Line
        {
            public string Text, End;
        }

        class Ini
        {
            public readonly List<Line> Lines = new List<Line>();

            public static Ini Read(string path, Encoding encoding)
            {
                var ini = new Ini();
                foreach (Match m in Regex.Matches(encoding.GetString(File.ReadAllBytes(path)), "([^\r\n]*)(\r\n|\r|\n|$)"))
                    if (m.Length > 0) ini.Lines.Add(new Line { Text = m.Groups[1].Value, End = m.Groups[2].Value });
                return ini;
            }

            public string Join() { return string.Concat(Lines.Select(l => l.Text + l.End)); }

            // [General] 段裡的行號；很舊的檔沒有段名，開頭那些也算
            IEnumerable<int> General()
            {
                bool inside = true;
                for (int i = 0; i < Lines.Count; i++)
                {
                    var t = Lines[i].Text.TrimStart('\uFEFF', 'ï', '»', '¿').Trim();
                    if (t.StartsWith("[") && t.EndsWith("]"))
                    {
                        inside = t == "[General]";
                        if (inside) yield return i;
                    }
                    else if (inside) yield return i;
                }
            }

            public int Find(string key)
            {
                foreach (var i in General())
                {
                    var t = Lines[i].Text;
                    int eq = t.IndexOf('=');
                    if (eq > 0 && t.Substring(0, eq).Trim() == key) return i;
                }
                return -1;
            }

            public string Text(string key)
            {
                var i = Find(key);
                return i < 0 ? null : Lines[i].Text;
            }

            public string Value(string key)
            {
                var line = Text(key);
                return line == null ? "" : Decode(line.Substring(line.IndexOf('=') + 1).Trim());
            }

            // line 是 null 表示拿掉
            public void Set(string key, string line)
            {
                var i = Find(key);
                if (line == null)
                {
                    if (i < 0) return;
                    if (i == Lines.Count - 1 && Lines[i].End == "" && i > 0) Lines[i - 1].End = "";
                    Lines.RemoveAt(i);
                    return;
                }
                if (i >= 0)
                {
                    Lines[i].Text = line;
                    return;
                }
                var end = Lines.Any(l => l.End == "\r\n") ? "\r\n" : "\n";
                var at = General().Where(n => Lines[n].Text.Trim() != "").Select(n => n + 1).DefaultIfEmpty(0).Last();
                var added = new Line { Text = line, End = end };
                if (at == Lines.Count && at > 0 && Lines[at - 1].End == "")
                {
                    Lines[at - 1].End = end;
                    added.End = "";
                }
                Lines.Insert(at, added);
            }
        }

        static string Decode(string v)
        {
            if (v.Length >= 2 && v.StartsWith("\"") && v.EndsWith("\"")) v = v.Substring(1, v.Length - 2);
            return Regex.Replace(v, @"\\(x[0-9a-fA-F]{1,4}|.)", m =>
            {
                var c = m.Groups[1].Value;
                if (c.Length > 1) return ((char)Convert.ToInt32(c.Substring(1), 16)).ToString();
                return c == "n" ? "\n" : c == "t" ? "\t" : c == "r" ? "\r" : c;
            });
        }

        // [General] 裡的一個值（照 UTF-8 解）；沒有檔案或沒有這個鍵回空字串
        public static string Value(string path, string key)
        {
            return File.Exists(path) ? Ini.Read(path, Io.Utf8).Value(key) : "";
        }

        static bool Custom(Ini ini) { return ini.Value(Pre) != "" || Others.Any(k => ini.Value(k) != ""); }

        public static HookResult Hook(string instanceCfg, string globalCfg, string backup = null)
        {
            try
            {
                var ini = Ini.Read(instanceCfg, Raw);
                if (ini.Value(Pre) == Command) return new HookResult { Status = HookStatus.AlreadyHooked };
                // 三個指令共用一個開關，打開它會連玩家設的一起生效或蓋掉
                if (Custom(ini) || (File.Exists(globalCfg) && Custom(Ini.Read(globalCfg, Raw))))
                    return new HookResult { Status = HookStatus.HasCustom };
                var undo = new HookUndo { Override = ini.Text(Override), PreLaunch = ini.Text(Pre) };
                if (backup != null) Io.WriteAtomic(backup, File.ReadAllBytes(instanceCfg));
                ini.Set(Override, Override + "=true");
                ini.Set(Pre, Pre + "=" + Command.Replace(@"\", @"\\"));
                Io.WriteAtomic(instanceCfg, Raw.GetBytes(ini.Join()));
                return new HookResult { Status = HookStatus.Hooked, Undo = undo };
            }
            catch (IOException) { return new HookResult { Status = HookStatus.Failed }; }
            catch (UnauthorizedAccessException) { return new HookResult { Status = HookStatus.Failed }; }
        }

        // undo 是 null（紀錄不見了）就當作原本沒開。玩家改過指令的話一個字都不動
        public static void Unhook(string instanceCfg, HookUndo undo)
        {
            if (!File.Exists(instanceCfg)) return;
            var ini = Ini.Read(instanceCfg, Raw);
            if (ini.Value(Pre) != Command) return;
            ini.Set(Pre, undo == null ? Pre + "=" : undo.PreLaunch);
            // 掛上之後玩家又加了別的指令，開關關掉會讓它失效
            if (Others.All(k => ini.Value(k) == "")) ini.Set(Override, undo == null ? Override + "=false" : undo.Override);
            Io.WriteAtomic(instanceCfg, Raw.GetBytes(ini.Join()));
        }
    }
}
