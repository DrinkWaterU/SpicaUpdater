using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace SpicaUpdater
{
    // 顏色、字型、中文換行
    static class Theme
    {
        public static readonly Color Back = Color.White;
        public static readonly Color Blue = Color.FromArgb(0x1D, 0x3F, 0x72);
        public static readonly Color BlueHover = Color.FromArgb(0x2B, 0x55, 0x93);
        public static readonly Color Gold = Color.FromArgb(0xD9, 0xA4, 0x41);
        public static readonly Color Light = Color.FromArgb(0x8C, 0xC9, 0xF0);
        public static readonly Color Pale = Color.FromArgb(0xE8, 0xF3, 0xFC);
        public static readonly Color Ink = Color.FromArgb(0x1F, 0x29, 0x37);
        public static readonly Color Gray = Color.FromArgb(0x6B, 0x72, 0x80);
        public static readonly Color Off = Color.FromArgb(0xC3, 0xC8, 0xD0);

        static readonly Dictionary<string, Font> fonts = new Dictionary<string, Font>();

        // 用像素指定大小，縮放倍率完全由我們決定（視窗換螢幕時也一樣）
        public static Font Font(float points, float scale, FontStyle style = FontStyle.Regular)
        {
            var key = points + "|" + scale + "|" + (int)style;
            lock (fonts)
            {
                Font f;
                if (!fonts.TryGetValue(key, out f))
                    fonts[key] = f = new Font("Microsoft JhengHei UI", points * 96f / 72f * scale, style, GraphicsUnit.Pixel);
                return f;
            }
        }

        public static int Px(float value, float scale) { return (int)Math.Round(value * scale); }

        // 一般字用 GDI（最清楚）。粗體改用 GDI+：微軟正黑體粗體的「碧」在某些大小會被 GDI 多算一大段空白
        const TextFormatFlags Gdi = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;
        static readonly Graphics measurer = Graphics.FromImage(new Bitmap(1, 1));
        static readonly StringFormat format = new StringFormat(StringFormat.GenericTypographic)
        {
            FormatFlags = StringFormat.GenericTypographic.FormatFlags | StringFormatFlags.MeasureTrailingSpaces | StringFormatFlags.NoWrap
        };

        public static int Width(string s, Font font)
        {
            if (!font.Bold) return TextRenderer.MeasureText(s, font, new Size(int.MaxValue, int.MaxValue), Gdi).Width;
            lock (measurer)
            {
                measurer.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
                return (int)Math.Ceiling(measurer.MeasureString(s, font, PointF.Empty, format).Width);
            }
        }

        public static int LineHeight(Font font) { return (int)Math.Ceiling(font.Size * 1.45f); }

        public static void Draw(Graphics g, string s, Font font, Color color, int x, int y)
        {
            if (!font.Bold) { TextRenderer.DrawText(g, s, font, new Point(x, y), color, Gdi); return; }
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            using (var brush = new SolidBrush(color)) g.DrawString(s, font, brush, x, y, format);
        }

        // 單行放在一塊區域裡：垂直置中，太長用「…」收尾
        public static void Draw(Graphics g, string s, Font font, Color color, Rectangle area, bool center)
        {
            if (!font.Bold)
            {
                TextRenderer.DrawText(g, s, font, area, color, Gdi | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis
                    | (center ? TextFormatFlags.HorizontalCenter : TextFormatFlags.Left));
                return;
            }
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            using (var brush = new SolidBrush(color))
            using (var f = new StringFormat(format))
            {
                f.Alignment = center ? StringAlignment.Center : StringAlignment.Near;
                f.LineAlignment = StringAlignment.Center;
                f.Trimming = StringTrimming.EllipsisCharacter;
                g.DrawString(s, font, brush, area, f);
            }
        }

        // 英數字整個詞不拆開；標點不放行首，左括號不放行尾
        static readonly Regex Token = new Regex(@"[「『（(]*([A-Za-z0-9_.'+\-]+|.)[，。、！？：；」』）),.!?:;…]*", RegexOptions.Singleline);

        public static List<string> Wrap(string text, Font font, int width, int maxLines)
        {
            var lines = new List<string>();
            if (string.IsNullOrEmpty(text)) return lines;
            if (Width(text, font) <= width) { lines.Add(text); return lines; }

            // 剛好能在逗號分成兩行就這樣分，比讓最後兩三個字掉下去好看
            for (int i = text.IndexOf('，'); i >= 0 && i < text.Length - 1 && maxLines > 1; i = text.IndexOf('，', i + 1))
            {
                var a = text.Substring(0, i + 1);
                var b = text.Substring(i + 1);
                if (Width(a, font) <= width && Width(b, font) <= width) { lines.Add(a); lines.Add(b); return lines; }
            }

            var line = "";
            foreach (Match m in Token.Matches(text))
            {
                var word = m.Value;
                if (Width(line + word, font) <= width) { line += word; continue; }
                if (line.Trim().Length > 0) lines.Add(line.TrimEnd());
                line = word.TrimStart();
                // 單一個詞就比整行寬（很長的英文名字）才硬切
                while (line.Length > 1 && Width(line, font) > width)
                {
                    int n = line.Length - 1;
                    while (n > 1 && Width(line.Substring(0, n), font) > width) n--;
                    lines.Add(line.Substring(0, n));
                    line = line.Substring(n);
                }
            }
            if (line.Length > 0) lines.Add(line);

            if (lines.Count <= maxLines) return lines;
            var kept = lines.Take(maxLines).ToList();
            var last = kept[maxLines - 1];
            while (last.Length > 0 && Width(last + "…", font) > width) last = last.Substring(0, last.Length - 1);
            kept[maxLines - 1] = last + "…";
            return kept;
        }

        public static GraphicsPath Round(RectangleF r, float radius)
        {
            var path = new GraphicsPath();
            var d = Math.Max(1, Math.Min(radius * 2, Math.Min(r.Width, r.Height)));
            path.AddArc(r.X, r.Y, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        public static void FillRound(Graphics g, Color color, RectangleF r, float radius)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var path = Round(r, radius))
            using (var brush = new SolidBrush(color))
                g.FillPath(brush, path);
        }

        static Image crest;

        public static Image Crest
        {
            get
            {
                if (crest == null)
                {
                    var stream = typeof(Theme).Assembly.GetManifestResourceStream("crest.png");
                    // 沒內嵌圖示時照樣能用
                    crest = stream == null ? new Bitmap(1, 1) : Image.FromStream(stream);
                }
                return crest;
            }
        }
    }

    // 多行文字：自己換行，高度照實際行數
    class TextBlock : Control
    {
        readonly List<string> lines;
        readonly int lineHeight;
        readonly bool center;

        public TextBlock(string text, Font font, Color color, int width, int maxLines, bool center)
        {
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint, true);
            SetStyle(ControlStyles.Selectable, false);
            Font = font;
            ForeColor = color;
            BackColor = Theme.Back;
            this.center = center;
            lines = Theme.Wrap(text, font, width, maxLines);
            lineHeight = Theme.LineHeight(font);
            Size = new Size(width, lineHeight * lines.Count);
            AccessibleName = text;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(BackColor);
            for (int i = 0; i < lines.Count; i++)
            {
                var x = center ? (Width - Theme.Width(lines[i], Font)) / 2 : 0;
                Theme.Draw(e.Graphics, lines[i], Font, ForeColor, x, i * lineHeight + (lineHeight - Font.Height) / 2);
            }
        }
    }

    // 自己畫的按鈕底子：滑過去要重畫、手形游標
    abstract class FlatButton : Button
    {
        protected bool Hover;

        protected FlatButton()
        {
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint, true);
            Cursor = Cursors.Hand;
            BackColor = Theme.Back;
        }

        protected override void OnMouseEnter(EventArgs e) { Hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { Hover = false; Invalidate(); base.OnMouseLeave(e); }

        // 只有用鍵盤移過來才畫焦點
        protected bool KeyboardFocus { get { return Focused && ShowFocusCues; } }
    }

    // 大按鈕
    class PillButton : FlatButton
    {
        readonly float scale;

        public PillButton(string text, float scale)
        {
            this.scale = scale;
            Text = text;
            Font = Theme.Font(13, scale, FontStyle.Bold);
            Size = new Size(Math.Max(Theme.Px(220, scale), Theme.Width(text, Font) + Theme.Px(56, scale)), Theme.Px(50, scale));
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Theme.Back);
            var fill = !Enabled ? Theme.Off : Hover ? Theme.BlueHover : Theme.Blue;
            var r = new RectangleF(1, 1, Width - 3, Height - 3);
            Theme.FillRound(g, fill, r, Theme.Px(12, scale));
            if (KeyboardFocus)
                using (var path = Theme.Round(r, Theme.Px(12, scale)))
                using (var pen = new Pen(Theme.Gold, Theme.Px(3, scale)))
                    g.DrawPath(pen, path);
            Theme.Draw(g, Text, Font, Color.White, ClientRectangle, true);
        }
    }

    // 文字按鈕：平常像一般文字，滑過去才有底線
    class TextLink : FlatButton
    {
        readonly Color color;
        readonly int pad;

        public TextLink(string text, float points, float scale, Color color, int maxWidth)
        {
            this.color = color;
            pad = Theme.Px(4, scale);
            Text = text;
            Font = Theme.Font(points, scale);
            // 高度留大一點比較好點
            Size = new Size(Math.Min(maxWidth, Theme.Width(text, Font) + pad * 2), Theme.LineHeight(Font) + Theme.Px(10, scale));
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Theme.Back);
            var fore = !Enabled ? Theme.Off : Hover ? Theme.Blue : color;
            var font = Enabled && (Hover || KeyboardFocus) ? Theme.Font(Font.Size * 72f / 96f, 1, FontStyle.Underline) : Font;
            Theme.Draw(g, Text, font, fore, new Rectangle(pad, 0, Width - pad, Height), false);
        }
    }

    // 開關
    class Switch : CheckBox
    {
        readonly float scale;

        public Switch(string name, bool on, float scale)
        {
            this.scale = scale;
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint, true);
            AutoSize = false;
            AccessibleName = name;
            Checked = on;
            Cursor = Cursors.Hand;
            Size = new Size(Theme.Px(46, scale), Theme.Px(26, scale));
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Theme.Back);
            var track = new RectangleF(1, 1, Width - 3, Height - 3);
            Theme.FillRound(g, Checked ? Theme.Blue : Theme.Off, track, track.Height / 2);
            var d = track.Height - Theme.Px(6, scale);
            var x = Checked ? track.Right - d - Theme.Px(3, scale) : track.X + Theme.Px(3, scale);
            using (var brush = new SolidBrush(Color.White)) g.FillEllipse(brush, x, track.Y + Theme.Px(3, scale), d, d);
            if (Focused && ShowFocusCues)
                using (var path = Theme.Round(track, track.Height / 2))
                using (var pen = new Pen(Theme.Gold, Theme.Px(2, scale)))
                    g.DrawPath(pen, path);
        }
    }

    // 挑遊戲的一列：名稱一行，下面是啟動器和上次玩的時間
    class GameRow : FlatButton
    {
        readonly float scale;
        readonly string name, detail;

        public GameRow(GameChoice game, float scale, int width)
        {
            this.scale = scale;
            name = game.Name;
            detail = game.LastPlayed == DateTime.MinValue ? game.Launcher : game.Launcher + "・" + When(game.LastPlayed);
            AccessibleName = name + " " + detail;
            Size = new Size(width, Theme.Px(48, scale));
        }

        static string When(DateTime time)
        {
            var days = (DateTime.Today - time.ToLocalTime().Date).Days;
            return days <= 0 ? SpicaUpdater.Text.Today : days == 1 ? SpicaUpdater.Text.Yesterday : string.Format(SpicaUpdater.Text.DaysAgo, days);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Theme.Back);
            var fill = Hover && Enabled ? Theme.Pale : Theme.Back;
            var r = new RectangleF(1, 1, Width - 3, Height - 3);
            Theme.FillRound(g, fill, r, Theme.Px(10, scale));
            using (var path = Theme.Round(r, Theme.Px(10, scale)))
            using (var pen = new Pen(KeyboardFocus ? Theme.Gold : Hover && Enabled ? Theme.Blue : Theme.Light, Theme.Px(1, scale)))
                g.DrawPath(pen, path);
            var pad = Theme.Px(14, scale);
            var wide = Width - pad * 2;
            Theme.Draw(g, name, Theme.Font(11, scale), Theme.Blue, new Rectangle(pad, Theme.Px(3, scale), wide, Theme.Px(24, scale)), false);
            Theme.Draw(g, detail, Theme.Font(9, scale), Theme.Gray, new Rectangle(pad, Theme.Px(26, scale), wide, Theme.Px(19, scale)), false);
        }
    }

    // 進度條和「2 / 3」。只重畫自己，數字更新時整個視窗不會閃。
    // busy＝不知道要等多久：一小段來回跑，讓人知道程式還活著
    class ProgressStrip : Control
    {
        readonly float scale;
        int done, total;
        double part;

        const int Cycle = 2000; // 來回一次幾毫秒
        readonly Timer timer;
        readonly int started;

        public ProgressStrip(float scale, int width, bool busy = false)
        {
            this.scale = scale;
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint, true);
            SetStyle(ControlStyles.Selectable, false);
            Font = Theme.Font(11, scale);
            Size = new Size(width, busy ? Theme.Px(10, scale) + 1 : Theme.Px(16, scale) + Theme.LineHeight(Font));
            if (!busy) return;
            started = Environment.TickCount - Cycle / 4; // 一出現就在中間，不會像停在開頭的進度條
            timer = new Timer { Interval = 30 };
            timer.Tick += (s, e) => Invalidate();
            timer.Start();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && timer != null) timer.Dispose();
            base.Dispose(disposing);
        }

        public void Set(int done, int total, double part)
        {
            this.done = done;
            this.total = total;
            this.part = part;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Theme.Back);
            var h = Theme.Px(10, scale);
            Theme.FillRound(g, Theme.Pale, new RectangleF(0, 0, Width - 1, h), h / 2f);
            if (timer != null)
            {
                // 兩端放慢，看起來比較平緩
                var at = (1 - Math.Cos(2 * Math.PI * ((uint)(Environment.TickCount - started) % Cycle) / Cycle)) / 2;
                var length = (Width - 1) * 0.3f;
                Theme.FillRound(g, Theme.Blue, new RectangleF((float)at * (Width - 1 - length), 0, length, h), h / 2f);
                return;
            }
            if (total <= 0) return;
            var ratio = Math.Max(0, Math.Min(1, (done + Math.Max(0, Math.Min(1, part))) / total));
            if (ratio > 0) Theme.FillRound(g, Theme.Blue, new RectangleF(0, 0, Math.Max(h, (float)(ratio * (Width - 1))), h), h / 2f);
            Theme.Draw(g, Math.Max(0, Math.Min(done, total)) + " / " + total, Font, Theme.Gray,
                new Rectangle(0, Theme.Px(16, scale), Width, Height - Theme.Px(16, scale)), true);
        }
    }
}
