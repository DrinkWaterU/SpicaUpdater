using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;

namespace SpicaUpdater
{
    // 找啟動器在哪裡
    static class Launcher
    {
        const string PrismExe = "prismlauncher.exe";

        // 找不到回 null
        public static ProcessStartInfo Find(Roots roots, Game game, string rememberedPrism)
        {
            if (game.Kind == Game.Prism)
            {
                // 可攜版的程式在實例資料夾上兩層
                var up = game.InstanceDir == null ? null : Path.GetDirectoryName(Path.GetDirectoryName(game.InstanceDir));
                var exe = new[]
                {
                    rememberedPrism,
                    up == null ? null : Path.Combine(up, PrismExe),
                    Path.Combine(roots.LocalAppData, "Programs", "PrismLauncher", PrismExe),
                    Path.Combine(roots.ProgramFiles, "PrismLauncher", PrismExe),
                    Path.Combine(roots.ProgramFilesX86, "PrismLauncher", PrismExe)
                }.FirstOrDefault(File.Exists)
                    ?? Links(roots, "Prism").Select(Shortcut.Target)
                        .FirstOrDefault(t => t != null && t.EndsWith(PrismExe, StringComparison.OrdinalIgnoreCase) && File.Exists(t));
                return exe == null ? null : new ProcessStartInfo(exe, "--launch " + App.Quote(game.Id)) { WorkingDirectory = Path.GetDirectoryName(exe) };
            }
            if (game.Kind == Game.Xmcl)
            {
                // XMCL 每次開都會登記 xmcl:// 要用哪支程式打開；它是解壓縮就能用的，開始選單不一定有
                var exe = string.IsNullOrWhiteSpace(roots.XmclCommand) ? null : GameFinder.Split(roots.XmclCommand).FirstOrDefault();
                if (exe != null && exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && File.Exists(exe))
                    return new ProcessStartInfo(exe) { WorkingDirectory = Path.GetDirectoryName(exe) };
            }
            var name = game.Kind == Game.CurseForge ? "CurseForge" : game.Kind == Game.Xmcl ? "X Minecraft Launcher" : null;
            var link = name == null ? null : Links(roots, name).FirstOrDefault();
            return link == null ? null : new ProcessStartInfo(link);
        }

        static IEnumerable<string> Links(Roots roots, string name)
        {
            return new[] { roots.StartMenu, roots.CommonStartMenu }.SelectMany(All)
                .Where(f => Path.GetFileName(f).IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0
                    && Path.GetFileName(f).IndexOf("uninstall", StringComparison.OrdinalIgnoreCase) < 0);
        }

        // 自己走訪：開始選單裡有些資料夾不給看，不能整個放棄
        static IEnumerable<string> All(string dir)
        {
            string[] files, folders;
            try
            {
                if (!Directory.Exists(dir)) return new string[0];
                files = Directory.GetFiles(dir, "*.lnk");
                folders = Directory.GetDirectories(dir);
            }
            catch (IOException) { return new string[0]; }
            catch (UnauthorizedAccessException) { return new string[0]; }
            return files.Concat(folders.SelectMany(All));
        }
    }
}
