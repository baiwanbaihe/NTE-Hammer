using System;
using System.Drawing;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace Hammer {
    public sealed class AuctionLogEntry {
        public string Line;
        public long? Total;
        public bool Net, Partial;

        public static string Money(long value) { return value.ToString("#,##0", CultureInfo.InvariantCulture); }
        public static string Signed(long value) { return value.ToString("+#,##0;-#,##0;0", CultureInfo.InvariantCulture); }

        public static AuctionLogEntry Parse(string raw) {
            if (string.IsNullOrEmpty(raw)) return null;
            Match m;
            long a, b;
            if (raw.StartsWith("第", StringComparison.Ordinal)) {
                m = Regex.Match(raw, @"^第\s*(\d+)\s*场开始(?:；.*)?$");
                if (m.Success) return new AuctionLogEntry { Line = "第" + m.Groups[1].Value + "场开始" };
                m = Regex.Match(raw, @"^第(\d+)场,第(\d+)回合--\d+:\d+:\d+$");
                if (m.Success) return new AuctionLogEntry { Line = "第" + m.Groups[1].Value + "场 · 第" + m.Groups[2].Value + "回合" };
            }
            if (raw.StartsWith("出价", StringComparison.Ordinal)) {
                m = Regex.Match(raw, @"^出价(\d+)$");
                if (m.Success && long.TryParse(m.Groups[1].Value, out a)) return new AuctionLogEntry { Line = "出价  " + Money(a) };
            }
            if (raw == "结算 开始下一局") return new AuctionLogEntry { Line = "竞拍结算" };
            if (raw == "结算结果：拍得" || raw == "结算结果：未拍得" || raw == "结算结果：拍得（手动出价未知）" || raw == "结算结果：拍得（成交价未核实）")
                return new AuctionLogEntry { Line = raw };
            if (raw.StartsWith("实际价值", StringComparison.Ordinal)) {
                m = Regex.Match(raw, @"^实际价值(\d+)$");
                if (m.Success && long.TryParse(m.Groups[1].Value, out a)) return new AuctionLogEntry { Line = "结算价值  " + Money(a) };
            }
            if (raw.StartsWith("净盈亏累计", StringComparison.Ordinal)) {
                m = Regex.Match(raw, @"^净盈亏累计(-?\d+)( 部分)?$");
                if (m.Success && long.TryParse(m.Groups[1].Value, out a)) return new AuctionLogEntry { Total = a, Net = true, Partial = m.Groups[2].Success };
            }
            if (raw.StartsWith("本局盈利", StringComparison.Ordinal)) {
                m = Regex.Match(raw, @"^本局盈利(-?\d+)总盈利(-?\d+)$");
                if (m.Success && long.TryParse(m.Groups[1].Value, out a) && long.TryParse(m.Groups[2].Value, out b))
                    return new AuctionLogEntry { Line = "成交差价  " + Signed(a), Total = b };
            }
            return null;
        }
    }

    public sealed class AuctionLogView : UserControl {
        sealed class LogBody : RoundedField {
            public readonly RichTextBox Editor = new RichTextBox {
                ReadOnly = true,
                BorderStyle = BorderStyle.None,
                BackColor = MacTheme.Input,
                ForeColor = MacTheme.Ink,
                DetectUrls = false,
                WordWrap = true,
                ScrollBars = RichTextBoxScrollBars.Vertical,
                TabStop = false,
                ShortcutsEnabled = true,
                MaxLength = int.MaxValue
            };
            public readonly Label Placeholder;

            public LogBody(Font placeholderFont) {
                Placeholder = new Label {
                    Text = "等待启动\n按 F10 或点击下方「开始」，程序将自动接管出价",
                    ForeColor = MacTheme.Subtle,
                    BackColor = MacTheme.Input,
                    TextAlign = ContentAlignment.MiddleCenter,
                    Font = placeholderFont
                };
                Controls.Add(Editor);
                Controls.Add(Placeholder);
                Placeholder.BringToFront();
            }

            public void HidePlaceholder() {
                if (Placeholder.Visible) Placeholder.Visible = false;
            }

            protected override void OnLayout(LayoutEventArgs e) {
                base.OnLayout(e);
                int padX = MacTheme.ScalePx(this, 12);
                int padY = MacTheme.ScalePx(this, 10);
                var inner = new Rectangle(padX, padY, Math.Max(1, Width - padX * 2), Math.Max(1, Height - padY * 2));
                if (Editor != null) Editor.Bounds = inner;
                if (Placeholder != null) Placeholder.Bounds = inner;
            }

            protected override void OnFontChanged(EventArgs e) {
                base.OnFontChanged(e);
                if (Editor != null) Editor.Font = Font;
            }
        }

        readonly Panel headerBar;
        readonly Label titleLabel;
        readonly StatusBadge totalBadge;
        readonly LogBody body;
        readonly ToolTip hint = new ToolTip();
        readonly Font titleFont = new Font("Microsoft YaHei UI", 9f, FontStyle.Bold);
        readonly Font badgeFont = new Font("Microsoft YaHei UI", 8.4f, FontStyle.Bold);
        readonly Font lineFont = new Font("Microsoft YaHei UI", 8.9f);
        readonly Font boldLineFont = new Font("Microsoft YaHei UI", 8.9f, FontStyle.Bold);
        public long TotalProfit { get; private set; }
        bool hasNetTotal;

        public string DisplayText { get { return body.Editor.Text; } }

        public AuctionLogView() {
            BackColor = MacTheme.Surface;
            Dock = DockStyle.Fill;
            Margin = Padding.Empty;

            var layout = new BufferedTableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Margin = Padding.Empty, BackColor = MacTheme.Surface };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            Controls.Add(layout);

            headerBar = new Panel { Dock = DockStyle.Fill, BackColor = MacTheme.Surface, Margin = new Padding(0, 0, 0, 6) };
            titleLabel = new Label {
                Text = "竞拍日志",
                AutoSize = false,
                TextAlign = ContentAlignment.MiddleLeft,
                ForeColor = MacTheme.Muted,
                BackColor = MacTheme.Surface,
                Font = titleFont
            };
            totalBadge = new StatusBadge {
                Height = 24,
                Width = 118,
                Font = badgeFont
            };
            headerBar.Controls.Add(titleLabel);
            headerBar.Controls.Add(totalBadge);
            headerBar.Layout += (o, e) => LayoutHeader();
            layout.Controls.Add(headerBar, 0, 0);

            body = new LogBody(lineFont) { Dock = DockStyle.Fill, Margin = Padding.Empty, Font = lineFont };
            layout.Controls.Add(body, 0, 1);
            UpdateTotal(0);
        }

        void LayoutHeader() {
            int w = headerBar.ClientSize.Width;
            int h = headerBar.ClientSize.Height;
            if (w <= 0 || h <= 0) return;
            int minTitle = MacTheme.ScalePx(this, 72);
            int gap = MacTheme.ScalePx(this, 8);
            int bw = Math.Min(totalBadge.Width, Math.Max(MacTheme.ScalePx(this, 96), w - minTitle - gap));
            int bh = Math.Min(totalBadge.MeasurePreferredHeight(), h);
            totalBadge.Bounds = new Rectangle(Math.Max(0, w - bw), Math.Max(0, (h - bh) / 2), bw, bh);
            titleLabel.Bounds = new Rectangle(0, 0, Math.Max(minTitle, totalBadge.Left - gap), h);
        }

        void UpdateTotal(long value, bool partial = false) {
            TotalProfit = value;
            string text = "总盈亏  " + AuctionLogEntry.Signed(value) + (partial ? " *" : "");
            Color fg = value > 0 ? MacTheme.Success : value < 0 ? MacTheme.Error : MacTheme.Muted;
            Color bg = value > 0 ? MacTheme.SuccessSoft : value < 0 ? MacTheme.ErrorSoft : MacTheme.Light;
            totalBadge.SetAppearance(text, bg, fg, false);
            int pref = totalBadge.MeasurePreferredWidth();
            totalBadge.Width = Math.Max(MacTheme.ScalePx(this, 114), pref);
            LayoutHeader();
            hint.SetToolTip(totalBadge, text + "\n累计成交差价、果盘奖励，扣除实际仪器支出和入场门票。"
                + (partial ? "\n有金额未核实，当前仅累计已记账收支。" : ""));
        }

        public void Append(AuctionLogEntry entry) {
            if (entry == null) return;
            if (entry.Total.HasValue && (entry.Net || !hasNetTotal)) UpdateTotal(entry.Total.Value, entry.Partial);
            hasNetTotal |= entry.Net;
            if (string.IsNullOrEmpty(entry.Line)) return;

            body.HidePlaceholder();
            var editor = body.Editor;
            int selection = editor.SelectionStart, length = editor.SelectionLength;
            bool reviewing = length > 0;

            Color color = MacTheme.Ink;
            Font font = lineFont;
            string line = entry.Line;
            if (line.StartsWith("第", StringComparison.Ordinal) && line.EndsWith("开始", StringComparison.Ordinal)) {
                color = MacTheme.Accent;
                font = boldLineFont;
            } else if (line.StartsWith("第", StringComparison.Ordinal) || line == "竞拍结算") {
                color = MacTheme.Muted;
            } else if (line.StartsWith("出价", StringComparison.Ordinal)) {
                color = MacTheme.Ink;
                font = boldLineFont;
            } else if (line.StartsWith("成交差价  +", StringComparison.Ordinal) || line == "结算结果：拍得") {
                color = MacTheme.Success;
                font = boldLineFont;
            } else if (line.StartsWith("成交差价  -", StringComparison.Ordinal)) {
                color = MacTheme.Error;
                font = boldLineFont;
            }

            editor.SelectionStart = editor.TextLength;
            editor.SelectionLength = 0;
            editor.SelectionColor = color;
            editor.SelectionFont = font;
            editor.AppendText(line + Environment.NewLine);
            editor.SelectionColor = MacTheme.Ink;
            editor.SelectionFont = lineFont;

            if (reviewing) {
                editor.Select(Math.Min(selection, editor.TextLength), Math.Min(length, Math.Max(0, editor.TextLength - selection)));
            } else {
                editor.SelectionStart = editor.TextLength;
                editor.ScrollToCaret();
            }
        }

        protected override void Dispose(bool disposing) {
            if (disposing) {
                hint.Dispose();
                titleFont.Dispose();
                badgeFont.Dispose();
                lineFont.Dispose();
                boldLineFont.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
