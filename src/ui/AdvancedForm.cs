using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using T = SpicaUpdater.Text;

namespace SpicaUpdater
{
    class OptionRow
    {
        public string Key, Name, Desc;
        public bool On;
    }

    // 「進階」頁要的資料和回呼。回呼在畫面執行緒呼叫，只做很快的事
    class AdvancedData
    {
        public string GameName;
        public IList<string> Changes = new List<string>();
        public IList<OptionRow> Options = new List<OptionRow>();
        public bool AskFirst, Paused, CanRestore;
        public Action<string, bool> SetOption;
        public Action<bool> SetAskFirst, SetPaused;
        public Func<bool> Restore;      // 回傳有沒有還原成功
        public Func<bool> GameOpen;     // 遊戲開著不能還原
        public Func<string> Report;     // 給管理員的那段文字
    }

    // 這兩件事要離開這一頁，交給呼叫的人做
    enum AdvancedExit { Closed, ChangeGame, Uninstall }

    class AdvancedForm : ScaledForm
    {
        const int W = 520, MaxH = 640, Pad = 32, FewChanges = 6;

        readonly AdvancedData data;
        readonly Panel panel = new Panel { Dock = DockStyle.Fill, AutoScroll = true };
        bool allChanges, confirmRestore, confirmUninstall;
        int confirmAt;
        string restoreNote, copyNote;

        public AdvancedExit Exit { get; private set; }

        // 縮圖用：整頁內容有多高
        public int ContentHeight { get; private set; }

        public AdvancedForm(AdvancedData data, float? forcedScale) : base(forcedScale)
        {
            this.data = data;
            MinimizeBox = false;
            Controls.Add(panel);
            var area = Area();
            Location = new Point(area.X + area.Width / 2, area.Y + area.Height / 2);
            ReadScale();
            Build();
            Center();
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            ActiveControl = null;
        }

        protected override void Rescaled() { Build(); }

        // 按兩次才算數的按鈕：連點兩下不能直接過
        bool Confirmed(ref bool waiting)
        {
            if (waiting) return Environment.TickCount - confirmAt > SystemInformation.DoubleClickTime;
            confirmRestore = confirmUninstall = false;
            waiting = true;
            confirmAt = Environment.TickCount;
            return false;
        }

        // 列寬要扣掉捲軸
        int Inner { get { return P(W - Pad * 2) - SystemInformation.VerticalScrollBarWidth; } }

        TextBlock Block(string text, float points, Color color, int x, ref int y, int width, FontStyle style = FontStyle.Regular)
        {
            var block = Put(panel, new TextBlock(text, Theme.Font(points, S, style), color, width, 20, false), x, y);
            y += block.Height;
            return block;
        }

        TextLink Command(string text, float points, Color color, ref int y, Action click)
        {
            // 連結內部有 4px 的左右留白，往左挪讓字對齊
            var link = Put(panel, new TextLink(text, points, S, color, Inner), P(Pad - 4), y);
            link.Click += (s, e) => { click(); };
            y += link.Height + P(2);
            return link;
        }

        void Heading(string text, ref int y)
        {
            y += P(18);
            Put(panel, new Panel { BackColor = Theme.Pale, Size = new Size(Inner, Math.Max(1, P(1))) }, P(Pad), y);
            y += P(12);
            Block(text, 11, Theme.Blue, P(Pad), ref y, Inner, FontStyle.Bold);
            y += P(8);
        }

        void SwitchRow(string name, string desc, bool on, Action<bool> set, ref int y)
        {
            var toggle = new Switch(name, on, S);
            var width = Inner - toggle.Width - P(16);
            var top = y;
            Block(name, 11, Theme.Ink, P(Pad), ref y, width);
            if (!string.IsNullOrEmpty(desc)) Block(desc, 9, Theme.Gray, P(Pad), ref y, width);
            Put(panel, toggle, P(Pad) + Inner - toggle.Width, top + Math.Max(0, (y - top - toggle.Height) / 2));
            toggle.CheckedChanged += (s, e) => { if (set != null) set(toggle.Checked); };
            y = Math.Max(y, top + toggle.Height) + P(12);
        }

        // 按了之後重畫整頁，捲到原本的位置
        void Rebuild()
        {
            var scroll = -panel.AutoScrollPosition.Y;
            BeginInvoke((Action)(() =>
            {
                Build();
                panel.AutoScrollPosition = new Point(0, scroll);
                ActiveControl = null;
            }));
        }

