using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace Hammer {
    public class RoundedField : UserControl {
        protected bool Hovered;

        public RoundedField() {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = MacTheme.Surface;
            ForeColor = MacTheme.Ink;
            Height = 36;
            MinimumSize = new Size(38, 28);
            TabStop = false;
        }

        protected override void OnPaintBackground(PaintEventArgs e) {
            MacTheme.ClearControl(e.Graphics, this);
        }

        protected override void OnPaint(PaintEventArgs e) {
            MacTheme.ClearControl(e.Graphics, this);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            var rect = new RectangleF(1.5f, 1.5f, Math.Max(1, Width - 4), Math.Max(1, Height - 4));
            if (ContainsFocus && Enabled) {
                var haloRect = new RectangleF(0.5f, 0.5f, Math.Max(1, Width - 2), Math.Max(1, Height - 2));
                using (var halo = MacTheme.Round(haloRect, 9))
                using (var pen = new Pen(Color.FromArgb(46, 0, 113, 227), 2f))
                    e.Graphics.DrawPath(pen, halo);
            }
            using (var path = MacTheme.Round(rect, 8)) {
                using (var brush = new SolidBrush(Enabled ? MacTheme.Input : MacTheme.Light))
                    e.Graphics.FillPath(brush, path);
                Color stroke = ContainsFocus ? MacTheme.Accent : Hovered ? Color.FromArgb(186, 186, 196) : MacTheme.Border;
                using (var pen = new Pen(stroke, ContainsFocus ? 1.4f : 1f))
                    e.Graphics.DrawPath(pen, path);
            }
            base.OnPaint(e);
        }

        protected override void OnEnter(EventArgs e) { base.OnEnter(e); Invalidate(); }
        protected override void OnLeave(EventArgs e) { base.OnLeave(e); Invalidate(); }
        protected override void OnMouseEnter(EventArgs e) { Hovered = true; base.OnMouseEnter(e); Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { Hovered = false; base.OnMouseLeave(e); Invalidate(); }
        protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Invalidate(true); }

        protected static void Chevron(Graphics g, Color color, float x, float y, bool up) {
            using (var p = new Pen(color, 1.4f)) {
                p.StartCap = LineCap.Round;
                p.EndCap = LineCap.Round;
                float d = up ? -2 : 2;
                g.DrawLines(p, new[] { new PointF(x - 3, y - d), new PointF(x, y + d), new PointF(x + 3, y - d) });
            }
        }
    }

    public sealed class MacTextField : RoundedField {
        readonly TextBox editor;

        public MacTextField() {
            editor = new TextBox { BorderStyle = BorderStyle.None, BackColor = MacTheme.Input, ForeColor = MacTheme.Ink, TabStop = true };
            Controls.Add(editor);
            editor.TextChanged += (o, e) => OnTextChanged(e);
            editor.Enter += (o, e) => Invalidate();
            editor.Leave += (o, e) => Invalidate();
        }

        public override string Text {
            get { return editor == null ? base.Text : editor.Text; }
            set { if (editor == null) base.Text = value; else editor.Text = value; }
        }

        public bool ReadOnly {
            get { return editor != null && editor.ReadOnly; }
            set {
                if (editor == null) return;
                editor.ReadOnly = value;
                editor.BackColor = MacTheme.Input;
                editor.ForeColor = value ? MacTheme.Muted : MacTheme.Ink;
            }
        }

        protected override void OnLayout(LayoutEventArgs e) {
            base.OnLayout(e);
            if (editor != null) editor.SetBounds(11, Math.Max(3, (Height - editor.PreferredHeight) / 2), Math.Max(5, Width - 22), editor.PreferredHeight);
        }

        protected override void OnFontChanged(EventArgs e) {
            base.OnFontChanged(e);
            if (editor != null) { editor.Font = Font; PerformLayout(); }
        }

        protected override void OnMouseDown(MouseEventArgs e) {
            base.OnMouseDown(e);
            editor.Focus();
        }
    }

    public sealed class MacNumberField : RoundedField {
        sealed class NumberEditor : NumericUpDown {
            public NumberEditor() {
                BorderStyle = BorderStyle.None;
                BackColor = MacTheme.Input;
                ForeColor = MacTheme.Ink;
                SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            }
            protected override void OnPaintBackground(PaintEventArgs e) {
                using (var brush = new SolidBrush(MacTheme.Input))
                    e.Graphics.FillRectangle(brush, ClientRectangle);
            }
            protected override void OnPaint(PaintEventArgs e) {
                using (var brush = new SolidBrush(MacTheme.Input))
                    e.Graphics.FillRectangle(brush, ClientRectangle);
                base.OnPaint(e);
            }
            protected override void OnLayout(LayoutEventArgs e) {
                base.OnLayout(e);
                foreach (Control child in Controls) {
                    if (child is TextBoxBase) {
                        child.BackColor = MacTheme.Input;
                        child.ForeColor = MacTheme.Ink;
                        child.SetBounds(0, 0, Width, PreferredHeight);
                    } else {
                        child.Visible = false;
                    }
                }
            }
        }

        readonly NumberEditor editor;
        readonly Timer repeat;
        int direction;
        public event EventHandler ValueChanged;

        public MacNumberField() {
            editor = new NumberEditor();
            Controls.Add(editor);
            editor.ValueChanged += (o, e) => { if (ValueChanged != null) ValueChanged(this, e); };
            editor.TextChanged += (o, e) => OnTextChanged(e);
            editor.Enter += (o, e) => Invalidate();
            editor.Leave += (o, e) => Invalidate();
            repeat = new Timer { Interval = 400 };
            repeat.Tick += (o, e) => { repeat.Interval = 75; Step(); };
        }

        public decimal Value { get { return editor.Value; } set { editor.Value = value; } }
        public decimal Maximum { get { return editor.Maximum; } set { editor.Maximum = value; } }
        public decimal Minimum { get { return editor.Minimum; } set { editor.Minimum = value; } }
        public int DecimalPlaces { get { return editor.DecimalPlaces; } set { editor.DecimalPlaces = value; } }
        public bool ThousandsSeparator { get { return editor.ThousandsSeparator; } set { editor.ThousandsSeparator = value; } }

        public override string Text {
            get { return editor == null ? base.Text : editor.Text; }
            set { if (editor == null) base.Text = value; else editor.Text = value; }
        }

        public bool ReadOnly {
            get { return editor != null && editor.ReadOnly; }
            set {
                if (editor == null) return;
                editor.ReadOnly = value;
                editor.BackColor = MacTheme.Input;
                editor.ForeColor = value ? MacTheme.Muted : MacTheme.Ink;
            }
        }

        protected override void OnLayout(LayoutEventArgs e) {
            base.OnLayout(e);
            int padLeft = MacTheme.ScalePx(this, 10);
            int spinW = MacTheme.ScalePx(this, 24);
            if (editor != null) editor.SetBounds(padLeft, Math.Max(4, (Height - editor.PreferredHeight) / 2), Math.Max(10, Width - padLeft - spinW - 2), editor.PreferredHeight);
        }

        protected override void OnFontChanged(EventArgs e) {
            base.OnFontChanged(e);
            if (editor != null) { editor.Font = Font; PerformLayout(); }
        }

        protected override void OnPaint(PaintEventArgs e) {
            base.OnPaint(e);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            int spinW = MacTheme.ScalePx(this, 24);
            int padV = MacTheme.ScalePx(this, 8);
            using (var pen = new Pen(MacTheme.Hairline))
                e.Graphics.DrawLine(pen, Width - spinW, padV, Width - spinW, Height - padV);
            Color c = Enabled ? MacTheme.Muted : Color.FromArgb(180, 180, 186);
            float cx = Width - spinW / 2f;
            Chevron(e.Graphics, c, cx, Height * .32f, true);
            Chevron(e.Graphics, c, cx, Height * .68f, false);
        }

        protected override void OnMouseDown(MouseEventArgs e) {
            base.OnMouseDown(e);
            editor.Focus();
            int spinW = MacTheme.ScalePx(this, 25);
            if (e.Button == MouseButtons.Left && e.X >= Width - spinW) {
                direction = e.Y < Height / 2 ? 1 : -1;
                Step();
                Capture = true;
                repeat.Interval = 400;
                repeat.Start();
            }
        }

        protected override void OnMouseUp(MouseEventArgs e) { StopRepeat(); base.OnMouseUp(e); }
        protected override void OnMouseCaptureChanged(EventArgs e) { if (!Capture) StopRepeat(); base.OnMouseCaptureChanged(e); }
        void Step() { if (!Enabled) { StopRepeat(); return; } if (direction > 0) editor.UpButton(); else if (direction < 0) editor.DownButton(); }
        void StopRepeat() { if (repeat != null) repeat.Stop(); direction = 0; Capture = false; }
        protected override void Dispose(bool disposing) { if (disposing && repeat != null) repeat.Dispose(); base.Dispose(disposing); }
    }

    public sealed class MacSelectField : RoundedField {
        sealed class RoundedPopup : ToolStripDropDown {
            protected override void OnSizeChanged(EventArgs e) {
                base.OnSizeChanged(e);
                if (Width < 18 || Height < 18) return;
                var old = Region;
                using (var p = MacTheme.Round(new RectangleF(0, 0, Width, Height), 8)) Region = new Region(p);
                if (old != null) old.Dispose();
            }
            protected override void OnPaintBackground(PaintEventArgs e) { e.Graphics.Clear(Color.White); }
            protected override void OnPaint(PaintEventArgs e) {
                MacTheme.ClearControl(e.Graphics, this);
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                using (var p = MacTheme.Round(new RectangleF(0, 0, Width - 1, Height - 1), 8))
                using (var pen = new Pen(MacTheme.Border))
                    e.Graphics.DrawPath(pen, p);
            }
        }

        readonly ListBox list;
        readonly ToolStripControlHost host;
        readonly ToolStripDropDown popup;
        int selected = -1;
        public event EventHandler SelectedIndexChanged;
        public ListBox.ObjectCollection Items { get { return list.Items; } }

        public int SelectedIndex {
            get { return selected; }
            set {
                if (value < -1 || value >= Items.Count) throw new ArgumentOutOfRangeException("SelectedIndex");
                if (selected == value) return;
                selected = value;
                Invalidate();
                if (SelectedIndexChanged != null) SelectedIndexChanged(this, EventArgs.Empty);
            }
        }

        public override string Text { get { return list != null && selected >= 0 ? Convert.ToString(Items[selected]) : ""; } set { base.Text = value; } }

        public MacSelectField() {
            SetStyle(ControlStyles.Selectable, true);
            TabStop = true;
            Cursor = Cursors.Hand;
            list = new ListBox { BorderStyle = BorderStyle.None, DrawMode = DrawMode.OwnerDrawFixed, ItemHeight = 32, IntegralHeight = false, BackColor = Color.White, ForeColor = MacTheme.Ink };
            list.DrawItem += DrawOption;
            list.MouseMove += (o, e) => { int i = list.IndexFromPoint(e.Location); if (i >= 0) list.SelectedIndex = i; };
            list.MouseUp += (o, e) => { if (e.Button == MouseButtons.Left && list.IndexFromPoint(e.Location) >= 0) Commit(); };
            list.KeyDown += (o, e) => {
                if (e.KeyCode == Keys.Enter) { Commit(); e.Handled = true; }
                else if (e.KeyCode == Keys.Escape) { popup.Close(ToolStripDropDownCloseReason.Keyboard); e.Handled = true; }
            };
            host = new ToolStripControlHost(list) { Margin = Padding.Empty, Padding = Padding.Empty, AutoSize = false };
            popup = new RoundedPopup { AutoSize = false, Padding = new Padding(6), Margin = Padding.Empty, BackColor = Color.White, DropShadowEnabled = true };
            popup.Items.Add(host);
            popup.Closed += (o, e) => { Invalidate(); if (e.CloseReason == ToolStripDropDownCloseReason.ItemClicked) Focus(); };
        }

        void DrawOption(object sender, DrawItemEventArgs e) {
            if (e.Index < 0) return;
            bool highlight = (e.State & DrawItemState.Selected) != 0;
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            e.Graphics.FillRectangle(Brushes.White, e.Bounds);
            if (highlight)
                using (var p = MacTheme.Round(new RectangleF(e.Bounds.X + 2, e.Bounds.Y + 1, e.Bounds.Width - 4, e.Bounds.Height - 2), 5))
                using (var b = new SolidBrush(MacTheme.Accent))
                    e.Graphics.FillPath(b, p);
            Color color = highlight ? Color.White : MacTheme.Ink;
            var text = new Rectangle(e.Bounds.X + 27, e.Bounds.Y, e.Bounds.Width - 30, e.Bounds.Height);
            e.Graphics.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
            using (var brush = new SolidBrush(color))
            using (var format = new StringFormat { LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
                e.Graphics.DrawString(Convert.ToString(Items[e.Index]), Font, brush, text, format);
            if (e.Index == selected)
                using (var pen = new Pen(color, 1.5f))
                    e.Graphics.DrawLines(pen, new[] { new Point(e.Bounds.X + 9, e.Bounds.Y + 16), new Point(e.Bounds.X + 12, e.Bounds.Y + 19), new Point(e.Bounds.X + 18, e.Bounds.Y + 12) });
        }

        void Open() {
            if (!Enabled || Items.Count == 0) return;
            if (popup.Visible) { popup.Close(); return; }
            list.Font = Font;
            list.Width = Math.Max(200, Width - 12);
            list.Height = Math.Min(288, Items.Count * list.ItemHeight);
            host.Size = list.Size;
            popup.Size = new Size(list.Width + 12, list.Height + 12);
            list.SelectedIndex = selected;
            popup.Show(this, new Point(0, Height + 4));
            list.Focus();
        }

        void Commit() { if (list.SelectedIndex >= 0) SelectedIndex = list.SelectedIndex; popup.Close(ToolStripDropDownCloseReason.ItemClicked); }
        protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); if (e.Button == MouseButtons.Left) { Focus(); Open(); } }
        protected override void OnKeyDown(KeyEventArgs e) {
            if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter || e.KeyCode == Keys.F4 || (e.Alt && e.KeyCode == Keys.Down)) { Open(); e.Handled = true; e.SuppressKeyPress = true; }
            else if (e.KeyCode == Keys.Up || e.KeyCode == Keys.Down) { SelectedIndex = Math.Max(0, Math.Min(Items.Count - 1, selected + (e.KeyCode == Keys.Down ? 1 : -1))); e.Handled = true; }
            base.OnKeyDown(e);
        }
        protected override void OnPaint(PaintEventArgs e) { base.OnPaint(e); MacTheme.Text(e.Graphics, Text, Font, new Rectangle(10, 0, Math.Max(1, Width - 40), Height), Enabled ? MacTheme.Ink : MacTheme.Muted); Chevron(e.Graphics, MacTheme.Muted, Width - 17, Height / 2f, false); }
        protected override void Dispose(bool disposing) { if (disposing && popup != null) popup.Dispose(); base.Dispose(disposing); }
    }

    public sealed class MacCheckBox : CheckBox {
        public MacCheckBox() {
            UseVisualStyleBackColor = false;
            SetStyle(ControlStyles.Opaque, true);
            Cursor = Cursors.Hand;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        protected override void OnPaintBackground(PaintEventArgs e) { MacTheme.ClearControl(e.Graphics, this); }

        protected override void OnPaint(PaintEventArgs e) {
            MacTheme.ClearControl(e.Graphics, this);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            float size = 16, y = (Height - size) / 2f;
            using (var path = MacTheme.Round(new RectangleF(1, y, size, size), 4)) {
                using (var b = new SolidBrush(Checked ? Enabled ? MacTheme.Accent : Color.FromArgb(179, 192, 211) : MacTheme.Input))
                    e.Graphics.FillPath(b, path);
                if (!Checked)
                    using (var p = new Pen(MacTheme.Border))
                        e.Graphics.DrawPath(p, path);
            }
            if (Checked)
                using (var pen = new Pen(Color.White, 1.8f)) {
                    pen.StartCap = LineCap.Round;
                    pen.EndCap = LineCap.Round;
                    e.Graphics.DrawLines(pen, new[] { new PointF(5, y + 8), new PointF(8, y + 11), new PointF(13, y + 5) });
                }
            MacTheme.Text(e.Graphics, Text, Font, new Rectangle(25, 0, Math.Max(1, Width - 25), Height), Enabled ? MacTheme.Ink : MacTheme.Muted);
            if (Focused && ShowFocusCues)
                using (var pen = new Pen(Color.FromArgb(105, 0, 113, 227)))
                using (var p = MacTheme.Round(new RectangleF(0, y - 2, 20, 20), 5))
                    e.Graphics.DrawPath(pen, p);
        }

        protected override void OnCheckedChanged(EventArgs e) { base.OnCheckedChanged(e); Invalidate(); }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
    }

    public sealed class MacGrid : DataGridView {
        protected override void OnCellPainting(DataGridViewCellPaintingEventArgs e) {
            if (e.RowIndex < 0 || e.ColumnIndex < 0 || Columns[e.ColumnIndex].ReadOnly) { base.OnCellPainting(e); return; }
            e.PaintBackground(e.CellBounds, false);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (var p = MacTheme.Round(new RectangleF(e.CellBounds.X + 3, e.CellBounds.Y + 3, e.CellBounds.Width - 6, e.CellBounds.Height - 6), 5)) {
                using (var b = new SolidBrush(MacTheme.Input)) e.Graphics.FillPath(b, p);
                if (CurrentCell != null && CurrentCell.RowIndex == e.RowIndex && CurrentCell.ColumnIndex == e.ColumnIndex && ContainsFocus)
                    using (var pen = new Pen(MacTheme.Accent)) e.Graphics.DrawPath(pen, p);
            }
            e.Paint(e.CellBounds, DataGridViewPaintParts.ContentForeground | DataGridViewPaintParts.ErrorIcon);
            e.Handled = true;
        }

        protected override void OnEditingControlShowing(DataGridViewEditingControlShowingEventArgs e) {
            var text = e.Control as TextBox;
            if (text != null) { text.BorderStyle = BorderStyle.None; text.BackColor = MacTheme.Input; text.ForeColor = MacTheme.Ink; }
            base.OnEditingControlShowing(e);
        }
    }
}
