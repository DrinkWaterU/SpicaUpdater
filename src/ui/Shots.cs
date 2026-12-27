#if TEST
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Threading;
using System.Windows.Forms;

namespace SpicaUpdater
{
    // 測試版才有：用假資料把每個畫面存成圖，不用真的跑更新就能檢查版面
    static class Shots
    {
        const string LongName = "斯碧卡學院第十一屆新生專用整合包我自己又加了很多模組的那一個";

        static List<string> ShortNotes() { return new List<string> { "離開影片畫框時，遊戲不會再當掉" }; }

        static List<string> LongNotes()
        {
            return new List<string>
            {
                "離開影片畫框時遊戲不會再當掉了，而且畫框的聲音在走遠以後也會跟著慢慢變小聲喔",
                "新增載具顯示修正，開車的時候儀表板和後照鏡不會再閃爍，建議大家都要一起打開它",
                "材質包換成第十九版，裝備欄的圖示重新畫過，字也放大了一點，看起來應該清楚很多",
                "移除了會跟伺服器打架的舊模組，如果你自己放回去，進伺服器的時候可能會被踢出來",
                "BridgingMod 更新到最新版本，搭路的時候準心提示比較不會擋到畫面中間的東西了"
            };
        }

        public static void Run(string outDir)
        {
            Exception error = null;
            var thread = new Thread(() =>
            {
                try
                {
                    Application.EnableVisualStyles();
                    Directory.CreateDirectory(outDir);
                    foreach (var scale in new[] { 1f, 1.5f }) All(outDir, scale);
                }
                catch (Exception e) { error = e; }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();
            if (error != null) throw new InvalidOperationException("存圖時出錯", error);
        }

        static void All(string dir, float scale)
        {
            Action<string, Screen> shot = (name, screen) => Main(dir, name, scale, screen, false);

            shot("01-install", Screens.Install("Aden"));
            shot("02-install-longname", Screens.Install(LongName));
            shot("00-loading", Screens.Loading(Text.Caption));
            shot("00b-loading-updating", Screens.WaitOther());
            shot("03-updating", Progress(Screens.Updating(ShortNotes(), 3, false), 2));
            shot("04-updating-long", Progress(Screens.Updating(LongNotes(), 128, true), 47));
            var later = Progress(Screens.Updating(LongNotes(), 3, false), 1);
            later.Under = Text.AdvancedLater;
            shot("05-updating-advanced-later", later);
            shot("06-ask-first", Screens.AskFirst(ShortNotes()));
            shot("07-ask-first-long", Screens.AskFirst(LongNotes()));
            shot("08-close-minecraft", Screens.CloseGame());
            shot("09-close-prism", Screens.ClosePrism());
            shot("10-network", Screens.Network());
            shot("11-find-game", Screens.FindGame());
            shot("11b-pick-2", Screens.PickGame(Games(2)));
            shot("11c-pick-5", Screens.PickGame(Games(5)));
            Main(dir, "12-find-game-copied", scale, Screens.FindGame(), true);
            shot("13-missing-file", Screens.MissingFile());
            var opened = Screens.MissingFile();
            opened.Waiting = true;
            shot("13b-missing-file-waiting", opened);
            shot("14-problem", Screens.Problem());
            Main(dir, "15-problem-copied", scale, Screens.Problem(), true);
            shot("16-done-prism", Screens.DonePrism());
            shot("17-done-curseforge", Screens.DoneShortcut(string.Format(Text.PressPlay, "Aden"), Text.ShortcutCurseForge));
            shot("18-done-curseforge-longname", Screens.DoneShortcut(string.Format(Text.PressPlay, LongName), Text.ShortcutTaken));
            shot("19-done-no-launcher", Screens.DoneNoLauncher());
            shot("20-removed", Screens.Removed());

            Advanced(dir, "21-advanced", scale, Data("Aden", 3), false);
            Advanced(dir, "22-advanced-long", scale, Data(LongName, 12), true);
        }

        static List<GameChoice> Games(int count)
        {
            var names = new[] { "Aden", LongName, "Spica 1.20.1", "斯碧卡（舊的）", "新的遊戲" };
            var list = new List<GameChoice>();
            for (int i = 0; i < count; i++)
                list.Add(new GameChoice
                {
                    Name = names[i], Launcher = i % 2 == 0 ? "Prism" : "CurseForge", Key = "k" + i,
                    LastPlayed = DateTime.Now.AddDays(-new[] { 0, 1, 3, 12, 45 }[i])
                });
            return list;
        }

        static Screen Progress(Screen s, int done)
        {
            s.Done = done;
            s.Part = 0.4;
            return s;
        }

        static AdvancedData Data(string game, int changes)
        {
            var d = new AdvancedData { GameName = game, CanRestore = true, AskFirst = true };
            for (int i = 1; i <= changes; i++) d.Changes.Add("watermedia-youtube-plugin-forge-1.20.1-" + i + ".0.jar");
            d.Options.Add(new OptionRow { Key = State.PackKey, Name = Text.PackName, Desc = "學院的材質包。電腦記憶體少的話先不要開。", On = true });
            d.Options.Add(new OptionRow { Key = "media", Name = "影片畫框", Desc = "畫框裡可以播 YouTube、Bilibili、Twitch。", On = true });
            d.Options.Add(new OptionRow { Key = "outfit", Name = "裝備外觀", Desc = "身上的裝備畫出造型，要搭配 SPICA 材質包才看得到。" });
            d.Options.Add(new OptionRow { Key = "bridging", Name = "BridgingMod", Desc = "搭路時比較好放方塊。" });
            return d;
        }

        static void Main(string dir, string name, float scale, Screen screen, bool copied)
        {
            using (var view = new MainView(scale))
            {
                // 假的回報；存圖不能動到剪貼簿，所以直接畫「已複製」
                view.ShowInTaskbar = false;
                view.Render(screen, null, false);
                view.Location = new Point(-20000, -20000);
                if (copied)
                {
                    screen.Under = Text.Copied;
                    view.Render(screen, null, false);
                }
                Application.DoEvents();
                Save(view, Path.Combine(dir, name + "@" + (int)(scale * 100) + ".png"));
            }
        }

        // 整頁存下來（比螢幕高的部分也要看得到）
        static void Advanced(string dir, string name, float scale, AdvancedData data, bool scrolled)
        {
            using (var form = new AdvancedForm(data, scale))
            {
                form.ShowInTaskbar = false;
                form.Show();
                form.Location = new Point(-20000, -20000);
                Application.DoEvents();
                var panel = (Panel)form.Controls[0];
                var tag = "@" + (int)(scale * 100) + ".png";
                var page = form.ClientSize.Height;
                Save(form, Path.Combine(dir, name + tag));
                if (form.ContentHeight <= page) return;
                panel.AutoScrollPosition = new Point(0, form.ContentHeight);
                Application.DoEvents();
                Save(form, Path.Combine(dir, name + "-bottom" + tag));
            }
        }

        // 只留視窗裡面，不要標題列
        static void Save(Form form, string path)
        {
            using (var whole = new Bitmap(form.Width, form.Height))
            {
                form.DrawToBitmap(whole, new Rectangle(Point.Empty, form.Size));
                var client = form.PointToScreen(Point.Empty);
                var area = new Rectangle(client.X - form.Left, client.Y - form.Top, form.ClientSize.Width, form.ClientSize.Height);
                using (var cut = whole.Clone(area, whole.PixelFormat))
                    cut.Save(path, ImageFormat.Png);
            }
        }
    }
}
#endif
