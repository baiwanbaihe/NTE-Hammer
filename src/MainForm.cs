using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Hammer {
    public sealed class MainForm : Form {
        public static bool RenderOnly;
        readonly string root;
        readonly PreferencesStore preferences;
        readonly Lazy<PatternLibrary> library;
        readonly TelemetryUploader telemetry;
        readonly Dictionary<string, MacNumberField> numbers = new Dictionary<string, MacNumberField>();
        readonly List<IDisposable> ownedResources = new List<IDisposable>();
        readonly ToolTip hints = new ToolTip();

        enum SettingsRoute { Main, SettingsHome, SettingsScreenshots }

        MacTextField instruments, screenshotDirField;
        MacToggleSwitch saveScreenshots, saveWonShot, saveHighValueShot, saveFruitShot;
        SettingsIconButton settingsButton;
        SettingsNavRow navScreenshotsRow;
        Panel contentHost;
        BufferedTableLayoutPanel mainView, settingsHomeView, screenshotSettingsView;
        StatusBadge screenshotModeBadge, screenshotMasterBadge;
        ActionButton start, stop, backFromSettingsHome, backFromScreenshotSettings, browseScreenshotDir, openScreenshotDir, resetScreenshotDir;
        Panel statusHost;
        StatusBadge statusPill;
        Label saved, privacyNote;
        GlobalKeyListener stopKey;
        AuctionLogView auctionLog;
        CancellationTokenSource cancel;
        Task worker;
        string customScreenshotDir = "";
        int runGeneration;
        bool isRunning;
        SettingsRoute currentRoute = SettingsRoute.Main;
        bool loading = true, saving, closing, shutdownStarted, readyToClose;
        long appNet;
        bool appProfitIncomplete;
        int errorCount;
        string activity = "就绪", lastError;
        Icon ownedIcon;

        public MainForm(string directory, bool modelControlled = true) {
            root = directory;
            preferences = new PreferencesStore(root, true);
            library = new Lazy<PatternLibrary>(() => new PatternLibrary(root), LazyThreadSafetyMode.ExecutionAndPublication);
            if (!RenderOnly) telemetry = new TelemetryUploader(root, RunLog.Write);

            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            DoubleBuffered = true;
            KeyPreview = true;

            Text = "即刻落槌";
            ClientSize = new Size(864, 600);
            MinimumSize = new Size(768, 560);
            StartPosition = FormStartPosition.CenterScreen;
            AutoScaleMode = AutoScaleMode.Dpi;
            Font = TrackFont(new Font("Microsoft YaHei UI", 9.5f));
            BackColor = MacTheme.Background;
            ForeColor = MacTheme.Ink;
            LoadWindowIcon();

            var page = new BufferedTableLayoutPanel {
                Dock = DockStyle.Fill,
                Padding = new Padding(20, 18, 20, 16),
                ColumnCount = 1,
                RowCount = 2,
                BackColor = MacTheme.Background
            };
            page.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            page.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            page.RowStyles.Add(new RowStyle(SizeType.Absolute, 58));
            Controls.Add(page);

            contentHost = new Panel { Dock = DockStyle.Fill, BackColor = MacTheme.Background, Margin = Padding.Empty };
            page.Controls.Add(contentHost, 0, 0);

            mainView = new BufferedTableLayoutPanel {
                Dock = DockStyle.Fill,
                ColumnCount = 2,
                RowCount = 1,
                BackColor = MacTheme.Background,
                Margin = Padding.Empty
            };
            mainView.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 46));
            mainView.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 54));
            mainView.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            contentHost.Controls.Add(mainView);

            var flow = Card(mainView, 0, "竞拍设置", null, null);
            settingsButton = new SettingsIconButton { Size = new Size(30, 30) };
            settingsButton.Click += (o, e) => NavigateTo(SettingsRoute.SettingsHome);
            hints.SetToolTip(settingsButton, "设置");
            var logCard = Card(mainView, 1, "自动出价", null, settingsButton);

            AddText(flow, "仪器顺序", "每轮对应 1 位数字（1–5 为初始从上到下序号，如 42），填 0 不使用", out instruments, 34);
            hints.SetToolTip(instruments, "0：不用；4：第1轮用初始第4件；42：第1轮用初始第4件，第2轮用初始第2件");
            AddNumber(flow, "SellBelow", "整仓出售门槛", "低于此估值时自动整仓出售，高于出售除红之外所有", 999999999, 34);
            AddNumber(flow, "MaxSessions", "完成局数", "0 表示不限局数，持续运行至手动停止", 999999, 20);
            AddScreenshotToggle(flow);
            Add(flow, new Panel { BackColor = MacTheme.Surface, Margin = Padding.Empty }, -1);
            Add(flow, BuildQuickGuide(), 82);

            auctionLog = new AuctionLogView();
            Add(logCard, auctionLog, -1);

            settingsHomeView = BuildSettingsHomeView();
            settingsHomeView.Visible = false;
            contentHost.Controls.Add(settingsHomeView);

            screenshotSettingsView = BuildScreenshotSettingsView();
            screenshotSettingsView.Visible = false;
            contentHost.Controls.Add(screenshotSettingsView);

            var footer = BuildFooter();
            page.Controls.Add(footer, 0, 1);

            LoadUi(preferences.Snapshot());
            WireSave();
            loading = false;
            if (!RenderOnly) Persist(false);
            UpdateStatus();

            KeyDown += (o, e) => {
                if (e.KeyCode == Keys.Escape && currentRoute != SettingsRoute.Main) {
                    NavigateBack();
                    e.Handled = true;
                }
            };
            FormClosing += OnFormClosingSafe;
            FormClosed += (o, e) => {
                if (stopKey != null) { stopKey.Dispose(); stopKey = null; }
                if (cancel != null) { cancel.Dispose(); cancel = null; }
                if (telemetry != null) telemetry.Dispose();
                hints.Dispose();
            };
        }

        Font TrackFont(Font font) {
            ownedResources.Add(font);
            return font;
        }

        void OnFormClosingSafe(object sender, FormClosingEventArgs e) {
            if (RenderOnly || readyToClose) return;

            // Emergency stop always executes first before any disk I/O or shutdown drain.
            closing = true;
            StopRun();

            if (shutdownStarted) {
                e.Cancel = true;
                return;
            }
            shutdownStarted = true;

            // Cancel the first close so the worker can finish ObserveEnd/Flush and
            // TelemetryUploader can persist the final auction without blocking the UI thread.
            e.Cancel = true;
            start.Enabled = false;
            stop.Enabled = false;
            var activeWorker = worker;
            if (!RenderOnly) {
                try { Persist(false); } catch { }
            }

            Task.Run(() => {
                if (activeWorker != null) {
                    try { activeWorker.Wait(2000); } catch { }
                }
                if (telemetry != null) {
                    try { telemetry.StopAndDrain(1500); } catch { }
                }
                try {
                    if (!IsDisposed && IsHandleCreated) {
                        BeginInvoke((Action)(() => {
                            readyToClose = true;
                            Close();
                        }));
                    }
                } catch { }
            });
        }

        void LoadWindowIcon() {
            try {
                using (var stream = EmbeddedAssets.OpenResource("Hammer.Assets.app.ico")) {
                    if (stream != null) {
                        ownedIcon = new Icon(stream);
                        Icon = ownedIcon;
                        return;
                    }
                }
            } catch { }
            try {
                ownedIcon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
                if (ownedIcon != null) Icon = ownedIcon;
            } catch { }
        }

        Panel BuildQuickGuide() {
            var box = new InfoPanel { Dock = DockStyle.Fill, Margin = new Padding(0, 6, 0, 0), Padding = new Padding(12, 8, 12, 8) };
            var stack = new BufferedTableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, BackColor = MacTheme.Input, Margin = Padding.Empty };
            stack.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            stack.RowStyles.Add(new RowStyle(SizeType.Percent, 34));
            stack.RowStyles.Add(new RowStyle(SizeType.Percent, 33));
            stack.RowStyles.Add(new RowStyle(SizeType.Percent, 33));

            stack.Controls.Add(new Label {
                Text = "目前仅适配真珠场，根据估价动态调整出价",
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleLeft,
                AutoEllipsis = true,
                ForeColor = MacTheme.Muted,
                BackColor = MacTheme.Input,
                Font = TrackFont(new Font(Font.FontFamily, 8.1f))
            }, 0, 0);
            stack.Controls.Add(new Label {
                Text = "请将《异环》设为 1920×1080 窗口",
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleLeft,
                AutoEllipsis = true,
                ForeColor = MacTheme.Muted,
                BackColor = MacTheme.Input,
                Font = TrackFont(new Font(Font.FontFamily, 8.1f))
            }, 0, 1);
            stack.Controls.Add(new Label {
                Text = "全局快捷键：F10 开始 · F12 停止",
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleLeft,
                AutoEllipsis = true,
                ForeColor = MacTheme.Subtle,
                BackColor = MacTheme.Input,
                Font = TrackFont(new Font(Font.FontFamily, 8.1f))
            }, 0, 2);

            box.Controls.Add(stack);
            return box;
        }

        TableLayoutPanel BuildFooter() {
            var footer = new BufferedTableLayoutPanel {
                Dock = DockStyle.Fill,
                ColumnCount = 4,
                RowCount = 1,
                Margin = new Padding(2, 14, 2, 0),
                BackColor = MacTheme.Background
            };
            footer.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 130));
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 110));
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 236));

            var buttonFont = TrackFont(new Font("Microsoft YaHei UI", 9.75f, FontStyle.Bold));
            start = new ActionButton { Text = "开始  F10", Primary = true, Font = buttonFont, Dock = DockStyle.Fill, Margin = new Padding(0, 2, 10, 2) };
            stop = new ActionButton { Text = "停止  F12", Font = buttonFont, Dock = DockStyle.Fill, Margin = new Padding(0, 2, 14, 2), Enabled = false };
            start.Click += (o, e) => Safe(StartRun);
            stop.Click += (o, e) => StopRun();

            statusHost = new Panel { Dock = DockStyle.Fill, BackColor = MacTheme.Background, Margin = Padding.Empty };
            statusPill = new StatusBadge { Height = 26, Width = 104, Font = TrackFont(new Font(Font.FontFamily, 8.4f, FontStyle.Bold)) };
            statusHost.Controls.Add(statusPill);
            statusHost.Layout += (o, e) => LayoutStatusPill();

            var meta = new BufferedTableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, BackColor = MacTheme.Background, Margin = Padding.Empty };
            meta.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            meta.RowStyles.Add(new RowStyle(SizeType.Percent, 52));
            meta.RowStyles.Add(new RowStyle(SizeType.Percent, 48));

            saved = new Label {
                Text = "参数自动保存",
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.BottomRight,
                AutoEllipsis = true,
                ForeColor = MacTheme.Accent,
                Font = TrackFont(new Font(Font.FontFamily, 8.6f))
            };
            privacyNote = new Label {
                Text = "匿名回传脱敏对局数值用于优化程序",
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.TopRight,
                AutoEllipsis = true,
                ForeColor = MacTheme.Subtle,
                Font = TrackFont(new Font(Font.FontFamily, 7.8f))
            };
            hints.SetToolTip(privacyNote, "后台静默上报匿名结构化竞拍数值以持续优化出价程序，不含玩家昵称、账号或任何截图。");
            meta.Controls.Add(saved, 0, 0);
            meta.Controls.Add(privacyNote, 0, 1);

            footer.Controls.Add(start, 0, 0);
            footer.Controls.Add(stop, 1, 0);
            footer.Controls.Add(statusHost, 2, 0);
            footer.Controls.Add(meta, 3, 0);
            return footer;
        }

        void LayoutStatusPill() {
            if (statusHost == null || statusPill == null) return;
            int h = statusHost.ClientSize.Height;
            int w = statusHost.ClientSize.Width;
            if (h <= 0 || w <= 0) return;
            int ph = Math.Min(statusPill.MeasurePreferredHeight(), h);
            int pw = Math.Min(statusPill.Width, Math.Max(MacTheme.ScalePx(this, 72), w - 4));
            statusPill.Bounds = new Rectangle(0, Math.Max(0, (h - ph) / 2), pw, ph);
        }

        TableLayoutPanel Card(TableLayoutPanel page, int col, string title, string badgeText, Control trailingAction) {
            var card = new SurfaceCard { Dock = DockStyle.Fill, Margin = new Padding(col == 0 ? 0 : 7, 0, col == page.ColumnCount - 1 ? 0 : 7, 0) };
            page.Controls.Add(card, col, 0);
            var body = new BufferedTableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 0, BackColor = MacTheme.Surface, Margin = Padding.Empty };
            body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            card.Controls.Add(body);

            var header = new Panel { Dock = DockStyle.Fill, BackColor = MacTheme.Surface, Margin = Padding.Empty };
            var titleLabel = new Label {
                Text = title,
                AutoSize = false,
                TextAlign = ContentAlignment.MiddleLeft,
                ForeColor = MacTheme.Ink,
                BackColor = MacTheme.Surface,
                Font = TrackFont(new Font(Font.FontFamily, 13f, FontStyle.Bold))
            };
            header.Controls.Add(titleLabel);

            StatusBadge badge = null;
            if (badgeText != null) {
                badge = new StatusBadge { Font = TrackFont(new Font(Font.FontFamily, 7.8f, FontStyle.Bold)) };
                badge.SetAppearance(badgeText, MacTheme.AccentSoft, MacTheme.Accent, false);
                badge.Width = Math.Max(MacTheme.ScalePx(this, 56), badge.MeasurePreferredWidth());
                header.Controls.Add(badge);
            }
            if (trailingAction != null) header.Controls.Add(trailingAction);

            header.Layout += (o, e) => {
                int w = header.ClientSize.Width;
                int h = header.ClientSize.Height;
                if (w <= 0 || h <= 0) return;
                int rightEdge = w;
                if (trailingAction != null) {
                    int tw = MacTheme.ScalePx(this, 30);
                    int th = Math.Min(MacTheme.ScalePx(this, 30), h);
                    trailingAction.Bounds = new Rectangle(Math.Max(0, rightEdge - tw), Math.Max(0, (h - th) / 2), tw, th);
                    rightEdge = trailingAction.Left - MacTheme.ScalePx(this, 6);
                }
                if (badge != null) {
                    int bw = Math.Min(badge.Width, Math.Max(MacTheme.ScalePx(this, 48), rightEdge - MacTheme.ScalePx(this, 90)));
                    int bh = Math.Min(badge.MeasurePreferredHeight(), h);
                    badge.Bounds = new Rectangle(Math.Max(0, rightEdge - bw), Math.Max(0, (h - bh) / 2), bw, bh);
                    titleLabel.Bounds = new Rectangle(0, 0, Math.Max(MacTheme.ScalePx(this, 60), badge.Left - MacTheme.ScalePx(this, 8)), h);
                } else {
                    titleLabel.Bounds = new Rectangle(0, 0, Math.Max(MacTheme.ScalePx(this, 60), rightEdge), h);
                }
            };

            Add(body, header, 34);
            var dividerHost = new Panel { Dock = DockStyle.Fill, BackColor = MacTheme.Surface, Margin = Padding.Empty };
            var dividerLine = new Panel { Dock = DockStyle.Top, Height = 1, BackColor = MacTheme.Hairline };
            dividerHost.Padding = new Padding(0, 6, 0, 8);
            dividerHost.Controls.Add(dividerLine);
            Add(body, dividerHost, 15);
            return body;
        }

        BufferedTableLayoutPanel CreateSettingsShell(string breadcrumbText, out ActionButton backButton, Action onBack, StatusBadge trailingBadge = null) {
            var container = new BufferedTableLayoutPanel {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 1,
                BackColor = MacTheme.Background,
                Margin = Padding.Empty
            };
            container.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            container.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

            var card = new SurfaceCard { Dock = DockStyle.Fill, Margin = Padding.Empty };
            container.Controls.Add(card, 0, 0);

            var body = new BufferedTableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 0, BackColor = MacTheme.Surface, Margin = Padding.Empty };
            body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            card.Controls.Add(body);

            var header = new Panel { Dock = DockStyle.Fill, BackColor = MacTheme.Surface, Margin = Padding.Empty };
            backButton = new ActionButton {
                Text = "← 返回",
                Font = TrackFont(new Font(Font.FontFamily, 8.8f, FontStyle.Bold))
            };
            var backRef = backButton;
            backButton.Click += (o, e) => onBack();

            var breadcrumb = new Label {
                Text = breadcrumbText,
                AutoSize = false,
                TextAlign = ContentAlignment.MiddleLeft,
                ForeColor = MacTheme.Ink,
                BackColor = MacTheme.Surface,
                Font = TrackFont(new Font(Font.FontFamily, 12.2f, FontStyle.Bold))
            };
            header.Controls.Add(backButton);
            header.Controls.Add(breadcrumb);
            if (trailingBadge != null) header.Controls.Add(trailingBadge);
            header.Layout += (o, e) => {
                int w = header.ClientSize.Width;
                int h = header.ClientSize.Height;
                if (w <= 0 || h <= 0) return;
                int bw = MacTheme.ScalePx(this, 82);
                int bh = Math.Min(MacTheme.ScalePx(this, 30), h);
                backRef.Bounds = new Rectangle(0, Math.Max(0, (h - bh) / 2), bw, bh);
                int gap = MacTheme.ScalePx(this, 14);
                int rightEdge = w;
                if (trailingBadge != null) {
                    int desired = Math.Max(trailingBadge.Width, trailingBadge.MeasurePreferredWidth() + MacTheme.ScalePx(this, 14));
                    int tw = Math.Min(desired, Math.Max(MacTheme.ScalePx(this, 118), w - bw - gap - MacTheme.ScalePx(this, 120)));
                    int th = Math.Min(trailingBadge.MeasurePreferredHeight(), h);
                    trailingBadge.Bounds = new Rectangle(Math.Max(0, rightEdge - tw), Math.Max(0, (h - th) / 2), tw, th);
                    rightEdge = trailingBadge.Left - MacTheme.ScalePx(this, 10);
                }
                breadcrumb.Bounds = new Rectangle(bw + gap, 0, Math.Max(60, rightEdge - bw - gap), h);
            };
            Add(body, header, 36);

            var dividerHost = new Panel { Dock = DockStyle.Fill, BackColor = MacTheme.Surface, Margin = Padding.Empty };
            var dividerLine = new Panel { Dock = DockStyle.Top, Height = 1, BackColor = MacTheme.Hairline };
            dividerHost.Padding = new Padding(0, 6, 0, 10);
            dividerHost.Controls.Add(dividerLine);
            Add(body, dividerHost, 17);

            container.Tag = body;
            return container;
        }

        BufferedTableLayoutPanel BuildSettingsHomeView() {
            var container = CreateSettingsShell("设置", out backFromSettingsHome, () => NavigateTo(SettingsRoute.Main));
            var body = (BufferedTableLayoutPanel)container.Tag;

            navScreenshotsRow = new SettingsNavRow {
                Title = "结算截图",
                Subtitle = "配置截图存储目录，并分别控制拍得、超千万与果盘截图开关",
                Margin = new Padding(0, 4, 0, 10)
            };
            navScreenshotsRow.Click += (o, e) => NavigateTo(SettingsRoute.SettingsScreenshots);
            Add(body, navScreenshotsRow, 76);

            Add(body, new Panel { BackColor = MacTheme.Surface, Margin = Padding.Empty }, -1);
            return container;
        }

        Panel BuildCategorySwitchRow(string title, string caption, out MacToggleSwitch toggle, bool showDivider) {
            var row = new Panel { Dock = DockStyle.Fill, BackColor = MacTheme.Input, Margin = Padding.Empty };
            var titleLabel = new Label {
                Text = title,
                AutoSize = false,
                TextAlign = ContentAlignment.BottomLeft,
                ForeColor = MacTheme.Ink,
                BackColor = MacTheme.Input,
                Font = TrackFont(new Font(Font.FontFamily, 9.1f, FontStyle.Bold))
            };
            var descLabel = new Label {
                Text = caption,
                AutoSize = false,
                TextAlign = ContentAlignment.TopLeft,
                AutoEllipsis = true,
                ForeColor = MacTheme.Subtle,
                BackColor = MacTheme.Input,
                Font = TrackFont(new Font(Font.FontFamily, 7.9f))
            };
            toggle = new MacToggleSwitch { AccessibleName = title + "开关" };
            var toggleRef = toggle;
            Panel line = null;
            if (showDivider) {
                line = new Panel { BackColor = MacTheme.Hairline };
                row.Controls.Add(line);
            }
            row.Controls.Add(titleLabel);
            row.Controls.Add(descLabel);
            row.Controls.Add(toggle);
            row.Layout += (o, e) => {
                int w = row.ClientSize.Width;
                int h = row.ClientSize.Height;
                if (w <= 0 || h <= 0) return;
                int sw = MacTheme.ScalePx(this, 44);
                int sh = MacTheme.ScalePx(this, 26);
                int textW = Math.Max(80, w - sw - MacTheme.ScalePx(this, 12));
                int topH = Math.Max(16, (h - 2) / 2);
                titleLabel.Bounds = new Rectangle(0, 0, textW, topH);
                descLabel.Bounds = new Rectangle(0, topH, textW, Math.Max(14, h - topH - 2));
                toggleRef.Bounds = new Rectangle(Math.Max(0, w - sw), Math.Max(0, (h - sh) / 2), sw, sh);
                if (line != null) line.Bounds = new Rectangle(0, h - 1, w, 1);
            };
            return row;
        }

        BufferedTableLayoutPanel BuildScreenshotSettingsView() {
            screenshotMasterBadge = new StatusBadge {
                Height = 24,
                Width = 96,
                Font = TrackFont(new Font(Font.FontFamily, 7.9f, FontStyle.Bold))
            };
            var container = CreateSettingsShell("设置  /  结算截图", out backFromScreenshotSettings, () => NavigateTo(SettingsRoute.SettingsHome), screenshotMasterBadge);
            var body = (BufferedTableLayoutPanel)container.Tag;

            var dirCard = new InfoPanel { Dock = DockStyle.Fill, Padding = new Padding(16, 12, 16, 12), Margin = new Padding(0, 0, 0, 10) };
            var dirSection = new BufferedTableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, BackColor = MacTheme.Input, Margin = Padding.Empty };
            dirSection.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            dirSection.RowStyles.Add(new RowStyle(SizeType.Absolute, 24));
            dirSection.RowStyles.Add(new RowStyle(SizeType.Absolute, 22));
            dirSection.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
            dirSection.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));

            var titleRow = new Panel { Dock = DockStyle.Fill, BackColor = MacTheme.Input, Margin = Padding.Empty };
            var secTitle = new Label {
                Text = "截图存储目录",
                AutoSize = false,
                TextAlign = ContentAlignment.MiddleLeft,
                ForeColor = MacTheme.Ink,
                BackColor = MacTheme.Input,
                Font = TrackFont(new Font(Font.FontFamily, 9.8f, FontStyle.Bold))
            };
            screenshotModeBadge = new StatusBadge {
                Height = 22,
                Width = 82,
                Font = TrackFont(new Font(Font.FontFamily, 7.8f, FontStyle.Bold))
            };
            titleRow.Controls.Add(secTitle);
            titleRow.Controls.Add(screenshotModeBadge);
            titleRow.Layout += (o, e) => {
                int w = titleRow.ClientSize.Width;
                int h = titleRow.ClientSize.Height;
                if (w <= 0 || h <= 0) return;
                int bw = Math.Min(screenshotModeBadge.Width, Math.Max(MacTheme.ScalePx(this, 64), w - MacTheme.ScalePx(this, 110)));
                int bh = Math.Min(screenshotModeBadge.MeasurePreferredHeight(), h);
                screenshotModeBadge.Bounds = new Rectangle(Math.Max(0, w - bw), Math.Max(0, (h - bh) / 2), bw, bh);
                secTitle.Bounds = new Rectangle(0, 0, Math.Max(80, screenshotModeBadge.Left - MacTheme.ScalePx(this, 8)), h);
            };
            dirSection.Controls.Add(titleRow, 0, 0);

            var secDesc = new Label {
                Text = "默认保存在系统「图片\\HammerShots」，可随时切换为自定义文件夹",
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleLeft,
                AutoEllipsis = true,
                ForeColor = MacTheme.Muted,
                BackColor = MacTheme.Input,
                Font = TrackFont(new Font(Font.FontFamily, 8.1f))
            };
            dirSection.Controls.Add(secDesc, 0, 1);

            screenshotDirField = new MacTextField {
                Dock = DockStyle.Fill,
                Margin = new Padding(0, 3, 0, 3),
                ReadOnly = true,
                AccessibleName = "结算截图存储目录"
            };
            dirSection.Controls.Add(screenshotDirField, 0, 2);

            var actions = new BufferedTableLayoutPanel {
                Dock = DockStyle.Fill,
                ColumnCount = 4,
                RowCount = 1,
                BackColor = MacTheme.Input,
                Margin = new Padding(0, 4, 0, 0)
            };
            actions.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            actions.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 110));
            actions.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 110));
            actions.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 110));
            actions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

            var actionFont = TrackFont(new Font(Font.FontFamily, 8.7f, FontStyle.Bold));
            browseScreenshotDir = new ActionButton { Text = "更改目录", Primary = true, Font = actionFont, Dock = DockStyle.Fill, Margin = new Padding(0, 0, 10, 0) };
            openScreenshotDir = new ActionButton { Text = "打开目录", Font = actionFont, Dock = DockStyle.Fill, Margin = new Padding(0, 0, 10, 0) };
            resetScreenshotDir = new ActionButton { Text = "恢复默认", Font = actionFont, Dock = DockStyle.Fill, Margin = Padding.Empty };

            browseScreenshotDir.Click += (o, e) => Safe(BrowseScreenshotDirectory);
            openScreenshotDir.Click += (o, e) => Safe(OpenScreenshotFolder);
            resetScreenshotDir.Click += (o, e) => Safe(ResetScreenshotDirectory);

            actions.Controls.Add(browseScreenshotDir, 0, 0);
            actions.Controls.Add(openScreenshotDir, 1, 0);
            actions.Controls.Add(resetScreenshotDir, 2, 0);
            actions.Controls.Add(new Panel { Dock = DockStyle.Fill, BackColor = MacTheme.Input, Margin = Padding.Empty }, 3, 0);
            dirSection.Controls.Add(actions, 0, 3);

            dirCard.Controls.Add(dirSection);
            Add(body, dirCard, 166);

            var catCard = new InfoPanel { Dock = DockStyle.Fill, Padding = new Padding(16, 12, 16, 10), Margin = Padding.Empty };
            var catSection = new BufferedTableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, BackColor = MacTheme.Input, Margin = Padding.Empty };
            catSection.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            catSection.RowStyles.Add(new RowStyle(SizeType.Absolute, 24));
            catSection.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));
            catSection.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));
            catSection.RowStyles.Add(new RowStyle(SizeType.Absolute, 46));

            var catHeader = new Label {
                Text = "截图类别（需开启主页「结算截图」总开关后生效）",
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleLeft,
                AutoEllipsis = true,
                ForeColor = MacTheme.Ink,
                BackColor = MacTheme.Input,
                Font = TrackFont(new Font(Font.FontFamily, 9.4f, FontStyle.Bold))
            };
            catSection.Controls.Add(catHeader, 0, 0);
            catSection.Controls.Add(BuildCategorySwitchRow("拍得截图", "拍得整仓时自动保存 hammer_win 命名 JPG 整窗截图", out saveWonShot, true), 0, 1);
            catSection.Controls.Add(BuildCategorySwitchRow("超千万截图", "结算估值 ≥ 1,000 万（含未拍得）时自动保存 hammer_10m 命名 JPG 整窗截图", out saveHighValueShot, true), 0, 2);
            catSection.Controls.Add(BuildCategorySwitchRow("果盘截图", "结算果盘奖励 > 100 万时自动保存 hammer_bonus 命名 JPG 整窗截图", out saveFruitShot, false), 0, 3);

            catCard.Controls.Add(catSection);
            Add(body, catCard, 196);
            Add(body, new Panel { BackColor = MacTheme.Surface, Margin = Padding.Empty }, -1);
            return container;
        }

        void NavigateTo(SettingsRoute route) {
            currentRoute = route;
            if (mainView != null) mainView.Visible = route == SettingsRoute.Main;
            if (settingsHomeView != null) settingsHomeView.Visible = route == SettingsRoute.SettingsHome;
            if (screenshotSettingsView != null) screenshotSettingsView.Visible = route == SettingsRoute.SettingsScreenshots;
            if (settingsButton != null) settingsButton.Active = route != SettingsRoute.Main;
            RefreshSettingsSummaryUi();

            Control activeView = route == SettingsRoute.Main ? (Control)mainView
                : route == SettingsRoute.SettingsHome ? settingsHomeView
                : screenshotSettingsView;
            if (activeView != null) activeView.BringToFront();
            PerformLayout();
            Invalidate(true);
        }

        void NavigateBack() {
            if (currentRoute == SettingsRoute.SettingsScreenshots)
                NavigateTo(SettingsRoute.SettingsHome);
            else
                NavigateTo(SettingsRoute.Main);
        }

        void RefreshSettingsSummaryUi() {
            RefreshScreenshotDirUi();
            bool masterOn = saveScreenshots != null && saveScreenshots.Checked;
            int enabledCount = (saveWonShot != null && saveWonShot.Checked ? 1 : 0)
                + (saveHighValueShot != null && saveHighValueShot.Checked ? 1 : 0)
                + (saveFruitShot != null && saveFruitShot.Checked ? 1 : 0);

            if (navScreenshotsRow != null) {
                if (masterOn) navScreenshotsRow.SetStatus("已开启 · " + enabledCount + "/3 项", MacTheme.Success);
                else navScreenshotsRow.SetStatus("未开启", MacTheme.Subtle);
            }
            if (screenshotMasterBadge != null) {
                screenshotMasterBadge.SetAppearance(
                    masterOn ? "总开关已开启" : "总开关未开启",
                    masterOn ? MacTheme.SuccessSoft : MacTheme.Light,
                    masterOn ? MacTheme.Success : MacTheme.Muted,
                    masterOn);
                screenshotMasterBadge.Width = Math.Max(MacTheme.ScalePx(this, 118), screenshotMasterBadge.MeasurePreferredWidth() + MacTheme.ScalePx(this, 14));
                if (screenshotMasterBadge.Parent != null) screenshotMasterBadge.Parent.PerformLayout();
            }
        }

        void RefreshScreenshotDirUi() {
            if (screenshotDirField == null) return;
            bool isCustom = !string.IsNullOrWhiteSpace(customScreenshotDir);
            string resolved = isCustom ? customScreenshotDir.Trim() : AppPaths.DefaultScreenshotDir(root);
            screenshotDirField.Text = resolved;
            hints.SetToolTip(screenshotDirField, resolved);
            if (screenshotModeBadge != null) {
                screenshotModeBadge.SetAppearance(
                    isCustom ? "自定义目录" : "默认目录",
                    isCustom ? MacTheme.AccentSoft : MacTheme.Light,
                    isCustom ? MacTheme.Accent : MacTheme.Muted,
                    false);
                screenshotModeBadge.Width = Math.Max(MacTheme.ScalePx(this, 74), screenshotModeBadge.MeasurePreferredWidth());
                if (screenshotModeBadge.Parent != null) screenshotModeBadge.Parent.PerformLayout();
            }
            if (resetScreenshotDir != null) resetScreenshotDir.Enabled = isCustom;
        }

        void BrowseScreenshotDirectory() {
            string current = string.IsNullOrWhiteSpace(customScreenshotDir)
                ? AppPaths.DefaultScreenshotDir(root)
                : customScreenshotDir.Trim();
            using (var dialog = new FolderBrowserDialog {
                Description = "选择结算截图存储文件夹",
                ShowNewFolderButton = true
            }) {
                if (Directory.Exists(current)) dialog.SelectedPath = current;
                if (dialog.ShowDialog(this) != DialogResult.OK || string.IsNullOrWhiteSpace(dialog.SelectedPath)) return;
                customScreenshotDir = Path.GetFullPath(dialog.SelectedPath.Trim());
                RefreshScreenshotDirUi();
                Persist(true);
            }
        }

        void ResetScreenshotDirectory() {
            if (string.IsNullOrWhiteSpace(customScreenshotDir)) return;
            customScreenshotDir = "";
            RefreshScreenshotDirUi();
            Persist(true);
        }

        void OpenScreenshotFolder() {
            string dir = preferences.Snapshot().Config.ResolveScreenshotDir(root);
            Directory.CreateDirectory(dir);
            Process.Start(new ProcessStartInfo("explorer.exe", "\"" + dir + "\"") { UseShellExecute = true });
        }

        void Add(TableLayoutPanel panel, Control child, int height) {
            int row = panel.RowCount++;
            panel.RowStyles.Add(height < 0 ? new RowStyle(SizeType.Percent, 100) : new RowStyle(SizeType.Absolute, height));
            child.Dock = DockStyle.Fill;
            panel.Controls.Add(child, 0, row);
        }

        MacNumberField Number(decimal max, int places = 0) {
            return new MacNumberField { Maximum = max, Minimum = 0, DecimalPlaces = places, ThousandsSeparator = true, Dock = DockStyle.Fill };
        }

        TableLayoutPanel FieldRow(string label, string caption, int captionHeight = 20, Label customLabel = null) {
            var block = new BufferedTableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 2, BackColor = MacTheme.Surface, Margin = new Padding(0, 2, 0, 4) };
            block.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 46));
            block.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 54));
            block.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
            block.RowStyles.Add(new RowStyle(SizeType.Absolute, captionHeight));

            var titleControl = customLabel ?? new Label {
                Text = label,
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleLeft,
                ForeColor = MacTheme.Ink,
                Font = TrackFont(new Font(Font.FontFamily, 9.2f))
            };
            block.Controls.Add(titleControl, 0, 0);

            var sub = new Label {
                Text = caption,
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.TopLeft,
                AutoEllipsis = captionHeight <= 22,
                ForeColor = MacTheme.Subtle,
                Font = TrackFont(new Font(Font.FontFamily, 7.9f))
            };
            block.Controls.Add(sub, 0, 1);
            block.SetColumnSpan(sub, 2);
            return block;
        }

        void AddNumber(TableLayoutPanel parent, string id, string label, string caption, decimal max, int captionHeight = 20) {
            var row = FieldRow(label, caption, captionHeight);
            var n = Number(max);
            n.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            n.Margin = new Padding(0, 1, 0, 1);
            n.AccessibleName = label;
            numbers[id] = n;
            row.Controls.Add(n, 1, 0);
            Add(parent, row, 44 + captionHeight);
        }

        void AddText(TableLayoutPanel parent, string label, string caption, out MacTextField text, int captionHeight = 20) {
            var row = FieldRow(label, caption, captionHeight);
            text = new MacTextField {
                Dock = DockStyle.Fill,
                Anchor = AnchorStyles.Left | AnchorStyles.Right,
                Margin = new Padding(0, 1, 0, 1),
                AccessibleName = label
            };
            row.Controls.Add(text, 1, 0);
            Add(parent, row, 44 + captionHeight);
        }

        void AddScreenshotToggle(TableLayoutPanel parent) {
            var baseFont = TrackFont(new Font(Font.FontFamily, 9.2f));
            var hoverFont = TrackFont(new Font(Font.FontFamily, 9.2f, FontStyle.Underline));
            var linkLabel = new Label {
                Text = "结算截图",
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleLeft,
                ForeColor = MacTheme.Accent,
                BackColor = MacTheme.Surface,
                Cursor = Cursors.Hand,
                Font = baseFont,
                AccessibleName = "打开结算截图文件夹"
            };
            linkLabel.MouseEnter += (o, e) => { linkLabel.Font = hoverFont; linkLabel.ForeColor = MacTheme.AccentHover; };
            linkLabel.MouseLeave += (o, e) => { linkLabel.Font = baseFont; linkLabel.ForeColor = MacTheme.Accent; };
            linkLabel.Click += (o, e) => Safe(OpenScreenshotFolder);
            hints.SetToolTip(linkLabel, "点击打开结算截图存储目录");

            var row = FieldRow("结算截图", "可在右上角设置中配置目录与分类开关，点击标题打开目录", 32, linkLabel);

            var switchHost = new Panel { Dock = DockStyle.Fill, BackColor = MacTheme.Surface, Margin = Padding.Empty };
            saveScreenshots = new MacToggleSwitch { AccessibleName = "结算截图开关" };
            switchHost.Controls.Add(saveScreenshots);
            switchHost.Layout += (o, e) => {
                int w = switchHost.ClientSize.Width;
                int h = switchHost.ClientSize.Height;
                if (w <= 0 || h <= 0) return;
                int sw = MacTheme.ScalePx(this, 44);
                int sh = MacTheme.ScalePx(this, 26);
                saveScreenshots.Bounds = new Rectangle(Math.Max(0, w - sw), Math.Max(0, (h - sh) / 2), sw, sh);
            };
            hints.SetToolTip(saveScreenshots, "开启/关闭自动结算截图");

            row.Controls.Add(switchHost, 1, 0);
            Add(parent, row, 76);
        }

        void LoadUi(RuntimePreferences p) {
            var s = p.Config;
            numbers["SellBelow"].Value = Math.Max(0, Math.Min(numbers["SellBelow"].Maximum, s.SellBelow));
            numbers["MaxSessions"].Value = Math.Max(0, Math.Min(numbers["MaxSessions"].Maximum, s.MaxSessions));
            instruments.Text = s.Instruments ?? "";
            saveScreenshots.Checked = s.SaveScreenshots;
            saveWonShot.Checked = s.SaveWonScreenshot;
            saveHighValueShot.Checked = s.SaveHighValueScreenshot;
            saveFruitShot.Checked = s.SaveFruitScreenshot;
            customScreenshotDir = s.ScreenshotDir ?? "";
            RefreshSettingsSummaryUi();
        }

        void WireSave() {
            foreach (var number in numbers.Values) {
                number.ValueChanged += (o, e) => Persist(true);
                number.TextChanged += (o, e) => Persist(true);
            }
            instruments.TextChanged += (o, e) => Persist(true);
            saveScreenshots.CheckedChanged += (o, e) => { RefreshSettingsSummaryUi(); Persist(true); };
            saveWonShot.CheckedChanged += (o, e) => { RefreshSettingsSummaryUi(); Persist(true); };
            saveHighValueShot.CheckedChanged += (o, e) => { RefreshSettingsSummaryUi(); Persist(true); };
            saveFruitShot.CheckedChanged += (o, e) => { RefreshSettingsSummaryUi(); Persist(true); };
        }

        RuntimePreferences ReadUi() {
            var p = preferences.Snapshot();
            var s = p.Config;
            s.SellBelow = (long)numbers["SellBelow"].Value;
            s.MaxSessions = (int)numbers["MaxSessions"].Value;
            s.Instruments = instruments.Text.Trim();
            s.PollMs = 250;
            s.SellLowRed = false;
            s.SellMidRed = false;
            s.SaveScreenshots = saveScreenshots.Checked;
            s.SaveWonScreenshot = saveWonShot.Checked;
            s.SaveHighValueScreenshot = saveHighValueShot.Checked;
            s.SaveFruitScreenshot = saveFruitShot.Checked;
            s.ScreenshotDir = customScreenshotDir == null ? "" : customScreenshotDir.Trim();
            s.WindowTitle = "异环";
            s.Validate(true);
            return p;
        }

        bool Persist(bool report) {
            if (loading || saving || closing || IsDisposed || Disposing) return true;
            saving = true;
            try {
                var p = ReadUi();
                bool changed = preferences.Update(p.Config, null);
                saved.Text = isRunning ? "已自动保存 · 下轮生效" : "已自动保存";
                saved.ForeColor = MacTheme.Accent;
                hints.SetToolTip(saved, "");
                if (changed && report) Log("参数已自动保存 " + Settings.Json.Serialize(p));
                return true;
            } catch (Exception ex) {
                saved.Text = "输入待完善";
                saved.ForeColor = MacTheme.Error;
                hints.SetToolTip(saved, ex.Message);
                return false;
            } finally {
                saving = false;
            }
        }

        void SetActivity(string text) {
            activity = text;
            UpdateStatus();
        }

        void UpdateStatus() {
            string label;
            Color bg, fg;
            if (errorCount > 0) {
                label = "出现 " + errorCount + " 次异常";
                bg = MacTheme.ErrorSoft;
                fg = MacTheme.Error;
            } else if (isRunning) {
                label = activity.Contains("暂停") ? "已暂停" : "运行中";
                bg = MacTheme.SuccessSoft;
                fg = MacTheme.Success;
            } else {
                label = "一切正常";
                bg = MacTheme.AccentSoft;
                fg = MacTheme.Accent;
            }
            statusPill.SetAppearance(label, bg, fg, true);
            statusPill.Width = Math.Max(MacTheme.ScalePx(this, 92), statusPill.MeasurePreferredWidth());
            LayoutStatusPill();
            hints.SetToolTip(statusPill, activity + (lastError == null ? "" : "\n最近异常：" + lastError));
        }

        void RecordError(string message) {
            errorCount++;
            lastError = message;
            UpdateStatus();
        }

        void PresentLog(string text) {
            var entry = AuctionLogEntry.Parse(text);
            if (entry != null) Ui(() => auctionLog.Append(entry));
            if (text.StartsWith("步骤异常：")) Ui(() => RecordError(text.Substring(5)));
            else if (text.StartsWith("流程：")) Ui(() => SetActivity(text.Substring(3) + " · F12 停止"));
            else if (text.StartsWith("等待游戏")) Ui(() => SetActivity("已暂停 · 请切回游戏，F12 停止"));
            else if (text.StartsWith("游戏回到")) Ui(() => SetActivity("运行中 · F12 停止"));
        }

        void Log(string text) {
            try { RunLog.Write(text); } catch { }
            PresentLog(text);
        }

        void Ui(Action action) {
            if (IsDisposed || Disposing || closing) return;
            if (InvokeRequired) {
                try { BeginInvoke(action); } catch (InvalidOperationException) { }
            } else {
                action();
            }
        }

        void Safe(Action action) {
            try { action(); } catch (Exception ex) { RecordError(ex.Message); Log("操作失败：" + ex); }
        }

        void StartRun() {
            if (closing || isRunning || (worker != null && !worker.IsCompleted)) return;
            if (!Persist(true)) throw new Exception("请先完成参数输入（将鼠标停在右下提示可查看原因）");
            var p = preferences.Snapshot();
            try { RunLog.BeginRun(p.Config); } catch { }
            Log("流程：正在绑定游戏窗口");
            if (cancel != null) { cancel.Dispose(); cancel = null; }
            cancel = new CancellationTokenSource();
            int gen = ++runGeneration;
            isRunning = true;
            start.Enabled = false;
            stop.Enabled = true;
            SetActivity("正在准备 · F12 停止");

            var token = cancel.Token;
            worker = Task.Run(() => {
                string outcome = "已停止";
                try {
                    Log("运行版本：" + AppPaths.AppVersion);
                    Log("启动，模型接管报价、尾数与退出，仪器 " + p.Config.Instruments);
                    token.ThrowIfCancellationRequested();
                    IntPtr gameWindow = IntPtr.Zero;
                    Recovery.Run("绑定游戏窗口", () => {
                        token.ThrowIfCancellationRequested();
                        gameWindow = NativeGame.PrepareWindow(p.Config, Log);
                    }, null, ms => {
                        if (token.WaitHandle.WaitOne(ms)) token.ThrowIfCancellationRequested();
                    }, Log);

                    using (var io = new NativeGame(p.Config, library.Value, token, Log, root, gameWindow,
                        modelControlled: true, telemetry: telemetry, saveEvidenceCrops: false,
                        screenshotDir: () => preferences.Snapshot().Config.ResolveScreenshotDir(root))) {
                        var auction = new AuctionEngine(p.Config, io, Log, Path.Combine(root, "logs/sessions.csv"), null, preferences.Snapshot,
                            modelControlled: true, initialNet: appNet, initialProfitIncomplete: appProfitIncomplete);
                        try {
                            auction.Run(keepRecovering: true);
                            auction.ObserveEnd("completed");
                        } catch (OperationCanceledException) {
                            auction.ObserveEnd("user_stopped_or_closed");
                            throw;
                        } catch (Exception ex) {
                            auction.ObserveEnd("failed: " + ex.Message);
                            io.Checkpoint("运行异常");
                            throw;
                        } finally {
                            appNet = auction.TotalNet;
                            appProfitIncomplete = auction.ProfitIncomplete;
                        }
                    }
                    Log("运行已结束");
                } catch (OperationCanceledException) {
                    Log("停止-独立传播版");
                } catch (Exception ex) {
                    outcome = "已停止 · " + ex.Message;
                    if (!(ex is RetryLimitException)) Ui(() => { if (gen == runGeneration) RecordError(ex.Message); });
                    Log("停止：" + ex.Message);
                    try { RunLog.Write(ex.ToString()); } catch { }
                } finally {
                    if (telemetry != null) telemetry.FlushAsync();
                    Ui(() => {
                        if (gen != runGeneration) return;
                        isRunning = false;
                        start.Enabled = true;
                        stop.Enabled = false;
                        SetActivity(outcome);
                    });
                }
            });
        }

        bool StopRun() {
            bool running = isRunning || (worker != null && !worker.IsCompleted);
            var cts = cancel;
            if (cts != null) {
                try { cts.Cancel(); } catch (ObjectDisposedException) { }
            }
            if (running && !closing) SetActivity("正在停止…");
            return running;
        }

        protected override void OnShown(EventArgs e) {
            base.OnShown(e);
            if (RenderOnly) return;
            stopKey = new GlobalKeyListener(Handle);
            Log("全局快捷键已启用：" + stopKey.Mode);
        }

        protected override void OnHandleDestroyed(EventArgs e) {
            if (stopKey != null) { stopKey.Dispose(); stopKey = null; }
            base.OnHandleDestroyed(e);
        }

        protected override void WndProc(ref Message m) {
            if (m.Msg == GlobalKeyListener.StartMessage) {
                Log("全局 F10：开始");
                Safe(StartRun);
            } else if (m.Msg == GlobalKeyListener.StopMessage) {
                // Stop MUST run immediately before any disk logging.
                StopRun();
                Log("全局 F12：停止");
            }
            base.WndProc(ref m);
        }

        protected override void Dispose(bool disposing) {
            if (disposing) {
                if (ownedIcon != null) { ownedIcon.Dispose(); ownedIcon = null; }
                foreach (var res in ownedResources) {
                    try { res.Dispose(); } catch { }
                }
                ownedResources.Clear();
            }
            base.Dispose(disposing);
        }

        protected override bool ShowWithoutActivation { get { return RenderOnly || base.ShowWithoutActivation; } }

        public void RenderPreview(string path) {
            string dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            Location = new Point(-20000, -20000);
            Show();
            Application.DoEvents();
            PerformLayout();
            SaveRender(path);

            string outDir = string.IsNullOrEmpty(dir) ? Environment.CurrentDirectory : dir;
            ShowAuctionLogExample();
            start.Enabled = false;
            stop.Enabled = true;
            stop.Focus();
            statusPill.SetAppearance("运行中", MacTheme.SuccessSoft, MacTheme.Success, true);
            statusPill.Width = Math.Max(MacTheme.ScalePx(this, 92), statusPill.MeasurePreferredWidth());
            LayoutStatusPill();
            Application.DoEvents();
            SaveRender(Path.Combine(outDir, "interface_running.png"));

            start.Enabled = true;
            stop.Enabled = false;
            start.Focus();
            statusPill.SetAppearance("一切正常", MacTheme.AccentSoft, MacTheme.Accent, true);
            statusPill.Width = Math.Max(MacTheme.ScalePx(this, 92), statusPill.MeasurePreferredWidth());
            LayoutStatusPill();
            Application.DoEvents();
            SaveRender(Path.Combine(outDir, "interface_stopped.png"));

            NavigateTo(SettingsRoute.SettingsHome);
            Application.DoEvents();
            PerformLayout();
            SaveRender(Path.Combine(outDir, "interface_settings.png"));

            NavigateTo(SettingsRoute.SettingsScreenshots);
            Application.DoEvents();
            PerformLayout();
            SaveRender(Path.Combine(outDir, "interface_settings_screenshots.png"));

            NavigateTo(SettingsRoute.Main);
            Application.DoEvents();
            Close();
        }

        void SaveRender(string path) {
            using (var b = new Bitmap(Width, Height)) {
                DrawToBitmap(b, new Rectangle(0, 0, Width, Height));
                b.Save(path, System.Drawing.Imaging.ImageFormat.Png);
            }
        }

        // 供离线回归与界面自检调用
        internal void PresentLogForTest(string text) { PresentLog(text); }
        internal string VisibleStatus { get { return statusPill.Text; } }
        internal void ChangeActivityForTest(string text) { SetActivity(text); }
        internal string VisibleAuctionLog { get { return auctionLog.DisplayText; } }
        internal long VisibleTotalProfit { get { return auctionLog.TotalProfit; } }
        internal void ShowAuctionLogExample() {
            foreach (var message in new[] {
                "第 1 场开始；模型出价，仪器 42",
                "第1场,第1回合--12:00:00",
                "出价660520",
                "第1场,第2回合--12:00:10",
                "出价720520",
                "结算 开始下一局",
                "实际价值1100000",
                "结算结果：拍得",
                "本局盈利379480总盈利379480"
            }) PresentLogForTest(message);
        }
        internal void EditNumericForTest(string name, decimal value) { numbers[name].Value = value; }
        internal void EditInstrumentsForTest(string value) { instruments.Text = value; }
        internal void EditSaveScreenshotsForTest(bool enabled) { saveScreenshots.Checked = enabled; }
        internal void EditScreenshotCategoriesForTest(bool won, bool highValue, bool fruit) {
            saveWonShot.Checked = won;
            saveHighValueShot.Checked = highValue;
            saveFruitShot.Checked = fruit;
        }
        internal void EditScreenshotDirForTest(string path) { customScreenshotDir = path ?? ""; RefreshSettingsSummaryUi(); Persist(true); }
        internal void OpenSettingsHomeForTest() { NavigateTo(SettingsRoute.SettingsHome); }
        internal void OpenScreenshotSettingsForTest() { NavigateTo(SettingsRoute.SettingsScreenshots); }
        internal void NavigateBackForTest() { NavigateBack(); }
        internal string CurrentSettingsRoute { get { return currentRoute.ToString(); } }
        internal string VisibleScreenshotDir { get { return screenshotDirField == null ? "" : screenshotDirField.Text; } }
    }
}
