using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Windows.Forms;

namespace SpicaUpdater
{
    class WindowUi : IUi
    {
        readonly AppWindow window;

        public WindowUi(AppWindow window) { this.window = window; }

        public string Ask(Screen screen, Func<bool> until = null) { return window.Ask(screen, until); }
        public void Show(Screen screen, Action<string> onChoice = null) { window.Show(screen, onChoice); }
        public void Close() { window.Close(); }
        public AdvancedExit Advanced(AdvancedData data) { return window.Advanced(data); }
        public IUpdateHost Host(bool advancedLink) { return new WindowHost(window, advancedLink); }
    }

    static class Program
    {
        // 參數：沒有＝安裝或進階、install、hook（Prism 開始前）、play（捷徑）、recover、check
        [STAThread]
        static int Main(string[] argv)
        {
            // 舊版換上我之前先試跑一次，看我開不開得起來
            if (argv.Length > 0 && argv[0] == "check") return Config.CheckOk;

            // 任何執行緒出事都安靜結束：跳錯誤視窗會擋住 Prism 開遊戲
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException, false);
            AppDomain.CurrentDomain.UnhandledException += (s, e) => Environment.Exit(0);

            var args = new List<string>(argv);
            var extra = new List<string>();
            var roots = Roots.Real();
            var machine = new Machine();
            string manifest = null;
#if TEST
            var dir = Take(args, "--roots");
            if (dir != null)
            {
                dir = Path.GetFullPath(dir);
                roots = Roots.Under(dir);
                machine.Only = dir;
                extra.AddRange(new[] { "--roots", dir });
            }
            manifest = Take(args, "--manifest");
            if (manifest != null) extra.AddRange(new[] { "--manifest", manifest });
            if (args.Count == 2 && args[0] == "shots")
            {
                Shots.Run(args[1]);
                return 0;
            }
#endif
            var verb = args.Count > 0 ? args[0] : "";
            var relaunched = Environment.GetEnvironmentVariable(SelfUpdate.Marker) != null;
            // 記號只給自己看，之後開的啟動器不能帶著
            Environment.SetEnvironmentVariable(SelfUpdate.Marker, null);

            App app = null;
            var window = new AppWindow(() => app.ReportText());
            try
            {
                app = new App(roots, new WindowUi(window), machine, new Http())
                {
                    Self = Assembly.GetExecutingAssembly().Location,
                    InstanceMcDir = Environment.GetEnvironmentVariable("INST_MC_DIR"),
                    ManifestUrl = manifest, ExtraArgs = extra, Relaunched = relaunched
                };
                app.Run(verb);
            }
            catch (Exception e)
            {
                try
                {
                    if (app != null) app.Crashed(e, verb);
                }
                catch (Exception) { }
            }
            return 0;
        }

#if TEST
        static string Take(List<string> args, string name)
        {
            var at = args.IndexOf(name);
            if (at < 0 || at + 1 >= args.Count) return null;
            var value = args[at + 1];
            args.RemoveRange(at, 2);
            return value;
        }
#endif
    }
}
