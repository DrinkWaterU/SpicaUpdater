using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace SpicaUpdater.Tests
{
    // 真的跑編出來的測試版 exe。一律帶 --roots，碰不到這台電腦上的東西
    static class ExeTests
    {
        delegate bool Visit(IntPtr window, IntPtr data);

        [DllImport("user32.dll")] static extern bool EnumWindows(Visit visit, IntPtr data);
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr window, out int pid);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr window);

        static string Out(string name) { return Path.Combine(Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location), name); }

        // 回傳結束代碼；期間只要出現過看得到的視窗就算失敗
        static int Run(string args, string gameDir, string what)
        {
            var info = new ProcessStartInfo(Out("SpicaUpdater-test.exe"), args) { UseShellExecute = false };
            info.EnvironmentVariables["INST_MC_DIR"] = gameDir ?? "";
            info.EnvironmentVariables.Remove(SelfUpdate.Marker);
            var watch = Stopwatch.StartNew();
            using (var p = Process.Start(info))
            {
                bool window = false;
                int id = p.Id;
                Visit look = (w, d) =>
                {
                    int pid;
                    GetWindowThreadProcessId(w, out pid);
                    if (pid == id && IsWindowVisible(w)) window = true;
                    return true;
                };
                while (!p.WaitForExit(15))
                {
                    EnumWindows(look, IntPtr.Zero);
                    if (window || watch.ElapsedMilliseconds > 15000)
                    {
                        p.Kill();
                        throw new Exception(what + (window ? "：跳出視窗" : "：沒有結束"));
                    }
                }
                return p.ExitCode;
            }
        }

        [Test]
        static void hook和recover_什麼情況都回0沒視窗()
        {
            using (var pc = new Pc())
            {
                var dir = pc.Prism("斯碧卡 中文 空格");
                var root = Path.Combine(dir, "minecraft");
                var roots = Path.GetDirectoryName(pc.Roots.UserProfile);
                Check.True(roots.Contains("王小明") && root.Contains(" "), "路徑有中文和空格");
                // 模組已經是最新的
                foreach (var name in new[] { "alpha-1.jar" }) File.Delete(Path.Combine(root, "mods", name));
                Make.Put(Path.Combine(root, "mods"), "alpha-2.jar", Pc.New);
                new Settings { GameRoot = root, Kind = Game.Prism }.Save(pc.Roots.Home);
                var common = " --roots \"" + roots + "\" --manifest " + pc.Server.Url("manifest.json");

                Check.Eq(0, Run("hook" + common, root, "正常"), "正常");
                Check.Eq(1, pc.Server.Hits("manifest.json"), "有抓清單");
                Check.True(pc.Settings.LastResult.Contains("沒有要更新的"), pc.Settings.LastResult);
                Check.Eq(0, Run("hook" + common, null, "沒有環境變數"), "沒有環境變數");
                Check.Eq(2, pc.Server.Hits("manifest.json"), "用設定裡的");
                Check.Eq(0, Run("recover" + common, root, "recover"), "recover");

                Check.Eq(0, Run("hook --roots \"" + roots + "\" --manifest http://127.0.0.1:1/x.json", root, "連不上"), "連不上");
                Check.True(pc.Settings.LastResult.Contains("連不上"), pc.Settings.LastResult);
                pc.Server.Serve("manifest.json", Encoding.UTF8.GetBytes("壞"));
                var file = Path.Combine(pc.Roots.Home, "settings.json");
                File.WriteAllText(file, "{壞掉");
                Check.Eq(0, Run("hook" + common, root, "設定壞掉"), "設定壞掉");
                Check.Eq(0, Run("recover" + common, null, "設定壞掉 recover"), "設定壞掉 recover");
                Check.Eq(2, pc.Server.Hits("manifest.json"), "沒連");
                File.Delete(file);
                Check.Eq(0, Run("hook" + common, Path.Combine(root, "沒有"), "什麼都沒有"), "什麼都沒有");
            }
        }

        [Test]
        static void 新版更新器先試跑()
        {
            var dir = Sandbox.Dir();
            foreach (var name in new[] { "SpicaUpdater.exe", "SpicaUpdater-test.exe" })
                Check.True(new Machine().Works(Make.Put(dir, name + ".new", File.ReadAllBytes(Out(name)))), name);
            Check.True(!new Machine().Works(Make.Put(dir, "壞的.new", new byte[] { 77, 90, 1 })), "開不起來");
            Check.True(!new Machine().Works(Path.Combine(dir, "沒有.new")), "不在");
            Check.True(!new Machine().Works(Path.Combine(Environment.SystemDirectory, "whoami.exe")), "別的程式");
        }

        [Test]
        static void 正式版不認得測試參數()
        {
            var release = File.ReadAllBytes(Out("SpicaUpdater.exe"));
            var text = Encoding.Unicode.GetString(release) + Encoding.Unicode.GetString(release, 1, release.Length - 1);
            Check.True(!text.Contains("--roots") && !text.Contains("--manifest") && !text.Contains("shots"), "沒有編進去");
            Check.True(text.Contains("recover"), "找法是對的");
        }
    }
}
