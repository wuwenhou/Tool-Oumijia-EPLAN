using System;
using System.Drawing;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Oumijia.EplanUi
{
    /// <summary>
    /// One visual language for both EDZ dialogs (Nhập / Xuất):
    /// same header, toolbar, tree, details, log, primary button and status row.
    /// </summary>
    internal static class EdzDialogStyle
    {
        public static readonly Color HeaderColor = Color.FromArgb(48, 51, 55);
        public static readonly Color HintColor = Color.DimGray;

        public static readonly Font UiFont = new Font("Segoe UI", 9F);
        public static readonly Font HeaderFont = new Font("Segoe UI", 9.5F, FontStyle.Bold);
        public static readonly Font CaptionFont = new Font("Segoe UI", 8.5F, FontStyle.Bold);
        public static readonly Font StatusFont = new Font("Segoe UI", 9F, FontStyle.Regular);
        public static readonly Font PrimaryButtonFont = new Font("Segoe UI", 9F, FontStyle.Bold);
        public static readonly Font LogFont = new Font("Consolas", 8.5F);

        public const int HeaderHeight = 22;
        public const int ToolbarHeight = 34;
        public const int HintHeight = 20;
        public const int ToolbarButtonHeight = 28;
        public const int ActionRowHeight = 40;
        public const int PrimaryButtonHeight = 30;
        public const int LabelMaxLength = 140;

        public static void ApplyForm(Form form, string title)
        {
            form.Text = title;
            form.ClientSize = new Size(1120, 780);
            form.MinimumSize = new Size(980, 720);
            form.StartPosition = FormStartPosition.CenterScreen;
            form.Font = UiFont;
        }

        public static void ApplyHeader(Label label)
        {
            label.AutoSize = false;
            label.Dock = DockStyle.Top;
            label.Height = HeaderHeight;
            label.Font = HeaderFont;
            label.ForeColor = HeaderColor;
            label.Padding = new Padding(2, 0, 0, 0);
        }

        public static void ApplyCaption(Label label)
        {
            label.AutoSize = false;
            label.Dock = DockStyle.Top;
            label.Height = HeaderHeight;
            label.Font = CaptionFont;
            label.ForeColor = HeaderColor;
        }

        public static void ApplyHint(Label label)
        {
            label.AutoSize = false;
            label.Dock = DockStyle.Top;
            label.Height = HintHeight;
            label.ForeColor = HintColor;
            label.Padding = new Padding(2, 1, 0, 0);
        }

        public static void ApplyStatus(Label label)
        {
            label.Font = StatusFont;
            label.ForeColor = HeaderColor;
        }

        public static void ApplyToolbarButton(Button button)
        {
            button.Height = ToolbarButtonHeight;
            button.Margin = new Padding(0, 3, 4, 0);
        }

        public static void ApplyPrimaryButton(Button button)
        {
            button.Height = PrimaryButtonHeight;
            button.Font = PrimaryButtonFont;
        }

        public static void ApplyTree(TreeView tree)
        {
            tree.BorderStyle = BorderStyle.FixedSingle;
            tree.HideSelection = false;
            tree.ShowLines = true;
            tree.ShowRootLines = true;
            tree.ItemHeight = 22;
            tree.ShowNodeToolTips = true;
            EnableDoubleBuffering(tree);
        }

        public static void ApplyDetails(ListView details)
        {
            details.Dock = DockStyle.Fill;
            details.View = View.Details;
            details.FullRowSelect = true;
            details.MultiSelect = false;
            details.HideSelection = false;
            details.ShowItemToolTips = true;
            details.HeaderStyle = ColumnHeaderStyle.None; // header painted by EdzPropertyHeader
            if (details.Columns.Count == 0)
            {
                details.Columns.Add("Thuộc tính", 190);
                details.Columns.Add("Giá trị", 320);
            }
        }

        public static void ApplyLog(TextBox log)
        {
            log.Dock = DockStyle.Fill;
            log.Multiline = true;
            log.ReadOnly = true;
            log.ScrollBars = ScrollBars.Both;
            log.WordWrap = false;
            log.Font = LogFont;
            log.BorderStyle = BorderStyle.FixedSingle;
        }

        public static Control WrapLog(TextBox log)
        {
            var panel = new Panel { Dock = DockStyle.Fill, Padding = new Padding(8, 0, 8, 6) };
            var caption = new Label { Text = "Nhật ký" };
            ApplyCaption(caption);
            panel.Controls.Add(log);
            panel.Controls.Add(caption);
            return panel;
        }

        public static void AdjustDetailsColumns(ListView details)
        {
            if (details.IsDisposed || !details.Visible || details.Columns.Count < 2 ||
                details.ClientSize.Width < 240) return;
            int width = ValueColumnWidth(details.ClientSize.Width, details.Columns[0].Width);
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
    }
    // Native ListView rows and selection stay intact; only the header is custom.
    // Exposes the horizontal scroll offset so the header tracks the data columns.
    internal sealed class EdzPropertyList : ListView
    {
        internal event EventHandler ViewportChanged;
        private bool _fitPending;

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

    internal sealed class EdzPropertyHeader : Control
    {
        private readonly ListView _list;
        private bool _dark;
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
            ApplyPalette(false);
        }

        internal void ApplyPalette(bool dark)
        {
            _dark = dark;
            BackColor = dark ? Color.FromArgb(44, 45, 48) : Color.FromArgb(242, 243, 244);
            ForeColor = dark ? Color.FromArgb(234, 235, 237) : Color.FromArgb(48, 51, 55);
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
                using (var pen = new Pen(_dark ? Color.FromArgb(75, 77, 80) : Color.FromArgb(212, 214, 217)))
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
            bool dark = BackColor.GetBrightness() < 0.5f;
            Color foreground = dark ? Color.FromArgb(170, 177, 186) : Color.FromArgb(99, 109, 121);
            Color border = dark ? Color.FromArgb(75, 77, 80) : Color.FromArgb(212, 214, 217);
            e.Graphics.Clear(BackColor);
            using (var pen = new Pen(border))
                e.Graphics.DrawRectangle(pen, 0, 0, Math.Max(0, Width - 1), Math.Max(0, Height - 1));
            TextRenderer.DrawText(e.Graphics, Text, Font, ClientRectangle, foreground,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
                TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
        }
    }
}
