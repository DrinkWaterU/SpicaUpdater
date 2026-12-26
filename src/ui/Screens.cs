using System.Collections.Generic;
using System.Linq;

namespace SpicaUpdater
{
    // 每個畫面長什麼樣。OnClose 是按右上角 X 等於選什麼，絕不能是大按鈕
    static class Screens
    {
        public static Screen Install(string gameName)
        {
            return new Screen
            {
                Title = Text.InstallTitle, Button = Text.Install, Under = Text.InstallSafe,
                Footer = string.Format(Text.InstallTarget, gameName), Link = Text.WrongName, Corner = Text.Advanced
            };
        }

        // 還沒有東西可按時先放著會動的畫面
        public static Screen Loading(string title) { return new Screen { Title = title, Waiting = true }; }

        // 另一個更新器在更新同一個遊戲
        public static Screen WaitOther()
        {
            return new Screen { Title = Text.Updating, Waiting = true, Corner = Text.NotNow, OnClose = Text.NotNow };
        }

        public static Screen Updating(IList<string> notes, int files, bool advanced)
        {
            return new Screen
            {
                Title = Text.Updating, Notes = notes, Progress = true, Total = files, Top = true,
                Link = advanced ? Text.Advanced : null, Corner = Text.NotNow, OnClose = Text.NotNow
            };
        }

        public static Screen AskFirst(IList<string> notes)
        {
            return new Screen { Title = Text.HasUpdate, Notes = notes, Button = Text.Update, Corner = Text.NotNow, OnClose = Text.NotNow };
        }

        public static Screen CloseGame() { return new Screen { Title = Text.CloseGame, Waiting = true, Top = true, OnClose = Text.NotNow }; }

        public static Screen ClosePrism() { return new Screen { Title = Text.ClosePrism, Button = Text.CloseForMe }; }

        public static Screen Network()
        {
            return new Screen { Title = Text.Network, Button = Text.Retry, Corner = Text.PlayAnyway, OnClose = Text.PlayAnyway };
        }

        public static Screen FindGame()
        {
            return new Screen { Title = Text.FindGame, Body = Text.FindGameBody, Waiting = true, Button = Text.AskAdmin };
        }

        // 最近玩的在上面，最多五個
        public static Screen PickGame(IList<GameChoice> games)
        {
            return new Screen
            {
                Title = Text.PickGame, Games = games.OrderByDescending(g => g.LastPlayed).Take(5).ToList(),
                Corner = Text.NoneOfThese, OnClose = Text.NoneOfThese
            };
        }

        public static Screen MissingFile() { return new Screen { Title = Text.Missing, Body = Text.MissingBody, Button = Text.OpenPage }; }

        public static Screen Problem() { return new Screen { Title = Text.Problem, Button = Text.PlayFirst, Corner = Text.AskAdmin }; }

        public static Screen DonePrism() { return new Screen { Title = Text.DonePrism, Button = Text.StartPlay }; }

        // gameName 只有 CurseForge 要給（提示再按哪一個的 Play）
        public static Screen DoneShortcut(string gameName, string shortcut)
        {
            return new Screen
            {
                Title = string.Format(Text.DoneShortcut, shortcut), Button = Text.StartPlay,
                Under = gameName == null ? null : string.Format(Text.PressPlay, gameName)
            };
        }

        public static Screen DoneNoLauncher() { return new Screen { Title = Text.Done, Body = Text.PlayAsUsual }; }

        public static Screen Removed() { return new Screen { Title = Text.Removed, Body = Text.RemovedBody }; }
    }
}
