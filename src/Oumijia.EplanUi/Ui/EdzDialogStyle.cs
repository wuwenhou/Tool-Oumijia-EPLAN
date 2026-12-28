using System;
using System.Collections.Generic;
using System.Drawing;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Oumijia.EplanUi
{
    /// <summary>
    /// Dark visual language shared by the EDZ dialogs (Thư viện / Nhập / Xuất).
    /// Palette follows the approved mockups: window #363636, title bar #0A0A0A,
    /// panels #1E1E1E, secondary buttons #757575, primary/accent #0088FF.
    /// The redesign is dark-only (the old Sáng/Tối switch was removed).
    /// </summary>
    internal static class EdzDialogStyle
    {
        public static readonly Color WindowBg = Color.FromArgb(54, 54, 54);           // #363636
        public static readonly Color TitleBarBg = Color.FromArgb(10, 10, 10);         // #0A0A0A
        public static readonly Color PanelBg = Color.FromArgb(30, 30, 30);            // #1E1E1E
        public static readonly Color PanelAltBg = Color.FromArgb(42, 42, 42);
        public static readonly Color SecondaryButton = Color.FromArgb(117, 117, 117); // #757575
        public static readonly Color SecondaryHover = Color.FromArgb(134, 134, 134);
        public static readonly Color SecondaryDown = Color.FromArgb(96, 96, 96);
        public static readonly Color Accent = Color.FromArgb(0, 136, 255);            // #0088FF
        public static readonly Color AccentHover = Color.FromArgb(28, 148, 255);
        public static readonly Color AccentDown = Color.FromArgb(0, 112, 218);
        public static readonly Color TextPrimary = Color.FromArgb(242, 242, 242);
        public static readonly Color TextSecondary = Color.FromArgb(214, 214, 214);
        public static readonly Color HintColor = Color.FromArgb(232, 232, 232);
        public static readonly Color BorderColor = Color.FromArgb(74, 74, 74);
        public static readonly Color DividerColor = Color.FromArgb(150, 150, 150);
        public static readonly Color HeaderColor = TextPrimary;

        public const string PrimaryTag = "oumijia-primary";

        public static readonly Font UiFont = new Font("Segoe UI", 9F);
        public static readonly Font TitleFont = new Font("Segoe UI", 9.5F, FontStyle.Regular);
        public static readonly Font HeaderFont = new Font("Segoe UI", 9.5F, FontStyle.Bold);
        public static readonly Font CaptionFont = new Font("Segoe UI", 9F, FontStyle.Regular);
        public static readonly Font FooterCaptionFont = new Font("Segoe UI", 9F, FontStyle.Bold);
        public static readonly Font HintFont = new Font("Segoe UI", 9F, FontStyle.Regular);
        public static readonly Font StatusFont = new Font("Segoe UI", 8.5F, FontStyle.Regular);
        public static readonly Font PrimaryButtonFont = new Font("Segoe UI", 10F, FontStyle.Bold);
        public static readonly Font LogFont = new Font("Consolas", 8.5F);

        public const int HeaderHeight = 22;
        public const int ToolbarHeight = 34;
        public const int HintHeight = 24;
        public const int ToolbarButtonHeight = 24;
        public const int ActionRowHeight = 42;
        public const int PrimaryButtonHeight = 40;
        public const int LabelMaxLength = 140;
        public const int WindowMargin = 11;
        public const int PanelGap = 11;
        public const int FooterHeight = 80;

        public static void ApplyForm(Form form, string title)
        {
            form.Text = title;
            form.BackColor = WindowBg;
            form.ForeColor = TextPrimary;
            form.Font = UiFont;
            form.ClientSize = new Size(1234, 690);
            form.MinimumSize = new Size(1040, 640);
            form.StartPosition = FormStartPosition.CenterScreen;
            form.HandleCreated -= FormHandleCreated;
            form.HandleCreated += FormHandleCreated;
            if (form.IsHandleCreated) ApplyDarkTitleBar(form);
        }

        private static void FormHandleCreated(object sender, EventArgs e)
        {
            var form = sender as Form;
            if (form != null) ApplyDarkTitleBar(form);
        }

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        private static int ColorRef(Color color)
        {
            return color.R | (color.G << 8) | (color.B << 16);
        }

        /// <summary>Native dark title bar (Win10 1809+ / Win11); falls back silently on older Windows.</summary>
        internal static void ApplyDarkTitleBar(Form form)
        {
            if (form == null || !form.IsHandleCreated) return;
            try
            {
                int enabled = 1;
                if (DwmSetWindowAttribute(form.Handle, 20, ref enabled, sizeof(int)) != 0)
                    DwmSetWindowAttribute(form.Handle, 19, ref enabled, sizeof(int));
                int caption = ColorRef(TitleBarBg);
                DwmSetWindowAttribute(form.Handle, 35, ref caption, sizeof(int));
                int text = ColorRef(Color.White);
                DwmSetWindowAttribute(form.Handle, 36, ref text, sizeof(int));
                int border = ColorRef(TitleBarBg);
                DwmSetWindowAttribute(form.Handle, 34, ref border, sizeof(int));
            }
            catch
            {
                // Older Windows builds simply keep the system title bar colour.
            }
        }

        public static void ApplyHeader(Label label)
        {
            label.AutoSize = false;
            label.Dock = DockStyle.Top;
            label.Height = HeaderHeight;
            label.Font = HeaderFont;
            label.ForeColor = TextPrimary;
            label.BackColor = Color.Transparent;
            label.Padding = new Padding(2, 0, 0, 0);
        }

        public static void ApplyCaption(Label label)
        {
            label.AutoSize = false;
            label.Dock = DockStyle.Top;
            label.Height = HeaderHeight;
            label.Font = CaptionFont;
            label.ForeColor = TextPrimary;
            label.BackColor = Color.Transparent;
        }

        public static void ApplyHint(Label label)
        {
            label.AutoSize = false;
            label.Dock = DockStyle.Fill;
            label.Font = HintFont;
            label.ForeColor = HintColor;
            label.BackColor = Color.Transparent;
            label.Padding = new Padding(0, 1, 0, 0);
            label.TextAlign = ContentAlignment.MiddleLeft;
        }

        public static void ApplyStatus(Label label)
        {
            label.Font = StatusFont;
            label.ForeColor = TextPrimary;
            label.BackColor = Color.Transparent;
        }

        public static void ApplyToolbarButton(Button button)
        {
            if (button == null) return;
            button.FlatStyle = FlatStyle.Flat;
            button.UseVisualStyleBackColor = false;
            button.BackColor = SecondaryButton;
            button.ForeColor = Color.White;
            button.FlatAppearance.BorderSize = 0;
            button.FlatAppearance.BorderColor = SecondaryButton;
            button.FlatAppearance.MouseOverBackColor = SecondaryHover;
            button.FlatAppearance.MouseDownBackColor = SecondaryDown;
            button.Font = UiFont;
            button.Height = ToolbarButtonHeight;
            button.Margin = new Padding(0, 0, 4, 0);
            button.Cursor = Cursors.Default;
        }

        public static EdzActionButton CreateToolbarButton(string text, int width)
        {
            var button = new EdzActionButton { Text = text, Width = width };
            ApplyToolbarButton(button);
            return button;
        }

        /// <summary>Standard 98×24 toolbar button with a 4px gap, as measured from the mockups.</summary>
        public static void ConfigureToolbarButton(Button button, string text, string accessibleName, int width = 98)
        {
            if (button == null) return;
            button.Text = text;
            button.AccessibleName = accessibleName;
            ApplyToolbarButton(button);
            button.Dock = DockStyle.None;
            button.Width = width;
            button.Height = ToolbarButtonHeight;
            button.Margin = new Padding(0, 0, 4, 0);
        }

        public static void ApplyPrimaryButton(Button button)
        {
            if (button == null) return;
            button.Tag = PrimaryTag;
            button.FlatStyle = FlatStyle.Flat;
            button.UseVisualStyleBackColor = false;
            button.BackColor = Accent;
            button.ForeColor = Color.White;
            button.FlatAppearance.BorderSize = 0;
            button.FlatAppearance.BorderColor = Accent;
            button.FlatAppearance.MouseOverBackColor = AccentHover;
            button.FlatAppearance.MouseDownBackColor = AccentDown;
            button.Font = PrimaryButtonFont;
            button.Height = PrimaryButtonHeight;
        }

        public static void ApplyInput(TextBox box, bool borderless = false)
        {
            if (box == null) return;
            box.BackColor = PanelBg;
            box.ForeColor = TextPrimary;
            box.BorderStyle = borderless ? BorderStyle.None : BorderStyle.FixedSingle;
            box.Font = UiFont;
        }

        /// <summary>Dark borderless single-line input with a native placeholder (cue banner).</summary>
        public static Panel CreateInputHost(TextBox box, string cue, int height)
        {
            var host = new Panel { BackColor = PanelBg, Height = height, Padding = new Padding(8, 0, 8, 0), Margin = new Padding(0) };
            box.AutoSize = false;
            box.BorderStyle = BorderStyle.None;
            box.BackColor = PanelBg;
            box.ForeColor = TextPrimary;
            box.Font = UiFont;
            box.Dock = DockStyle.Fill;
            host.Controls.Add(box);
            host.Click += delegate { try { box.Focus(); } catch { } };
            if (!String.IsNullOrEmpty(cue)) SetCueBanner(box, cue);
            return host;
        }

        public static void ApplyTree(TreeView tree)
        {
            tree.BorderStyle = BorderStyle.None;
            tree.HideSelection = false;
            tree.ShowLines = true;
            tree.ShowRootLines = true;
            tree.ShowPlusMinus = true;
            tree.ItemHeight = 24;
            tree.ShowNodeToolTips = true;
            tree.BackColor = PanelBg;
            tree.ForeColor = TextPrimary;
            tree.LineColor = Color.FromArgb(130, 130, 130);
            tree.Font = UiFont;
            EnableDoubleBuffering(tree);
            ApplyExplorerTheme(tree);
        }

        /// <summary>Dark native ListView (no native header). checkBoxes enables native tick boxes.</summary>
        public static void ApplyDarkListView(ListView list, bool checkBoxes, int rowHeight)
        {
            list.View = View.Details;
            list.FullRowSelect = true;
            list.HideSelection = false;
            list.ShowItemToolTips = true;
            list.HeaderStyle = ColumnHeaderStyle.None;
            list.BackColor = PanelBg;
            list.ForeColor = TextPrimary;
            list.BorderStyle = BorderStyle.None;
            list.CheckBoxes = checkBoxes;
            list.Font = UiFont;
            list.OwnerDraw = false;
            EnableDoubleBuffering(list);
            ApplyExplorerTheme(list);
            if (rowHeight > 0 && list.SmallImageList == null)
            {
                var images = new ImageList { ImageSize = new Size(1, rowHeight), ColorDepth = ColorDepth.Depth32Bit };
                images.Images.Add(new Bitmap(1, rowHeight));
                list.SmallImageList = images;
            }
        }

        public static void ApplyDetails(ListView details)
        {
            details.Dock = DockStyle.Fill;
            details.View = View.Details;
            details.FullRowSelect = true;
            details.MultiSelect = false;
            details.HideSelection = false;
            details.ShowItemToolTips = true;
            details.HeaderStyle = ColumnHeaderStyle.None;
            details.BackColor = PanelBg;
            details.ForeColor = TextPrimary;
            details.BorderStyle = BorderStyle.None;
            details.Font = UiFont;
            // EdzPropertyList draws its own rows (26px pitch + column divider, no header).
            details.OwnerDraw = details is EdzPropertyList;
            EnableDoubleBuffering(details);
            ApplyExplorerTheme(details);
            if (details.SmallImageList == null)
            {
                var images = new ImageList { ImageSize = new Size(1, 26), ColorDepth = ColorDepth.Depth32Bit };
                images.Images.Add(new Bitmap(1, 26));
                details.SmallImageList = images;
            }
            if (details.Columns.Count == 0)
            {
                details.Columns.Add("Thuộc tính", 164);
                details.Columns.Add("Giá trị", 320);
            }
        }

        public static void ApplyLog(TextBox log)
        {
            log.Dock = DockStyle.Fill;
            log.Multiline = false;
            log.ReadOnly = true;
            log.ScrollBars = ScrollBars.None;
            log.WordWrap = false;
            log.Font = UiFont;
            log.BorderStyle = BorderStyle.None;
            log.BackColor = PanelBg;
            log.ForeColor = TextPrimary;
            log.TabStop = false;
        }

        public static void AdjustDetailsColumns(ListView details)
        {
            if (details == null) return;
            int nameWidth = 170;
            try
            {
                if (details.Columns.Count >= 2 && details.Columns[0].Width >= 110) nameWidth = details.Columns[0].Width;
            }
            catch { }
            int viewport = details.ClientSize.Width;
            if (details.IsDisposed || !details.Visible || details.Columns.Count < 2 || viewport < 240) return;
            int width = ValueColumnWidth(viewport, nameWidth);
            if (details.Columns[1].Width != width) details.Columns[1].Width = width;
        }

        internal static int ValueColumnWidth(int viewportWidth, int nameWidth)
        {
            // ClientSize already excludes the visible native scrollbar.
            return Math.Max(120, viewportWidth - nameWidth - 2);
        }

        /// <summary>Short tree-row text; the full value stays in the node tooltip.</summary>
        public static string Shorten(string text)
        {
            return Shorten(text, LabelMaxLength);
        }

        public static string Shorten(string text, int maxLength)
        {
            if (String.IsNullOrEmpty(text) || text.Length <= maxLength) return text ?? String.Empty;
            int cut = Math.Max(1, maxLength - 1);
            return text.Substring(0, cut).TrimEnd() + "…";
        }

        private static void EnableDoubleBuffering(Control control)
        {
            try
            {
                typeof(Control)
                    .GetProperty("DoubleBuffered", BindingFlags.Instance | BindingFlags.NonPublic)
                    .SetValue(control, true, null);
            }
            catch
            {
                // painting optimisation only
            }
        }

        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
        private static extern int SetWindowTheme(IntPtr hwnd, string subAppName, string subIdList);

        internal static void ApplyExplorerTheme(Control control)
        {
            if (control == null) return;
            if (!control.IsHandleCreated)
            {
                control.HandleCreated += delegate { ApplyExplorerTheme(control); };
                return;
            }
            try { SetWindowTheme(control.Handle, "DarkMode_Explorer", null); }
            catch { /* optional dark scrollbars */ }
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, string lParam);

        /// <summary>Native cue banner (placeholder) for a single-line TextBox.</summary>
        internal static void SetCueBanner(TextBox box, string text)
        {
            if (box == null) return;
            Action apply = delegate
            {
                try
                {
                    if (box.IsHandleCreated)
                        SendMessage(box.Handle, 0x1501, new IntPtr(1), text ?? String.Empty);
                }
                catch { }
            };
            if (box.IsHandleCreated) apply();
            else box.HandleCreated += delegate { apply(); };
        }

        internal static void ShowLogDialog(IWin32Window owner, string title, IList<string> lines)
        {
            using (var dialog = new Form())
            {
                ApplyForm(dialog, title);
                dialog.ClientSize = new Size(860, 520);
                dialog.MinimumSize = new Size(600, 380);
                dialog.StartPosition = FormStartPosition.CenterParent;
                dialog.ShowInTaskbar = false;
                dialog.MinimizeBox = false;

                var host = new Panel { Dock = DockStyle.Fill, BackColor = PanelBg, Padding = new Padding(10) };
                var box = new TextBox
                {
                    Dock = DockStyle.Fill,
                    Multiline = true,
                    ReadOnly = true,
                    ScrollBars = ScrollBars.Both,
                    WordWrap = false,
                    Font = LogFont,
                    BorderStyle = BorderStyle.None,
                    BackColor = PanelBg,
                    ForeColor = TextSecondary,
                    Text = lines == null || lines.Count == 0
                        ? "(Chưa có nhật ký.)"
                        : String.Join("\r\n", new List<string>(lines).ToArray())
                };
                host.Controls.Add(box);

                var footer = new Panel { Dock = DockStyle.Bottom, Height = 60, BackColor = WindowBg, Padding = new Padding(11, 12, 11, 12) };
                var buttons = new FlowLayoutPanel
                {
                    Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft,
                    WrapContents = false, BackColor = WindowBg, Margin = new Padding(0), Padding = new Padding(0)
                };
                var close = new EdzActionButton { Text = "Đóng", Width = 92, Height = 36, Margin = new Padding(0), DialogResult = DialogResult.OK };
                ApplyPrimaryButton(close);
                close.Height = 36;
                var copy = new EdzActionButton { Text = "Sao chép", Width = 104, Height = 36, Margin = new Padding(0, 0, 8, 0) };
                ApplyToolbarButton(copy);
                copy.Height = 36;
                copy.Click += delegate
                {
                    try { Clipboard.SetText(box.Text ?? String.Empty); } catch { }
                };
                buttons.Controls.Add(close);
                buttons.Controls.Add(copy);
                footer.Controls.Add(buttons);
                dialog.Controls.Add(host);
                dialog.Controls.Add(footer);
                dialog.AcceptButton = close;
                dialog.CancelButton = close;
                dialog.ShowDialog(owner);
            }
        }
    }

    /// <summary>Footer shared by the three redesign dialogs: caption + status, log strip and primary button.</summary>
    internal sealed class EdzFooterBar : Panel
    {
        public Label Caption { get; private set; }
        public Label Status { get; private set; }
        public TextBox LogLine { get; private set; }
        public Button Primary { get; private set; }
        public EdzProgressBar Progress { get; private set; }

        public EdzFooterBar(string primaryText, int primaryWidth, bool showStatus)
        {
            Dock = DockStyle.Bottom;
            Height = EdzDialogStyle.FooterHeight;
            BackColor = EdzDialogStyle.WindowBg;
            Padding = new Padding(EdzDialogStyle.WindowMargin, 8, EdzDialogStyle.WindowMargin, 4);
            Margin = new Padding(0);

            var grid = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 2,
                RowCount = 2,
                BackColor = EdzDialogStyle.WindowBg,
                Margin = new Padding(0),
                Padding = new Padding(0)
            };
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, primaryWidth));
            grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 22f));
            grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

            var top = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 2,
                RowCount = 1,
                Margin = new Padding(0),
                Padding = new Padding(0),
                BackColor = EdzDialogStyle.WindowBg
            };
            top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
            top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));

            Caption = new Label
            {
                Text = "Nhật ký",
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleLeft,
                ForeColor = EdzDialogStyle.TextPrimary,
                BackColor = Color.Transparent,
                Font = EdzDialogStyle.FooterCaptionFont,
                AutoEllipsis = true,
                Margin = new Padding(0)
            };
            Status = new Label
            {
                Text = String.Empty,
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleLeft,
                ForeColor = EdzDialogStyle.TextPrimary,
                BackColor = Color.Transparent,
                Font = EdzDialogStyle.StatusFont,
                AutoEllipsis = true,
                Visible = showStatus,
                Margin = new Padding(0)
            };
            top.Controls.Add(Caption, 0, 0);
            top.Controls.Add(Status, 1, 0);
            grid.Controls.Add(top, 0, 0);
            grid.SetColumnSpan(top, 2);

            var logHost = new Panel
            {
                Dock = DockStyle.Fill,
                BackColor = EdzDialogStyle.PanelBg,
                Margin = new Padding(0, 4, 10, 0),
                Padding = new Padding(10, 0, 10, 0)
            };
            LogLine = new TextBox
            {
                Dock = DockStyle.Fill,
                AutoSize = false,
                BorderStyle = BorderStyle.None,
                BackColor = EdzDialogStyle.PanelBg,
                ForeColor = EdzDialogStyle.TextPrimary,
                Font = EdzDialogStyle.UiFont,
                ReadOnly = true,
                Multiline = false,
                TabStop = false,
                TextAlign = HorizontalAlignment.Left
            };
            logHost.Controls.Add(LogLine);
            grid.Controls.Add(logHost, 0, 1);

            var buttonHost = new Panel
            {
                Dock = DockStyle.Fill,
                BackColor = EdzDialogStyle.WindowBg,
                Margin = new Padding(0, 4, 0, 0),
                Padding = new Padding(0)
            };
            Primary = new EdzActionButton { Text = primaryText, Dock = DockStyle.Fill, Margin = new Padding(0) };
            EdzDialogStyle.ApplyPrimaryButton(Primary);
            buttonHost.Controls.Add(Primary);
            grid.Controls.Add(buttonHost, 1, 1);

            Progress = new EdzProgressBar { Dock = DockStyle.Bottom, Height = 4, Visible = false, Margin = new Padding(0) };
            Controls.Add(grid);
            Controls.Add(Progress);
        }

        public void SetLog(string message)
        {
            LogLine.Text = message ?? String.Empty;
            try { LogLine.SelectionStart = 0; LogLine.SelectionLength = 0; } catch { }
        }
    }

    /// <summary>Thin custom progress bar in the mockup palette (no green native bar).</summary>
    internal sealed class EdzProgressBar : Control
    {
        private double _fraction;

        public EdzProgressBar()
        {
            Height = 4;
            TabStop = false;
            BackColor = EdzDialogStyle.WindowBg;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        public void SetProgress(long done, long total)
        {
            _fraction = total <= 0 ? 0 : Math.Max(0, Math.Min(1.0, (double)done / total));
            Invalidate();
        }

        public void Reset()
        {
            _fraction = 0;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(EdzDialogStyle.WindowBg);
            int width = (int)Math.Round(Width * _fraction);
            if (width <= 0) return;
            using (var brush = new SolidBrush(EdzDialogStyle.Accent))
                e.Graphics.FillRectangle(brush, 0, 0, Math.Min(Width, width), Height);
        }
    }

    // Native ListView rows and selection stay intact; the redesign uses owner-draw rows
    // (no native header) to render the 1px divider under the label column and the wider
    // gap before values, matching the approved mockups.
    // Exposes the horizontal scroll offset so the legacy header can track the data columns.
    internal sealed class EdzPropertyList : ListView
    {
        internal event EventHandler ViewportChanged;
        private bool _fitPending;

        public EdzPropertyList()
        {
            OwnerDraw = true;
        }

        internal void FitColumnsAfterLayout()
        {
            if (_fitPending || !Visible || !IsHandleCreated || IsDisposed) return;
            _fitPending = true;
            BeginInvoke((MethodInvoker)delegate
            {
                _fitPending = false;
                if (!IsDisposed && Visible) EdzDialogStyle.AdjustDetailsColumns(this);
            });
        }
        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            FitColumnsAfterLayout();
        }
        protected override void OnSizeChanged(EventArgs e)
        {
            base.OnSizeChanged(e);
            FitColumnsAfterLayout();
        }
        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            FitColumnsAfterLayout();
        }
        protected override void OnDrawColumnHeader(DrawListViewColumnHeaderEventArgs e)
        {
            using (var brush = new SolidBrush(EdzDialogStyle.PanelBg))
                e.Graphics.FillRectangle(brush, e.Bounds);
        }
        protected override void OnDrawItem(DrawListViewItemEventArgs e)
        {
            // Sub-item hooks paint the complete row; nothing to add here.
        }
        protected override void OnDrawSubItem(DrawListViewSubItemEventArgs e)
        {
            if (e.Item == null || e.SubItem == null) return;
            bool selected = e.Item.Selected;
            Color back = selected ? EdzDialogStyle.Accent : EdzDialogStyle.PanelBg;
            Color fore = selected ? Color.White : EdzDialogStyle.TextPrimary;
            using (var brush = new SolidBrush(back))
                e.Graphics.FillRectangle(brush, e.Bounds);
            Rectangle textRect;
            if (e.ColumnIndex <= 0)
            {
                textRect = new Rectangle(e.Bounds.X + 3, e.Bounds.Y,
                    Math.Max(1, e.Bounds.Width - 4), e.Bounds.Height);
                using (var pen = new Pen(EdzDialogStyle.DividerColor))
                    e.Graphics.DrawLine(pen, e.Bounds.Right - 1, e.Bounds.Top, e.Bounds.Right - 1, e.Bounds.Bottom - 1);
            }
            else
            {
                textRect = new Rectangle(e.Bounds.X + 8, e.Bounds.Y,
                    Math.Max(1, e.Bounds.Width - 10), e.Bounds.Height);
            }
            TextRenderer.DrawText(e.Graphics, e.SubItem.Text ?? String.Empty, Font, textRect, fore,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis |
                TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
        }
        [DllImport("user32.dll")]
        private static extern int GetScrollPos(IntPtr hwnd, int bar);
        internal int HorizontalOffset
        {
            get { return IsHandleCreated ? Math.Max(0, GetScrollPos(Handle, 0)) : 0; }
        }
        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);
            if (m.Msg == 0x0114 || m.Msg == 0x020E || m.Msg == 0x1000 + 20 ||
                m.Msg == 0x0005 || m.Msg == 0x0100)
            {
                var changed = ViewportChanged;
                if (changed != null) changed(this, EventArgs.Empty);
            }
        }
    }

    /// <summary>Legacy custom header retained for compatibility; the redesign does not add it to tabs.</summary>
    internal sealed class EdzPropertyHeader : Control
    {
        private readonly ListView _list;
        private bool _dragging;
        private int _dragStart;
        private int _widthStart;

        internal EdzPropertyHeader(ListView list)
        {
            _list = list;
            _list.HeaderStyle = ColumnHeaderStyle.None;
            Dock = DockStyle.Top;
            Height = 26;
            TabStop = false;
            AccessibleName = "Tiêu đề bảng thuộc tính";
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            _list.ColumnWidthChanged += ColumnChanged;
            _list.SizeChanged += ListChanged;
            _list.FontChanged += ListChanged;
            var propertyList = _list as EdzPropertyList;
            if (propertyList != null) propertyList.ViewportChanged += ListChanged;
            ApplyPalette(true);
        }

        internal void ApplyPalette(bool dark)
        {
            // Dark-only redesign; parameter kept for callers/tests.
            BackColor = EdzDialogStyle.PanelBg;
            ForeColor = EdzDialogStyle.TextSecondary;
            Invalidate();
        }

        private int Offset
        {
            get
            {
                var propertyList = _list as EdzPropertyList;
                return propertyList == null ? 0 : propertyList.HorizontalOffset;
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(BackColor);
            int x = -Offset;
            int usable = _list.ClientSize.Width;
            if (usable <= 0) usable = Width;
            var state = e.Graphics.Save();
            try
            {
                e.Graphics.SetClip(new Rectangle(0, 0, Math.Min(Width, usable), Height));
                using (var pen = new Pen(EdzDialogStyle.BorderColor))
                {
                    foreach (ColumnHeader col in _list.Columns)
                    {
                        var rect = new Rectangle(x, 0, col.Width, Height);
                        if (rect.Right > 0 && rect.Left < Width)
                        {
                            TextRenderer.DrawText(e.Graphics, col.Text, _list.Font,
                                new Rectangle(x + 5, 0, Math.Max(1, col.Width - 10), Height),
                                ForeColor, TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis |
                                TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
                            e.Graphics.DrawLine(pen, rect.Right - 1, 4, rect.Right - 1, Height - 4);
                        }
                        x += col.Width;
                    }
                    e.Graphics.DrawLine(pen, 0, Height - 1, Width, Height - 1);
                }
            }
            finally { e.Graphics.Restore(state); }
        }

        // Retain resizing of the separator between the two property columns.
        private bool NearDivider(int x)
        {
            return _list.Columns.Count >= 2 && Math.Abs(x - (_list.Columns[0].Width - Offset)) <= 5;
        }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left || !NearDivider(e.X)) return;
            _dragging = true;
            _dragStart = e.X;
            _widthStart = _list.Columns[0].Width;
            Capture = true;
        }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            Cursor = _dragging || NearDivider(e.X) ? Cursors.VSplit : Cursors.Default;
            if (!_dragging) return;
            int maximum = Math.Max(80, _list.ClientSize.Width - 120);
            _list.Columns[0].Width = Math.Max(80, Math.Min(maximum, _widthStart + e.X - _dragStart));
            EdzDialogStyle.AdjustDetailsColumns(_list);
            Invalidate();
        }
        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            _dragging = false;
            Capture = false;
        }
        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);
            if (!Capture) _dragging = false;
        }
        private void ColumnChanged(object sender, ColumnWidthChangedEventArgs e) { Invalidate(); }
        private void ListChanged(object sender, EventArgs e) { Invalidate(); }
        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _list.ColumnWidthChanged -= ColumnChanged;
                _list.SizeChanged -= ListChanged;
                _list.FontChanged -= ListChanged;
                var propertyList = _list as EdzPropertyList;
                if (propertyList != null) propertyList.ViewportChanged -= ListChanged;
            }
            base.Dispose(disposing);
        }
    }

    // Windows draws disabled Button text with a system palette even when the
    // application's dark theme is active. Paint that state explicitly only.
    internal sealed class EdzActionButton : Button
    {
        protected override void OnPaint(PaintEventArgs e)
        {
            if (Enabled) { base.OnPaint(e); return; }
            bool primary = Object.ReferenceEquals(Tag, EdzDialogStyle.PrimaryTag) ||
                String.Equals(Tag as string, EdzDialogStyle.PrimaryTag, StringComparison.Ordinal);
            Color back = primary ? Color.FromArgb(34, 61, 88) : Color.FromArgb(72, 72, 72);
            Color foreground = primary ? Color.FromArgb(158, 174, 190) : Color.FromArgb(150, 150, 150);
            Color border = primary ? back : Color.FromArgb(86, 86, 86);
            e.Graphics.Clear(back);
            using (var pen = new Pen(border))
                e.Graphics.DrawRectangle(pen, 0, 0, Math.Max(0, Width - 1), Math.Max(0, Height - 1));
            TextRenderer.DrawText(e.Graphics, Text, Font, ClientRectangle, foreground,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
                TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
        }
    }
}
