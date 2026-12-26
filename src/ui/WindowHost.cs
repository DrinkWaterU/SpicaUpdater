using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;

namespace SpicaUpdater
{
    // 更新核心的呼叫轉成畫面。沒有更新時核心不會叫任何一個，視窗就不會建立
    class WindowHost : IUpdateHost
    {
        readonly AppWindow window;
        readonly bool advancedLink;
        Screen updating;
        volatile bool skip, wantsAdvanced;

        // advancedLink：更新視窗角落要不要放「進階」（CurseForge 玩家要）
        public WindowHost(AppWindow window, bool advancedLink)
        {
            this.window = window;
            this.advancedLink = advancedLink;
        }

        public bool SkipRequested { get { return skip; } }

        // 更新中按了「進階」：等更新跑完再開，免得兩邊同時改設定
        public bool WantsAdvanced { get { return wantsAdvanced; } }

        public void Begin(IList<string> notes, int files)
        {
            updating = Screens.Updating(notes, files, advancedLink);
            Resume();
        }

        void Resume()
        {
            if (skip) return;
            if (updating != null) window.Show(updating, Chosen);
            else window.Close();
        }

        void Chosen(string label)
        {
            if (label == Text.NotNow)
            {
                skip = true;
                window.Close();
            }
            else if (label == Text.Advanced)
            {
                wantsAdvanced = true;
                updating.Under = Text.AdvancedLater;
                updating.Link = null;
                window.Show(updating, Chosen);
            }
        }

        public void Progress(int done, int total, double part)
        {
            if (updating != null) window.Progress(updating, done, total, part);
        }

        public bool AskFirst(IList<string> notes)
        {
            var yes = window.Ask(Screens.AskFirst(notes)) == Text.Update;
            window.Close();
            if (!yes) skip = true;
            return yes;
        }

        public void WaitGameClosed(bool waiting)
        {
            if (!waiting) Resume();
            else if (!skip) window.Show(Screens.CloseGame(), Chosen);
        }

        public void WaitOther(bool waiting)
        {
            if (!waiting) Resume();
            else if (!skip) window.Show(Screens.WaitOther(), Chosen);
        }

        public bool RetryNetwork()
        {
            var again = window.Ask(Screens.Network()) == Text.Retry;
            if (again) Resume();
            else window.Close();
            return again;
        }

        // 等到檔案出現回 true；玩家關掉回 false
        public bool ManualFile(ModEntry m, Func<bool> arrived)
        {
            var screen = Screens.MissingFile();
            while (true)
            {
                var pressed = window.Ask(screen, arrived);
                if (pressed == Text.OpenPage)
                {
                    Open(m.Page);
                    screen.Waiting = true;
                    continue;
                }
                Resume();
                return pressed == AppWindow.Arrived;
            }
        }

        static void Open(string url)
        {
            if (url == null) return;
            try { Process.Start(url); }
            catch (Win32Exception) { } // 沒有預設瀏覽器：畫面留著，玩家可以關掉
        }

        public void Problem()
        {
            window.Ask(Screens.Problem());
            window.Close();
        }
    }
}
