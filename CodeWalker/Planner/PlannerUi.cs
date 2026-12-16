using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace CodeWalker.Planner
{
    /// <summary>Colours and fonts shared by all planner controls. One accent, graphite greys, nothing else.</summary>
    public static class Theme
    {
        public static readonly Color Bg = Color.FromArgb(22, 23, 26);        // panels
        public static readonly Color Rail = Color.FromArgb(17, 18, 20);      // icon rail, top bar
        public static readonly Color Raised = Color.FromArgb(33, 35, 39);    // inputs, buttons
        public static readonly Color Hover = Color.FromArgb(44, 46, 52);
        public static readonly Color Line = Color.FromArgb(46, 48, 54);      // separators, borders
        public static readonly Color Fg = Color.FromArgb(232, 233, 236);
        public static readonly Color Dim = Color.FromArgb(138, 142, 150);
        public static readonly Color Faint = Color.FromArgb(92, 96, 104);
        public static readonly Color Accent = Color.FromArgb(64, 132, 246);
        public static readonly Color AccentDark = Color.FromArgb(40, 86, 170);

        public static readonly Font Body = new Font("Segoe UI", 9f);
        public static readonly Font Small = new Font("Segoe UI", 8.25f);
        public static readonly Font Label = new Font("Segoe UI Semibold", 9f);
        public static readonly Font Title = new Font("Segoe UI Semibold", 11f);

        public static GraphicsPath Round(RectangleF r, float rad)
        {
            var p = new GraphicsPath();
            float d = rad * 2;
            if (rad <= 0) { p.AddRectangle(r); return p; }
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        public static Color FromAbgr(uint c) => Color.FromArgb((int)(c & 0xFF), (int)((c >> 8) & 0xFF), (int)((c >> 16) & 0xFF));
    }

    /// <summary>Base for owner-drawn controls: double buffered, no focus rectangle.</summary>
    public class FlatControl : Control
    {
        protected bool hot, pressed;
        public FlatControl()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            SetStyle(ControlStyles.Selectable, false);
            TabStop = false;
            Font = Theme.Body;
            ForeColor = Theme.Fg;
            BackColor = Theme.Bg;
            Cursor = Cursors.Hand;
        }
        protected override void OnMouseEnter(EventArgs e) { hot = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hot = false; pressed = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left) { pressed = true; Invalidate(); } base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { pressed = false; Invalidate(); base.OnMouseUp(e); }
        protected Graphics Prep(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
            g.Clear(BackColor);
            return g;
        }
    }

    /// <summary>Plain button: raised grey, or filled accent when Primary.</summary>
    public class FlatButton : FlatControl
    {
        public bool Primary { get; set; }
        public bool Active { get; set; }
        public FlatButton() { Height = 30; }
        protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Invalidate(); }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = Prep(e);
            var r = new RectangleF(0.5f, 0.5f, Width - 1, Height - 1);
            bool acc = Primary || Active;
            bool on = Enabled;
            Color fill = !on ? Theme.Raised
                       : acc ? (pressed ? Theme.AccentDark : hot ? Color.FromArgb(84, 148, 250) : Theme.Accent)
                             : (pressed ? Theme.Line : hot ? Theme.Hover : Theme.Raised);
            using (var p = Theme.Round(r, 6)) using (var b = new SolidBrush(fill)) g.FillPath(b, p);
            TextRenderer.DrawText(g, Text, Font, ClientRectangle, !on ? Theme.Faint : acc ? Color.White : Theme.Fg,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
        }
    }

    /// <summary>Slider with a caption, value text, thin track and round thumb.</summary>
    public class FlatSlider : FlatControl
    {
        public int Minimum = 0, Maximum = 100;
        private int value;
        public string Caption = "";
        public Func<int, string> Format = v => v.ToString();
        public event Action<int> ValueChanged;
        public event Action Released;
        private bool dragging;

        public FlatSlider() { Height = 44; Cursor = Cursors.Default; }

        public int Value
        {
            get => value;
            set { int v = Math.Max(Minimum, Math.Min(Maximum, value)); if (v != this.value) { this.value = v; Invalidate(); } }
        }

        private RectangleF Track => new RectangleF(8, 30, Width - 16, 4);

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = Prep(e);
            TextRenderer.DrawText(g, Caption, Theme.Body, new Rectangle(0, 2, Width - 70, 20), Theme.Dim, TextFormatFlags.Left | TextFormatFlags.VerticalCenter);
            TextRenderer.DrawText(g, Format(value), Theme.Label, new Rectangle(Width - 70, 2, 70, 20), Theme.Fg, TextFormatFlags.Right | TextFormatFlags.VerticalCenter);

            var t = Track;
            float k = Maximum > Minimum ? (value - Minimum) / (float)(Maximum - Minimum) : 0;
            float x = t.X + t.Width * k;
            using (var p = Theme.Round(t, 2)) using (var b = new SolidBrush(Theme.Line)) g.FillPath(b, p);
            if (x > t.X + 1)
                using (var p = Theme.Round(new RectangleF(t.X, t.Y, x - t.X, t.Height), 2)) using (var b = new SolidBrush(Theme.Accent)) g.FillPath(b, p);
            float rr = dragging || hot ? 7 : 6;
            using (var b = new SolidBrush(Color.White)) g.FillEllipse(b, x - rr, t.Y + 2 - rr, rr * 2, rr * 2);
        }

        private void SetFromX(int mx)
        {
            var t = Track;
            float k = Math.Max(0, Math.Min(1, (mx - t.X) / t.Width));
            int v = Minimum + (int)Math.Round(k * (Maximum - Minimum));
            if (v != value) { value = v; Invalidate(); ValueChanged?.Invoke(v); }
        }

        protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); if (e.Button == MouseButtons.Left && e.Y > 18) { dragging = true; Capture = true; SetFromX(e.X); } }
        protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); if (dragging) SetFromX(e.X); }
        protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); if (dragging) { dragging = false; Capture = false; Invalidate(); Released?.Invoke(); } }
    }

    /// <summary>Label on the left, switch on the right.</summary>
    public class FlatToggle : FlatControl
    {
        private bool on;
        public event Action<bool> Toggled;
        public FlatToggle() { Height = 28; }
        public bool Checked { get => on; set { if (on != value) { on = value; Invalidate(); } } }
        protected override void OnClick(EventArgs e) { base.OnClick(e); on = !on; Invalidate(); Toggled?.Invoke(on); }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = Prep(e);
            TextRenderer.DrawText(g, Text, Theme.Body, new Rectangle(0, 0, Width - 44, Height), Theme.Fg, TextFormatFlags.Left | TextFormatFlags.VerticalCenter);
            var r = new RectangleF(Width - 36, Height / 2f - 9, 34, 18);
            using (var p = Theme.Round(r, 9)) using (var b = new SolidBrush(on ? Theme.Accent : Theme.Line)) g.FillPath(b, p);
            float cx = on ? r.Right - 9 : r.X + 9;
            using (var b = new SolidBrush(Color.White)) g.FillEllipse(b, cx - 6.5f, r.Y + 2.5f, 13, 13);
        }
    }

    /// <summary>Row of mutually exclusive options in one rounded track.</summary>
    public class Segmented : FlatControl
    {
        public string[] Items = new string[0];
        private int selected;
        private int hover = -1;
        public event Action<int> SelectedChanged;
        public Segmented() { Height = 30; }
        public int SelectedIndex { get => selected; set { if (selected != value) { selected = value; Invalidate(); } } }
        private float SegW => Items.Length == 0 ? Width : (Width - 4) / (float)Items.Length;
        protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); int h = (int)((e.X - 2) / SegW); if (h != hover) { hover = h; Invalidate(); } }
        protected override void OnMouseLeave(EventArgs e) { hover = -1; base.OnMouseLeave(e); }
        protected override void OnMouseClick(MouseEventArgs e)
        {
            base.OnMouseClick(e);
            if (Items.Length == 0) return;
            int i = Math.Max(0, Math.Min(Items.Length - 1, (int)((e.X - 2) / SegW)));
            selected = i; Invalidate(); SelectedChanged?.Invoke(i);
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = Prep(e);
            var r = new RectangleF(0.5f, 0.5f, Width - 1, Height - 1);
            using (var p = Theme.Round(r, 7)) using (var b = new SolidBrush(Theme.Raised)) g.FillPath(b, p);
            float w = SegW;
            for (int i = 0; i < Items.Length; i++)
            {
                var sr = new RectangleF(2 + i * w, 2, w, Height - 4);
                if (i == selected)
                    using (var p = Theme.Round(sr, 5)) using (var b = new SolidBrush(Theme.Hover)) g.FillPath(b, p);
                var tc = i == selected ? Theme.Fg : i == hover ? Color.FromArgb(200, 202, 208) : Theme.Dim;
                TextRenderer.DrawText(g, Items[i], i == selected ? Theme.Label : Theme.Body, Rectangle.Round(sr), tc,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            }
        }
    }

    /// <summary>Round colour dots; the chosen one gets a ring.</summary>
    public class SwatchRow : FlatControl
    {
        public uint[] Colors = new uint[0];
        public uint Current;
        public event Action<uint> Picked;
        public SwatchRow() { Height = 32; }
        private float Step => Colors.Length > 0 ? Width / (float)Colors.Length : Width;
        protected override void OnMouseClick(MouseEventArgs e)
        {
            base.OnMouseClick(e);
            int i = (int)(e.X / Step);
            if (i >= 0 && i < Colors.Length) { Current = Colors[i]; Invalidate(); Picked?.Invoke(Current); }
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = Prep(e);
            float step = Step, d = Math.Min(20, step - 8), cy = Height / 2f;
            for (int i = 0; i < Colors.Length; i++)
            {
                float cx = step * i + step / 2;
                if (Colors[i] == Current)
                    using (var pen = new Pen(Theme.Fg, 2)) g.DrawEllipse(pen, cx - d / 2 - 3.5f, cy - d / 2 - 3.5f, d + 7, d + 7);
                using (var b = new SolidBrush(Theme.FromAbgr(Colors[i]))) g.FillEllipse(b, cx - d / 2, cy - d / 2, d, d);
            }
        }
    }

    /// <summary>Vertical strip of tool icons, drawn as simple line glyphs.</summary>
    public class IconRail : FlatControl
    {
        public string[] Tips = new string[0];
        public PlanTool[] Tools = new PlanTool[0];
        public PlanTool Current;
        public event Action<PlanTool> Picked;
        private int hover = -1;
        private readonly ToolTip tip = new ToolTip { InitialDelay = 300 };
        private int tipShown = -1;
        private const int Cell = 44, Top0 = 10;

        public IconRail() { Width = 52; BackColor = Theme.Rail; Dock = DockStyle.Left; }

        private int IndexAt(int y) { int i = (y - Top0) / Cell; return y >= Top0 && i >= 0 && i < Tools.Length ? i : -1; }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int h = IndexAt(e.Y);
            if (h != hover) { hover = h; Invalidate(); }
            if (h != tipShown) { tipShown = h; tip.SetToolTip(this, h >= 0 ? Tips[h] : null); }
        }
        protected override void OnMouseLeave(EventArgs e) { hover = -1; tipShown = -1; base.OnMouseLeave(e); }
        protected override void OnMouseClick(MouseEventArgs e)
        {
            base.OnMouseClick(e);
            int i = IndexAt(e.Y);
            if (i >= 0) { Current = Tools[i]; Invalidate(); Picked?.Invoke(Current); }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = Prep(e);
            for (int i = 0; i < Tools.Length; i++)
            {
                var cell = new RectangleF(8, Top0 + i * Cell + 4, Width - 16, Cell - 8);
                bool on = Tools[i] == Current;
                if (on || i == hover)
                    using (var p = Theme.Round(cell, 8)) using (var b = new SolidBrush(on ? Theme.Accent : Theme.Hover)) g.FillPath(b, p);
                using (var pen = new Pen(on ? Color.White : (i == hover ? Theme.Fg : Theme.Dim), 1.7f) { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round })
                    DrawGlyph(g, pen, Tools[i], cell.X + cell.Width / 2, cell.Y + cell.Height / 2);
            }
        }

        private static void DrawGlyph(Graphics g, Pen pen, PlanTool t, float cx, float cy)
        {
            switch (t)
            {
                case PlanTool.Camera: // pointer
                    g.DrawPolygon(pen, new[] { new PointF(cx - 5, cy - 8), new PointF(cx - 5, cy + 7), new PointF(cx - 1, cy + 3), new PointF(cx + 2, cy + 9), new PointF(cx + 4, cy + 8), new PointF(cx + 1, cy + 2), new PointF(cx + 6, cy + 2) });
                    break;
                case PlanTool.Arrow:
                    g.DrawLine(pen, cx - 7, cy + 7, cx + 7, cy - 7);
                    g.DrawLine(pen, cx + 7, cy - 7, cx, cy - 7);
                    g.DrawLine(pen, cx + 7, cy - 7, cx + 7, cy);
                    break;
                case PlanTool.Pencil:
                    g.DrawPolygon(pen, new[] { new PointF(cx - 7, cy + 7), new PointF(cx - 6, cy + 3), new PointF(cx + 4, cy - 7), new PointF(cx + 7, cy - 4), new PointF(cx - 3, cy + 6) });
                    g.DrawLine(pen, cx + 1, cy - 4, cx + 4, cy - 1);
                    break;
                case PlanTool.Player:
                    g.DrawEllipse(pen, cx - 3.5f, cy - 9, 7, 7);
                    g.DrawArc(pen, cx - 7, cy, 14, 14, 180, 180);
                    break;
                case PlanTool.Number:
                    g.DrawLine(pen, cx - 2, cy - 8, cx - 4, cy + 8);
                    g.DrawLine(pen, cx + 4, cy - 8, cx + 2, cy + 8);
                    g.DrawLine(pen, cx - 7, cy - 3, cx + 7, cy - 3);
                    g.DrawLine(pen, cx - 8, cy + 3, cx + 6, cy + 3);
                    break;
                case PlanTool.Circle:
                    g.DrawEllipse(pen, cx - 8, cy - 8, 16, 16);
                    break;
                case PlanTool.Eraser:
                    g.DrawPolygon(pen, new[] { new PointF(cx - 8, cy + 3), new PointF(cx + 1, cy - 6), new PointF(cx + 8, cy + 1), new PointF(cx + 2, cy + 7), new PointF(cx - 4, cy + 7) });
                    g.DrawLine(pen, cx - 4, cy - 1, cx + 3, cy + 6);
                    break;
                case PlanTool.Car:
                    using (var p = Theme.Round(new RectangleF(cx - 9, cy - 3, 18, 8), 2)) g.DrawPath(pen, p);
                    g.DrawLines(pen, new[] { new PointF(cx - 6, cy - 3), new PointF(cx - 3, cy - 8), new PointF(cx + 4, cy - 8), new PointF(cx + 7, cy - 3) });
                    g.DrawEllipse(pen, cx - 7, cy + 4, 4, 4);
                    g.DrawEllipse(pen, cx + 3, cy + 4, 4, 4);
                    break;
                case PlanTool.EventCircle:
                    g.DrawEllipse(pen, cx - 9, cy - 9, 18, 18);
                    g.DrawEllipse(pen, cx - 2, cy - 2, 4, 4);
                    break;
                case PlanTool.Enemy:
                    // прицел: противник
                    g.DrawEllipse(pen, cx - 7, cy - 7, 14, 14);
                    g.DrawLine(pen, cx, cy - 10, cx, cy - 4); g.DrawLine(pen, cx, cy + 4, cx, cy + 10);
                    g.DrawLine(pen, cx - 10, cy, cx - 4, cy); g.DrawLine(pen, cx + 4, cy, cx + 10, cy);
                    break;
            }
        }
    }
}
