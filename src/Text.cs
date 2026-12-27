namespace SpicaUpdater
{
    // 給玩家看的字全部放這裡。「進階」以外的畫面不用「實例」「資料夾」「選裝」「移走」「失敗」
    static class Text
    {
        public const string Caption = "斯碧卡更新器";
        public const string Advanced = "進階";
        public const string AskAdmin = "問管理員";
        public const string Copied = "已複製，到 Discord 貼上就好";
        public const string CopyAgain = "沒複製到，再按一次";

        // 第一次安裝
        public const string InstallTitle = "裝好以後，開遊戲會自動更新。";
        public const string Install = "安　裝";
        public const string InstallSafe = "你自己裝的模組和存檔都不會動";
        public const string InstallTarget = "裝到你上次玩的那個遊戲：{0}";
        public const string WrongName = "名字不對按這裡";

        // 挑遊戲
        public const string PickGame = "你平常玩的是哪一個？";
        public const string NoneOfThese = "都不是";
        public const string Today = "今天";
        public const string Yesterday = "昨天";
        public const string DaysAgo = "{0} 天前";

        // 更新中
        public const string Updating = "斯碧卡更新中，不用按，會自己好";
        public const string NotNow = "這次先不要";
        public const string AdvancedLater = "更新完就打開進階";
        public const string HasUpdate = "有新的更新";
        public const string Update = "更新";

        // 出狀況
        public const string CloseGame = "請離開 Minecraft，關好會自動繼續。";
        public const string ClosePrism = "請先關掉 Prism Launcher。";
        public const string CloseForMe = "幫我關掉";
        public const string Network = "網路好像不太順。";
        public const string Retry = "再試一次";
        public const string PlayAnyway = "先玩，可能進不了伺服器";
        public const string FindGame = "請打開遊戲，然後放著";
        public const string FindGameBody = "看到 Minecraft 標題畫面後等一下，我會自己找到";
        public const string Missing = "還差一個檔案。";
        public const string MissingBody = "按下面，等網頁自己下載完，其他都不用按，這裡會自動繼續。";
        public const string OpenPage = "開啟網頁";
        public const string Problem = "遊戲可以照常玩，只是這次沒更新到。";
        public const string PlayFirst = "先玩";

        // 裝好、移除
        public const string DonePrism = "好了！以後照平常開遊戲就會自動更新。";
        public const string DoneShortcut = "好了！以後要玩，先點桌面的『{0}』。";
        public const string Done = "好了！";
        public const string PlayAsUsual = "照平常開遊戲";
        public const string StartPlay = "開始玩";
        public const string PressPlay = "再按 {0} 的 Play";       // CurseForge
        public const string PressLaunch = "再按 {0} 的「啟動」"; // XMCL
        public const string Removed = "已經移除";
        public const string RemovedBody = "你的模組和備份都還在";

        // 桌面捷徑的名字
        public const string ShortcutPrism = "斯碧卡更新";
        public const string ShortcutCurseForge = "斯碧卡";
        public const string ShortcutTaken = "斯碧卡（自動更新）"; // 桌面已經有別的「斯碧卡」時用

        // 進階頁
        public const string Changes = "這次換了哪些檔";
        public const string NoChanges = "這次沒有換任何檔";
        public const string MoreChanges = "還有 {0} 個，按這裡全部列出來";
        public const string Options = "選裝項目";
        public const string OptionsHint = "改了以後，下次更新時生效";
        public const string PackName = "SPICA 材質包";
        public const string UpdateGroup = "更新";
        public const string AskFirst = "更新前先問我";
        public const string Pause = "暫停自動更新";
        public const string ChangeIn = "＋ {0}";
        public const string ChangeOut = "－ {0}";
        public const string CloseGameFirst = "請先離開 Minecraft，再按一次";
        public const string Restore = "還原上次更新";
        public const string RestoreConfirm = "再按一次，確定還原";
        public const string Restored = "已經還原，下一版出來才會再更新";
        public const string RestoreNo = "這次沒辦法還原，請問管理員";
        public const string GameGroup = "遊戲";
        public const string CurrentGame = "現在是：{0}";
        public const string ChangeGame = "換一個遊戲";
        public const string Uninstall = "完全移除";
        public const string UninstallConfirm = "再按一次，確定完全移除";
        public const string UninstallNote = "模組和備份會留著";
    }
}
