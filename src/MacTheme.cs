using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace Hammer {
    public static class MacTheme {
        public static readonly Color Background = Color.FromArgb(245, 245, 247);
        public static readonly Color Surface = Color.White;
        public static readonly Color Ink = Color.FromArgb(29, 29, 31);
        public static readonly Color Muted = Color.FromArgb(110, 110, 115);
        public static readonly Color Subtle = Color.FromArgb(142, 142, 147);
        public static readonly Color Accent = Color.FromArgb(0, 113, 227);
        public static readonly Color AccentHover = Color.FromArgb(0, 98, 196);
        public static readonly Color AccentSoft = Color.FromArgb(236, 244, 255);
        public static readonly Color Success = Color.FromArgb(30, 138, 62);
        public static readonly Color SuccessSoft = Color.FromArgb(235, 248, 239);
        public static readonly Color Light = Color.FromArgb(242, 242, 247);
        public static readonly Color Error = Color.FromArgb(197, 58, 48);
        public static readonly Color ErrorSoft = Color.FromArgb(253, 240, 239);
        public static readonly Color Input = Color.FromArgb(247, 247, 250);
        public static readonly Color Border = Color.FromArgb(216, 216, 224);
        public static readonly Color Hairline = Color.FromArgb(232, 232, 238);

        public static float DpiScale(Control c) {
            try {
                using (var g = c != null ? c.CreateGraphics() : Graphics.FromHwnd(IntPtr.Zero))
                    return Math.Max(1f, g.DpiX / 96f);
            } catch {
                return 1f;
            }
        }

        public static int ScalePx(Control c, int px) {
            return (int)Math.Round(px * DpiScale(c));
        }

        public static void ClearControl(Graphics g, Control c) {
            using (var brush = new SolidBrush(c.Parent == null ? Background : c.Parent.BackColor))
                g.FillRectangle(brush, c.ClientRectangle);
        }

        public static void Text(Graphics g, string text, Font font, Rectangle bounds, Color color, bool center = false) {
            var state = g.Save();
            try {
                g.SetClip(bounds, CombineMode.Intersect);
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
                using (var brush = new SolidBrush(color))
                using (var format = new StringFormat {
                    Alignment = center ? StringAlignment.Center : StringAlignment.Near,
                    LineAlignment = StringAlignment.Center,
                    Trimming = StringTrimming.EllipsisCharacter,
                    FormatFlags = StringFormatFlags.NoWrap
                })
                    g.DrawString(text, font, brush, bounds, format);
            } finally {
                g.Restore(state);
            }
        }

        public static GraphicsPath Round(RectangleF r, float radius) {
            var p = new GraphicsPath();
            float d = Math.Max(0.5f, Math.Min(radius * 2f, Math.Min(r.Width, r.Height)));
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }
    }

    public sealed class BufferedTableLayoutPanel : TableLayoutPanel {
        public BufferedTableLayoutPanel() {
            DoubleBuffered = true;
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }
    }

    public sealed class SurfaceCard : Panel {
        public SurfaceCard() {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            UpdateStyles();
            BackColor = MacTheme.Background;
            Padding = new Padding(22, 20, 22, 20);
        }

        protected override void OnPaintBackground(PaintEventArgs e) {
            MacTheme.ClearControl(e.Graphics, this);
        }

        protected override void OnPaint(PaintEventArgs e) {
            MacTheme.ClearControl(e.Graphics, this);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            if (Width < 8 || Height < 8) return;
            using (var shadow = MacTheme.Round(new RectangleF(1, 2, Width - 3, Height - 3), 16))
            using (var sb = new SolidBrush(Color.FromArgb(14, 15, 23, 42)))
                e.Graphics.FillPath(sb, shadow);
            using (var p = MacTheme.Round(new RectangleF(0.5f, 0.5f, Width - 2f, Height - 3f), 16)) {
                using (var b = new SolidBrush(MacTheme.Surface))
                    e.Graphics.FillPath(b, p);
                using (var pen = new Pen(Color.FromArgb(228, 228, 234)))
                    e.Graphics.DrawPath(pen, p);
            }
        }
    }

    public sealed class InfoPanel : Panel {
        public InfoPanel() {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            UpdateStyles();
            BackColor = MacTheme.Surface;
            Padding = new Padding(12, 10, 12, 10);
        }

        protected override void OnPaintBackground(PaintEventArgs e) {
            MacTheme.ClearControl(e.Graphics, this);
        }

        protected override void OnPaint(PaintEventArgs e) {
            MacTheme.ClearControl(e.Graphics, this);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            if (Width < 6 || Height < 6) return;
            using (var p = MacTheme.Round(new RectangleF(0.5f, 0.5f, Width - 2f, Height - 2f), 10)) {
                using (var b = new SolidBrush(MacTheme.Input))
                    e.Graphics.FillPath(b, p);
                using (var pen = new Pen(MacTheme.Hairline))
                    e.Graphics.DrawPath(pen, p);
            }
        }
    }

    public sealed class MacToggleSwitch : Control {
        bool isChecked, hover, pressed;
        public event EventHandler CheckedChanged;

        public MacToggleSwitch() {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            TabStop = true;
            Cursor = Cursors.Hand;
            Size = new Size(44, 24);
        }

        public bool Checked {
            get { return isChecked; }
            set {
                if (isChecked == value) return;
                isChecked = value;
                Invalidate();
                if (CheckedChanged != null) CheckedChanged(this, EventArgs.Empty);
            }
        }

        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; pressed = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) {
            if (e.Button == MouseButtons.Left && Enabled) {
                Focus();
                pressed = true;
                Invalidate();
            }
            base.OnMouseDown(e);
        }
        protected override void OnMouseUp(MouseEventArgs e) {
            bool toggle = pressed && e.Button == MouseButtons.Left && Enabled && ClientRectangle.Contains(e.Location);
            pressed = false;
            Invalidate();
            if (toggle) Checked = !Checked;
            base.OnMouseUp(e);
        }
        protected override void OnKeyDown(KeyEventArgs e) {
            if (Enabled && (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter)) {
                Checked = !Checked;
                e.Handled = true;
                e.SuppressKeyPress = true;
            }
            base.OnKeyDown(e);
        }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
        protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Invalidate(); }
        protected override void OnPaintBackground(PaintEventArgs e) { MacTheme.ClearControl(e.Graphics, this); }

        protected override void OnPaint(PaintEventArgs e) {
            MacTheme.ClearControl(e.Graphics, this);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            float scale = Math.Max(1f, e.Graphics.DpiX / 96f);
            float trackH = Math.Min(Height - 4f, 22f * scale);
            float trackW = Math.Min(Width - 4f, 40f * scale);
            if (trackH < 10f || trackW < 18f) return;
            float tx = (Width - trackW) / 2f;
            float ty = (Height - trackH) / 2f;

            if (Focused && Enabled) {
                using (var halo = MacTheme.Round(new RectangleF(tx - 1.5f, ty - 1.5f, trackW + 3f, trackH + 3f), (trackH + 3f) / 2f))
                using (var pen = new Pen(Color.FromArgb(72, 0, 113, 227), 1.6f))
                    e.Graphics.DrawPath(pen, halo);
            }

            Color trackColor = !Enabled
                ? Color.FromArgb(224, 224, 230)
                : isChecked
                    ? (pressed ? Color.FromArgb(0, 86, 174) : hover ? MacTheme.AccentHover : MacTheme.Accent)
                    : (pressed ? Color.FromArgb(182, 182, 190) : hover ? Color.FromArgb(196, 196, 204) : Color.FromArgb(209, 209, 214));

            using (var track = MacTheme.Round(new RectangleF(tx, ty, trackW, trackH), trackH / 2f))
            using (var brush = new SolidBrush(trackColor))
                e.Graphics.FillPath(brush, track);

            float pad = 2f * scale;
            float knob = trackH - pad * 2f;
            float kx = isChecked ? (tx + trackW - pad - knob) : (tx + pad);
            float ky = ty + pad;
            using (var shadow = new SolidBrush(Color.FromArgb(30, 15, 23, 42)))
                e.Graphics.FillEllipse(shadow, kx, ky + 0.8f * scale, knob, knob);
            using (var fill = new SolidBrush(Color.White))
                e.Graphics.FillEllipse(fill, kx, ky, knob, knob);
        }
    }

    public sealed class SettingsIconButton : Control {
        bool hover, pressed, active;

        public SettingsIconButton() {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            TabStop = true;
            Cursor = Cursors.Hand;
            Size = new Size(32, 32);
            AccessibleName = "设置";
        }

        public bool Active {
            get { return active; }
            set {
                if (active == value) return;
                active = value;
                Invalidate();
            }
        }

        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; pressed = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) {
            if (e.Button == MouseButtons.Left && Enabled) {
                Focus();
                pressed = true;
                Invalidate();
            }
            base.OnMouseDown(e);
        }
        protected override void OnMouseUp(MouseEventArgs e) {
            pressed = false;
            Invalidate();
            base.OnMouseUp(e);
        }
        protected override void OnKeyDown(KeyEventArgs e) {
            if (Enabled && (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter)) {
                OnClick(EventArgs.Empty);
                e.Handled = true;
                e.SuppressKeyPress = true;
            }
            base.OnKeyDown(e);
        }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
        protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Invalidate(); }
        protected override void OnPaintBackground(PaintEventArgs e) { MacTheme.ClearControl(e.Graphics, this); }

        protected override void OnPaint(PaintEventArgs e) {
            MacTheme.ClearControl(e.Graphics, this);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            if (Width < 14 || Height < 14) return;

            var bgRect = new RectangleF(1f, 1f, Width - 3f, Height - 3f);
            if (active || hover || pressed) {
                Color bg = pressed
                    ? Color.FromArgb(228, 228, 236)
                    : active
                        ? MacTheme.AccentSoft
                        : MacTheme.Light;
                using (var path = MacTheme.Round(bgRect, 8f))
                using (var brush = new SolidBrush(bg))
                    e.Graphics.FillPath(brush, path);
            }

            if (Focused && Enabled) {
                using (var ring = MacTheme.Round(new RectangleF(1.5f, 1.5f, Width - 4f, Height - 4f), 8f))
                using (var pen = new Pen(Color.FromArgb(110, 0, 113, 227), 1.2f))
                    e.Graphics.DrawPath(pen, ring);
            }

            Color iconColor = !Enabled
                ? Color.FromArgb(180, 180, 188)
                : active
                    ? MacTheme.Accent
                    : hover || pressed
                        ? MacTheme.Ink
                        : MacTheme.Muted;

            DrawGearIcon(e.Graphics, iconColor, Width / 2f, Height / 2f, Math.Min(Width, Height) * 0.29f);
        }

        static void DrawGearIcon(Graphics g, Color color, float cx, float cy, float radius) {
            float stroke = Math.Max(1.45f, radius * 0.2f);
            float innerR = radius * 0.42f;
            float ringR = radius * 0.78f;
            float toothOuter = radius * 1.06f;
            float toothInner = radius * 0.8f;

            using (var pen = new Pen(color, stroke)) {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                for (int i = 0; i < 8; i++) {
                    double angle = i * Math.PI / 4.0;
                    float cos = (float)Math.Cos(angle);
                    float sin = (float)Math.Sin(angle);
                    g.DrawLine(pen,
                        cx + cos * toothInner, cy + sin * toothInner,
                        cx + cos * toothOuter, cy + sin * toothOuter);
                }
                g.DrawEllipse(pen, cx - ringR, cy - ringR, ringR * 2f, ringR * 2f);
                g.DrawEllipse(pen, cx - innerR, cy - innerR, innerR * 2f, innerR * 2f);
            }
        }
    }

    public sealed class StatusBadge : Control {
        Color fill = MacTheme.AccentSoft;
        Color ink = MacTheme.Accent;
        Color dot = Color.Empty;
        bool showDot;

        public StatusBadge() {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            TabStop = false;
            Height = 24;
        }

        public void SetAppearance(string text, Color background, Color foreground, bool withDot = false) {
            Text = text;
            fill = background;
            ink = foreground;
            dot = foreground;
            showDot = withDot;
            Invalidate();
        }

        public int MeasurePreferredWidth() {
            int pad = showDot ? MacTheme.ScalePx(this, 32) : MacTheme.ScalePx(this, 22);
            return TextRenderer.MeasureText(Text ?? "", Font).Width + pad;
        }

        public int MeasurePreferredHeight() {
            int textH = TextRenderer.MeasureText(string.IsNullOrEmpty(Text) ? "测" : Text, Font).Height;
            return Math.Max(MacTheme.ScalePx(this, 24), textH + MacTheme.ScalePx(this, 8));
        }

        protected override void OnPaintBackground(PaintEventArgs e) {
            MacTheme.ClearControl(e.Graphics, this);
        }

        protected override void OnPaint(PaintEventArgs e) {
            MacTheme.ClearControl(e.Graphics, this);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            if (Width < 8 || Height < 8) return;
            float scale = Math.Max(1f, e.Graphics.DpiX / 96f);
            var rect = new RectangleF(0.5f, 0.5f, Width - 2f, Height - 2f);
            using (var path = MacTheme.Round(rect, (Height - 2f) / 2f))
            using (var brush = new SolidBrush(fill))
                e.Graphics.FillPath(brush, path);

            if (showDot) {
                float d = 6f * scale;
                float left = 10f * scale;
                float dy = (Height - d) / 2f;
                using (var b = new SolidBrush(dot))
                    e.Graphics.FillEllipse(b, left, dy, d, d);
                int textX = (int)Math.Round(left + d + 5f * scale);
                int padRight = (int)Math.Round(7f * scale);
                MacTheme.Text(e.Graphics, Text, Font, new Rectangle(textX, 0, Math.Max(1, Width - textX - padRight), Height), ink, false);
            } else {
                int padX = (int)Math.Round(8f * scale);
                MacTheme.Text(e.Graphics, Text, Font, new Rectangle(padX, 0, Math.Max(1, Width - padX * 2), Height), ink, true);
            }
        }
    }

    public sealed class ActionButton : Button {
        bool hover, pressed;
        public bool Primary;

        public ActionButton() {
            FlatStyle = FlatStyle.Flat;
            FlatAppearance.BorderSize = 0;
            UseVisualStyleBackColor = false;
            Cursor = Cursors.Hand;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; pressed = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left) { pressed = true; Invalidate(); } base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { pressed = false; Invalidate(); base.OnMouseUp(e); }
        protected override void OnPaintBackground(PaintEventArgs e) { MacTheme.ClearControl(e.Graphics, this); }
        protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Invalidate(); }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
        public override void NotifyDefault(bool value) { base.NotifyDefault(false); }

        protected override void OnPaint(PaintEventArgs e) {
            MacTheme.ClearControl(e.Graphics, this);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            Color c = !Enabled
                ? Color.FromArgb(234, 234, 239)
                : Primary
                    ? (pressed ? Color.FromArgb(0, 86, 174) : hover ? MacTheme.AccentHover : MacTheme.Accent)
                    : (pressed ? Color.FromArgb(228, 228, 234) : hover ? Color.FromArgb(242, 242, 247) : MacTheme.Surface);

            if (Enabled && Primary && !pressed) {
                using (var sh = MacTheme.Round(new RectangleF(1.5f, 2.5f, Width - 4f, Height - 4f), 10))
                using (var sb = new SolidBrush(Color.FromArgb(32, 0, 113, 227)))
                    e.Graphics.FillPath(sb, sh);
            }

            using (var p = MacTheme.Round(new RectangleF(1, 1, Width - 3, Height - 3), 10)) {
                using (var b = new SolidBrush(c))
                    e.Graphics.FillPath(b, p);
                if (!Primary) {
                    using (var pen = new Pen(Enabled ? Color.FromArgb(210, 210, 218) : Color.FromArgb(225, 225, 231)))
                        e.Graphics.DrawPath(pen, p);
                }
            }

            if (Focused && Enabled) {
                using (var ring = MacTheme.Round(new RectangleF(3, 3, Width - 7, Height - 7), 8))
                using (var pen = new Pen(Primary ? Color.FromArgb(145, 255, 255, 255) : Color.FromArgb(110, 0, 113, 227), 1.2f))
                    e.Graphics.DrawPath(pen, ring);
            }

            MacTheme.Text(e.Graphics, Text, Font, ClientRectangle,
                !Enabled ? Color.FromArgb(162, 162, 170) : Primary ? Color.White : MacTheme.Ink, true);
        }
    }

    public sealed class SettingsNavRow : Control {
        bool hover, pressed;
        string title = "", subtitle = "", statusText = "";
        Color statusColor = MacTheme.Muted;
        Font titleFont, subFont, statusFont;

        public SettingsNavRow() {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            TabStop = true;
            Cursor = Cursors.Hand;
            Height = 64;
            titleFont = new Font("Microsoft YaHei UI", 10f, FontStyle.Bold);
            subFont = new Font("Microsoft YaHei UI", 8.2f);
            statusFont = new Font("Microsoft YaHei UI", 8.4f, FontStyle.Bold);
        }

        public string Title {
            get { return title; }
            set { title = value ?? ""; Text = title; AccessibleName = title; Invalidate(); }
        }

        public string Subtitle {
            get { return subtitle; }
            set { subtitle = value ?? ""; Invalidate(); }
        }

        public void SetStatus(string text, Color color) {
            statusText = text ?? "";
            statusColor = color;
            Invalidate();
        }

        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; pressed = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) {
            if (e.Button == MouseButtons.Left && Enabled) {
                Focus();
                pressed = true;
                Invalidate();
            }
            base.OnMouseDown(e);
        }
        protected override void OnMouseUp(MouseEventArgs e) {
            pressed = false;
            Invalidate();
            base.OnMouseUp(e);
        }
        protected override void OnKeyDown(KeyEventArgs e) {
            if (Enabled && (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter)) {
                OnClick(EventArgs.Empty);
                e.Handled = true;
                e.SuppressKeyPress = true;
            }
            base.OnKeyDown(e);
        }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
        protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Invalidate(); }
        protected override void OnPaintBackground(PaintEventArgs e) { MacTheme.ClearControl(e.Graphics, this); }

        protected override void OnPaint(PaintEventArgs e) {
            MacTheme.ClearControl(e.Graphics, this);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            if (Width < 24 || Height < 24) return;
            float scale = Math.Max(1f, e.Graphics.DpiX / 96f);

            Color bg = pressed
                ? Color.FromArgb(234, 234, 240)
                : hover
                    ? Color.FromArgb(241, 242, 247)
                    : MacTheme.Input;
            Color border = Focused
                ? MacTheme.Accent
                : hover
                    ? Color.FromArgb(204, 204, 214)
                    : MacTheme.Hairline;

            using (var path = MacTheme.Round(new RectangleF(0.5f, 0.5f, Width - 2f, Height - 2f), 11f)) {
                using (var brush = new SolidBrush(bg))
                    e.Graphics.FillPath(brush, path);
                using (var pen = new Pen(border, Focused ? 1.3f : 1f))
                    e.Graphics.DrawPath(pen, path);
            }

            int padX = (int)Math.Round(16 * scale);
            int chevronSpace = (int)Math.Round(24 * scale);
            int statusW = string.IsNullOrEmpty(statusText)
                ? 0
                : TextRenderer.MeasureText(statusText, statusFont).Width + (int)Math.Round(12 * scale);
            int rightArea = padX + chevronSpace + statusW;
            int leftW = Math.Max(60, Width - padX - rightArea);

            int titleH = (int)Math.Round(24 * scale);
            int subH = (int)Math.Round(20 * scale);
            int topY = Math.Max(4, (Height - titleH - subH) / 2);

            MacTheme.Text(e.Graphics, title, titleFont, new Rectangle(padX, topY, leftW, titleH), MacTheme.Ink, false);
            MacTheme.Text(e.Graphics, subtitle, subFont, new Rectangle(padX, topY + titleH, leftW, subH), MacTheme.Muted, false);

            if (statusW > 0) {
                var statusRect = new Rectangle(Width - padX - chevronSpace - statusW, 0, statusW, Height);
                MacTheme.Text(e.Graphics, statusText, statusFont, statusRect, statusColor, true);
            }

            float cx = Width - padX - 6f * scale;
            float cy = Height / 2f;
            float arm = 4.2f * scale;
            using (var pen = new Pen(hover ? MacTheme.Ink : MacTheme.Subtle, Math.Max(1.5f, 1.6f * scale))) {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                e.Graphics.DrawLines(pen, new[] {
                    new PointF(cx - arm * 0.6f, cy - arm),
                    new PointF(cx + arm * 0.6f, cy),
                    new PointF(cx - arm * 0.6f, cy + arm)
                });
            }
        }

        protected override void Dispose(bool disposing) {
            if (disposing) {
                titleFont.Dispose();
                subFont.Dispose();
                statusFont.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
