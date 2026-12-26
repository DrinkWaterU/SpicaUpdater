using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace SpicaUpdater
{
    // 挑遊戲畫面的一列
    class GameChoice
    {
        public string Name, Launcher, Key; // Launcher 是 "Prism" 或 "CurseForge"
        public DateTime LastPlayed;
    }

    // 一個畫面要顯示的東西
    class Screen
    {
        public IList<GameChoice> Games; // 一列一個，按整列回傳它的 Key
        public string Title;            // 大字
        public string Body;             // 大字下面的小字
        public IList<string> Notes;     // 更新內容
        public string Button;           // 大按鈕
        public string Under;            // 大按鈕下面的小字
        public string Footer;           // 左下角連結上面的小字
        public string Link, Corner;     // 左下、右下的灰色連結
        public string OnClose;          // 按 X 等於選什麼；null 就只是關掉
        public bool Progress, Top;      // 有進度條；一直在最上層、不搶鍵盤
        public bool Waiting;            // 在等別的事：放一條來回跑的等待條
        public int Done, Total;
        public double Part;
    }

    // 唯一的主視窗。自己開一條畫面執行緒，第一次要顯示才建立
    class AppWindow
    {
        public const string Arrived = "arrived";

        readonly Func<string> report;
        MainView view;
        int progressQueued;

        public AppWindow(Func<string> report) { this.report = report; }

        void OnUi(Action action)
        {
            if (view == null) Start();
            if (view.InvokeRequired) view.Invoke(action);
            else action();
        }

        void Start()
        {
            var ready = new ManualResetEvent(false);
            var thread = new Thread(() =>
            {
                Application.EnableVisualStyles();
                view = new MainView(null) { Report = report };
                var handle = view.Handle;
                ready.Set();
                Application.Run();
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.IsBackground = true;
            thread.Start();
            ready.WaitOne();
        }

        // 顯示畫面就回來。onChoice 在畫面執行緒呼叫，只能做很快的事
        public void Show(Screen screen, Action<string> onChoice = null)
        {
            OnUi(() => view.Render(screen, onChoice, false));
        }

        // 等玩家按。回傳按到的字；按 X 回傳 OnClose；until 成立回傳 Arrived
        public string Ask(Screen screen, Func<bool> until = null)
        {
            var done = new ManualResetEvent(false);
            string result = null;
            OnUi(() => view.Render(screen, choice => { result = choice; done.Set(); }, true));
            if (!Wait(done, until)) return Arrived;
            return result;
        }

        bool Wait(ManualResetEvent done, Func<bool> until)
        {
            bool onUi = !view.InvokeRequired;
            var next = Environment.TickCount + 500;
            while (!done.WaitOne(30))
            {
                if (onUi) Application.DoEvents();
                if (until == null || Environment.TickCount - next < 0) continue;
                if (until()) return false;
                next = Environment.TickCount + 500;
            }
            return true;
        }

        // 下載的執行緒叫得很密，排隊中的就不再排
        public void Progress(Screen screen, int done, int total, double part)
        {
            screen.Done = done;
            screen.Total = total;
            screen.Part = part;
            if (view == null || Interlocked.Exchange(ref progressQueued, 1) == 1) return;
            view.BeginInvoke((Action)(() =>
            {
                Interlocked.Exchange(ref progressQueued, 0);
                view.Refresh(screen);
            }));
        }

        public void Close()
        {
            if (view != null) OnUi(() => view.Dismiss());
        }

        // 開「進階」頁，關掉才回來
        public AdvancedExit Advanced(AdvancedData data)
        {
            var done = new ManualResetEvent(false);
            var exit = AdvancedExit.Closed;
            OnUi(() =>
            {
                view.Dismiss();
                var form = new AdvancedForm(data, null);
                form.FormClosed += (s, e) => { exit = form.Exit; done.Set(); form.Dispose(); };
                form.Show();
                form.Activate();
            });
            Wait(done, null);
            return exit;
        }

        public static bool Copy(string text)
        {
            try
            {
                Clipboard.SetDataObject(text, true, 5, 100);
                return true;
            }
            catch (ExternalException) { return false; }
            catch (ArgumentException) { return false; }
        }
    }

    // 兩個視窗共用：固定大小、自己算縮放
    class ScaledForm : Form
    {
        [DllImport("user32.dll")]
        static extern uint GetDpiForWindow(IntPtr window);

        readonly float? forced;
        protected float S = 1;
        static Icon icon;

        public ScaledForm(float? forcedScale)
        {
            forced = forcedScale;
            Text = SpicaUpdater.Text.Caption;
            BackColor = Theme.Back;
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            AutoScaleMode = AutoScaleMode.None;
            StartPosition = FormStartPosition.Manual;
            DoubleBuffered = true;
            if (icon == null) icon = Icon.FromHandle(new Bitmap(Theme.Crest, 32, 32).GetHicon());
            Icon = icon;
        }

        protected int P(float value) { return Theme.Px(value, S); }

        // 先放到目標螢幕上，才問得到那個螢幕的縮放
        protected void ReadScale()
        {
            if (forced != null) { S = forced.Value; return; }
            try { S = GetDpiForWindow(Handle) / 96f; }
            catch (EntryPointNotFoundException)
            {
                using (var g = CreateGraphics()) S = g.DpiX / 96f;
            }
        }

        protected static Rectangle Area() { return System.Windows.Forms.Screen.FromPoint(Cursor.Position).WorkingArea; }

        protected void Center()
        {
            var area = Area();
            Location = new Point(area.X + (area.Width - Width) / 2, area.Y + Math.Max(0, (area.Height - Height) / 2));
        }

        protected virtual void Rescaled() { }

        [StructLayout(LayoutKind.Sequential)]
        struct Rect { public int Left, Top, Right, Bottom; }

        protected override void WndProc(ref Message m)
        {
            const int DpiChanged = 0x02E0;
            if (m.Msg == DpiChanged && forced == null)
            {
                S = (m.WParam.ToInt32() & 0xFFFF) / 96f;
                var r = (Rect)Marshal.PtrToStructure(m.LParam, typeof(Rect));
                Location = new Point(r.Left, r.Top);
                Rescaled();
                return;
            }
            base.WndProc(ref m);
        }

        protected T Put<T>(Control parent, T control, int x, int y) where T : Control
        {
            control.Location = new Point(x, y);
            parent.Controls.Add(control);
            return control;
        }

        protected static void Empty(Control parent)
        {
            var old = parent.Controls.Cast<Control>().ToList();
            parent.Controls.Clear();
            old.ForEach(c => c.Dispose());
        }
    }

    class MainView : ScaledForm
    {
        const int W = 520, H = 432, Pad = 32;

        [DllImport("user32.dll")]
        static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int cx, int cy, uint flags);

        public Func<string> Report;

        Screen screen;
        Action<string> choice;
        bool once, quiet;
        string copyNote;
        ProgressStrip strip;

        public MainView(float? forcedScale) : base(forcedScale) { }

        protected override bool ShowWithoutActivation { get { return quiet; } }

        public void Render(Screen next, Action<string> onChoice, bool waiting)
        {
            // 同一個畫面再等一次（例如開了網頁以後）不重新拉到最前面，免得蓋住瀏覽器
            bool again = next == screen && Visible;
            screen = next;
            choice = onChoice;
            once = waiting;
            copyNote = null;
            quiet = next.Top;
            bool appearing = !Visible;
            if (appearing)
            {
                var area = Area();
                Location = new Point(area.X + area.Width / 2, area.Y + area.Height / 2);
                ReadScale();
            }
            Build();
            if (again) return;
            if (appearing) Center();
            if (!quiet && WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            if (appearing)
            {
                base.Show();
                ActiveControl = null; // 不預選任何按鈕，免得打字打到一半的 Enter 變成同意
            }
            // 最上層：更新中一直維持；其他畫面只拉到前面一次
            const uint NoMoveNoSizeNoActivate = 0x13;
            SetWindowPos(Handle, (IntPtr)(-1), 0, 0, 0, 0, NoMoveNoSizeNoActivate);
            if (!quiet)
            {
                SetWindowPos(Handle, (IntPtr)(-2), 0, 0, 0, 0, NoMoveNoSizeNoActivate);
                if (appearing) Activate();
            }
        }

        public void Refresh(Screen updated)
        {
            if (updated == screen && strip != null) strip.Set(updated.Done, updated.Total, updated.Part);
        }

        public void Dismiss()
        {
            choice = null;
            Hide();
        }

        protected override void Rescaled()
        {
            if (screen != null) Build();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            // 工作管理員之類的也會關視窗，不算按 X 的話程式會永遠等下去，Prism 就不開遊戲
            if (e.CloseReason == CloseReason.WindowsShutDown) { base.OnFormClosing(e); return; }
            e.Cancel = true;
            var pressed = choice;
            Dismiss();
            if (pressed != null) pressed(screen.OnClose);
        }

        void Press(string label)
        {
            if (label == SpicaUpdater.Text.AskAdmin && Report != null)
            {
                copyNote = AppWindow.Copy(Report()) ? SpicaUpdater.Text.Copied : SpicaUpdater.Text.CopyAgain;
                Build();
                return;
            }
            var pressed = choice;
            if (once)
            {
                choice = null;
                foreach (Control c in Controls)
                    if (c is Button) c.Enabled = false; // 讓人看得出有按到
            }
            if (pressed != null) pressed(label);
        }

        T Clickable<T>(T button, int x, int y) where T : Button
        {
            var label = button.Text;
            button.Click += (s, e) => Press(label);
            return Put(this, button, x, y);
        }

        // 整列都能按
        void BuildGames(TextBlock title, int left, int width, int top, int bottom)
        {
            var rows = screen.Games.Select(g => new GameRow(g, S, width)).ToList();
            var gap = P(6);
            var height = title.Height + P(14) + rows.Sum(r => r.Height + gap) - gap;
            var y = Math.Max(top, top + (bottom - top - height) / 2 - P(8));
            Put(this, title, left, y);
            y = title.Bottom + P(14);
            for (int i = 0; i < rows.Count; i++)
            {
                var key = screen.Games[i].Key;
                rows[i].Click += (s, e) => Press(key);
                y = Put(this, rows[i], left, y).Bottom + gap;
            }
        }

        void Build()
        {
            SuspendLayout();
            Empty(this);
            strip = null;
            ClientSize = new Size(P(W), P(H));
            var s = screen;
            int width = P(W - Pad * 2), left = P(Pad);

            var small = Theme.Font(9, S);
            var linkHeight = Theme.LineHeight(small) + P(10);
            var linkTop = ClientSize.Height - P(14) - linkHeight;
            var bottom = ClientSize.Height - P(20);
            var cornerWidth = 0;
            if (s.Corner != null)
            {
                var corner = new TextLink(s.Corner, 9, S, Theme.Gray, width);
                cornerWidth = corner.Width;
                Clickable(corner, ClientSize.Width - P(20) - corner.Width, linkTop);
                bottom = linkTop;
            }
            if (s.Link != null)
            {
                Clickable(new TextLink(s.Link, 9, S, Theme.Gray, width - cornerWidth), P(20), linkTop);
                bottom = linkTop;
            }
            if (s.Footer != null)
            {
                var footer = new TextBlock(s.Footer, small, Theme.Gray, ClientSize.Width - P(48), 2, false);
                bottom -= footer.Height + P(2);
                Put(this, footer, P(24), bottom);
            }

            var top = P(64);
            var title = new TextBlock(s.Title, Theme.Font(16, S, FontStyle.Bold), Theme.Blue, width, 3, true);
            var body = s.Body == null ? null : new TextBlock(s.Body, Theme.Font(11, S), Theme.Ink, width, 4, true);
            var button = s.Button == null ? null : new PillButton(s.Button, S);
            var underText = copyNote ?? s.Under;
            var under = underText == null ? null : new TextBlock(underText, Theme.Font(11, S), Theme.Gray, width, 3, true);

            if (s.Games != null) BuildGames(title, left, width, top, bottom);
            else if (s.Notes != null || s.Progress)
            {
                // 更新內容：從上往下排，按鈕或進度條固定在下面
                Put(this, title, left, top);
                var y = title.Bottom + P(14);
                int end;
                if (s.Progress)
                {
                    strip = new ProgressStrip(S, width - P(16));
                    strip.Set(s.Done, s.Total, s.Part);
                    end = bottom - strip.Height - P(4);
                    Put(this, strip, left + P(8), end);
                    if (under != null) end -= under.Height + P(2);
                    if (under != null) Put(this, under, left, end);
                }
                else
                {
                    end = bottom - P(8);
                    if (under != null) end -= under.Height;
                    if (under != null) Put(this, under, left, end);
                    if (button != null)
                    {
                        end -= button.Height + P(2);
                        Clickable(button, (ClientSize.Width - button.Width) / 2, end);
                    }
                }
                BuildNotes(s.Notes, left, y, width, end - P(8) - y);
            }
            else
            {
                // 其他畫面：整組上下置中
                var wait = s.Waiting ? new ProgressStrip(S, width - P(16), true) : null;
                var height = title.Height;
                if (body != null) height += P(12) + body.Height;
                if (wait != null) height += P(24) + wait.Height;
                if (button != null) height += P(28) + button.Height;
                if (under != null) height += P(14) + under.Height;
                var y = Math.Max(top, top + (bottom - top - height) / 2 - P(8));
                Put(this, title, left, y);
                y = title.Bottom;
                if (body != null) y = Put(this, body, left, y + P(12)).Bottom;
                if (wait != null) y = Put(this, wait, left + P(8), y + P(24)).Bottom;
                if (button != null) y = Clickable(button, (ClientSize.Width - button.Width) / 2, y + P(28)).Bottom;
                if (under != null) Put(this, under, left, y + P(14));
            }
            ResumeLayout(false);
            ActiveControl = null;
            Invalidate();
        }

        // 放不下時每條先保住一行，剩下的行數從第一條開始分
        void BuildNotes(IList<string> notes, int x, int y, int width, int height)
        {
            if (notes == null || notes.Count == 0) return;
            var font = Theme.Font(11, S);
            var line = Theme.LineHeight(font);
            var indent = P(20);
            var gap = P(4);
            var budget = Math.Max(1, height / line);
            var shown = notes.Take(budget).ToList();
            var wanted = shown.Select(n => Theme.Wrap(n, font, width - indent, 3).Count).ToList();
            var given = shown.Select(n => 1).ToList();
            var spare = budget - shown.Count;
            for (int round = 2; round <= 3; round++)
                for (int i = 0; i < shown.Count && spare > 0; i++)
                    if (wanted[i] >= round) { given[i]++; spare--; }

            // 有空位就讓條目之間鬆一點、整組往中間靠
            var used = Enumerable.Range(0, shown.Count).Sum(i => Math.Min(given[i], wanted[i])) * line;
            if (used + gap * (shown.Count - 1) > height) gap = 0;
            y += Math.Max(0, (height - used - gap * (shown.Count - 1)) / 3);

            for (int i = 0; i < shown.Count; i++)
            {
                var text = shown[i];
                if (i == shown.Count - 1 && notes.Count > shown.Count) text += "…";
                Put(this, new TextBlock("・", Theme.Font(11, S, FontStyle.Bold), Theme.Gold, indent, 1, false), x, y);
                var block = Put(this, new TextBlock(text, font, Theme.Ink, width - indent, given[i], false), x + indent, y);
                y = block.Bottom + gap;
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            e.Graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
            e.Graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
            e.Graphics.DrawImage(Theme.Crest, new Rectangle(P(20), P(18), P(38), P(38)));
        }
    }
}