        void Build()
        {
            panel.SuspendLayout();
            panel.AutoScrollPosition = Point.Empty;
            Empty(panel);
            var y = P(22);
            var crest = new PictureBox { Image = Theme.Crest, SizeMode = PictureBoxSizeMode.Zoom, Size = new Size(P(38), P(38)) };
            Put(panel, crest, P(20), y - P(4));
            var titleY = y;
            Block(T.Advanced, 16, Theme.Blue, P(68), ref titleY, P(200), FontStyle.Bold);
            y += P(30);

            Heading(T.Changes, ref y);
            if (data.Changes.Count == 0) Block(T.NoChanges, 11, Theme.Gray, P(Pad), ref y, Inner);
            var shown = allChanges ? data.Changes.Count : Math.Min(FewChanges, data.Changes.Count);
            foreach (var change in data.Changes.Take(shown)) Block(change, 9, Theme.Ink, P(Pad), ref y, Inner);
            if (shown < data.Changes.Count)
                Command(string.Format(T.MoreChanges, data.Changes.Count - shown), 9, Theme.Gray, ref y, () => { allChanges = true; Rebuild(); });

            if (data.Options.Count > 0)
            {
                Heading(T.Options, ref y);
                foreach (var option in data.Options)
                {
                    var row = option;
                    SwitchRow(row.Name, row.Desc, row.On, on =>
                    {
                        row.On = on;
                        if (data.SetOption != null) data.SetOption(row.Key, on);
                    }, ref y);
                }
                Block(T.OptionsHint, 9, Theme.Gray, P(Pad), ref y, Inner);
            }

            Heading(T.UpdateGroup, ref y);
            SwitchRow(T.AskFirst, null, data.AskFirst, on =>
            {
                data.AskFirst = on;
                if (data.SetAskFirst != null) data.SetAskFirst(on);
            }, ref y);
            SwitchRow(T.Pause, null, data.Paused, on =>
            {
                data.Paused = on;
                if (data.SetPaused != null) data.SetPaused(on);
            }, ref y);
            var restore = Command(confirmRestore ? T.RestoreConfirm : T.Restore, 11, Theme.Blue, ref y, () =>
            {
                if (Confirmed(ref confirmRestore))
                {
                    confirmRestore = false;
                    if (data.GameOpen != null && data.GameOpen())
                    {
                        restoreNote = T.CloseGameFirst;
                        Rebuild();
                        return;
                    }
                    var ok = data.Restore != null && data.Restore();
                    restoreNote = ok ? T.Restored : T.RestoreNo;
                    if (ok) data.CanRestore = false;
                }
                Rebuild();
            });
            restore.Enabled = data.CanRestore;
            if (restoreNote != null) Block(restoreNote, 9, Theme.Gray, P(Pad), ref y, Inner);

            Heading(T.GameGroup, ref y);
            if (data.GameName != null)
            {
                Block(string.Format(T.CurrentGame, data.GameName), 9, Theme.Gray, P(Pad), ref y, Inner);
                y += P(4);
            }
            Command(T.ChangeGame, 11, Theme.Blue, ref y, () => LeaveFor(AdvancedExit.ChangeGame));
            Command(T.AskAdmin, 11, Theme.Blue, ref y, () =>
            {
                if (data.Report != null) copyNote = AppWindow.Copy(data.Report()) ? T.Copied : T.CopyAgain;
                Rebuild();
            });
            if (copyNote != null) Block(copyNote, 9, Theme.Gray, P(Pad), ref y, Inner);

            y += P(28);
            Command(confirmUninstall ? T.UninstallConfirm : T.Uninstall, 9, Theme.Gray, ref y, () =>
            {
                if (Confirmed(ref confirmUninstall)) LeaveFor(AdvancedExit.Uninstall);
                else Rebuild();
            });
            if (confirmUninstall) Block(T.UninstallNote, 9, Theme.Gray, P(Pad), ref y, Inner);
            y += P(16);

            // 撐出底部留白
            Put(panel, new Panel { Size = new Size(1, 1), BackColor = Theme.Back }, 0, y - 1);
            ContentHeight = y;
            var frame = Height - ClientSize.Height;
            ClientSize = new Size(P(W), Math.Min(P(MaxH), Area().Height - frame - P(24)));
            panel.ResumeLayout(true);
        }

        void LeaveFor(AdvancedExit exit)
        {
            Exit = exit;
            Close();
        }
    }
}
