using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Management;
using System.Runtime.InteropServices;

namespace SpicaUpdater
{
    // 跟別的行程打交道的部分
    interface IMachine
    {
        IList<string> JavaCommandLines();
        IList<string> RunningPrism();   // 每個行程一筆 exe 位置，讀不到的是空字串
        void ClosePrism();
        bool GameRunning(GamePaths game);
        bool Start(ProcessStartInfo info);
        void Wait(ProcessStartInfo info); // 開起來並等它結束
        bool Works(string exe);           // 新版更新器開得起來
        void DeleteLater(string dir);     // 自己結束後刪掉更新器的資料夾
    }

    class Machine : IMachine
    {
        // 測試版換掉位置時只認得那底下的行程，免得動到真的 Prism
        public string Only;
        public string PrismName = "prismlauncher";

        bool Mine(string text)
        {
            return Only == null || text.Replace('/', '\\').IndexOf(Only.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        public IList<string> JavaCommandLines()
        {
            var list = new List<string>();
            try
            {
                using (var search = new ManagementObjectSearcher("SELECT CommandLine FROM Win32_Process WHERE Name='javaw.exe' OR Name='java.exe'"))
                using (var found = search.Get())
                    foreach (var process in found)
                        using (process)
                        {
                            var line = process["CommandLine"] as string ?? ""; // 用系統管理員身分開的讀不到
                            if (Mine(line)) list.Add(line);
                        }
            }
            catch (ManagementException) { }
            catch (COMException) { }
            catch (UnauthorizedAccessException) { }
            return list;
        }

        void EachPrism(Action<Process, string> act)
        {
            foreach (var p in Process.GetProcessesByName(PrismName))
                using (p)
                {
                    var path = "";
                    try { path = p.MainModule.FileName; }
                    catch (Win32Exception) { } // 用管理員身分開的
                    catch (InvalidOperationException) { continue; } // 剛好結束了
                    if (Mine(path)) act(p, path);
                }
        }

        public IList<string> RunningPrism()
        {
            var list = new List<string>();
            EachPrism((p, path) => list.Add(path));
            return list;
        }

        // 只送正常關閉，不強制
        public void ClosePrism()
        {
            EachPrism((p, path) =>
            {
                try { p.CloseMainWindow(); }
                catch (InvalidOperationException) { }
            });
        }

        public bool GameRunning(GamePaths game) { return GameWatch.IsRunning(game); }

        public bool Start(ProcessStartInfo info)
        {
            if (!Mine(info.FileName)) return false;
            try
            {
                using (Process.Start(info)) return true;
            }
            catch (Win32Exception) { return false; }
            catch (FileNotFoundException) { return false; }
        }

        public void Wait(ProcessStartInfo info)
        {
            if (!Mine(info.FileName)) return;
            try
            {
                using (var p = Process.Start(info)) p.WaitForExit();
            }
            catch (Win32Exception) { } // 被防毒擋下之類的，當作沒更新
            catch (FileNotFoundException) { }
        }

        // 新版一開就當掉、被防毒擋下的話，換上去以後就再也沒有人能更新它
        public bool Works(string exe)
        {
            if (!Mine(exe)) return false;
            try
            {
                using (var p = Process.Start(new ProcessStartInfo(exe, "check") { UseShellExecute = false, CreateNoWindow = true }))
                {
                    if (p.WaitForExit(5000)) return p.ExitCode == Config.CheckOk;
                    try { p.Kill(); }
                    catch (InvalidOperationException) { }
                    p.WaitForExit(1000);
                    return false;
                }
            }
            catch (Win32Exception) { return false; }
            catch (FileNotFoundException) { return false; }
        }

        public void DeleteLater(string dir)
        {
            // 指令裡只出現固定的名字，路徑靠工作目錄帶，不怕名稱裡的特殊字元
            if (Path.GetFileName(dir) != Roots.HomeName) throw new InvalidOperationException("不是更新器的資料夾：" + dir);
            var system = Environment.SystemDirectory;
            // 拿 ping 當等待：有些電腦擋 ping 自己，不設逾時會每次卡四秒
            var wait = "\"" + Path.Combine(system, "ping.exe") + "\" -n 3 -w 500 127.0.0.1 >nul";
            var remove = "rmdir /s /q " + Roots.HomeName + " 2>nul";
            using (Process.Start(new ProcessStartInfo(Path.Combine(system, "cmd.exe"), "/d /c \"" + wait + " & " + remove + " & " + wait + " & " + remove + "\"")
            {
                WorkingDirectory = Path.GetDirectoryName(dir), UseShellExecute = false, CreateNoWindow = true
            })) { }
        }
    }
}
