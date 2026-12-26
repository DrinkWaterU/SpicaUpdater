using System;
using System.IO;

namespace SpicaUpdater
{
    static class GameWatch
    {
        // 遊戲開著時一直占著 latest.log，要求獨占開不起來就是開著
        public static bool IsRunning(GamePaths g)
        {
            var log = Path.Combine(g.Root, "logs", "latest.log");
            if (!File.Exists(log)) return false;
            try
            {
                using (new FileStream(log, FileMode.Open, FileAccess.Read, FileShare.None)) return false;
            }
            catch (FileNotFoundException) { return false; }
            catch (IOException) { return true; }
            catch (UnauthorizedAccessException) { return false; }
        }
    }
}
