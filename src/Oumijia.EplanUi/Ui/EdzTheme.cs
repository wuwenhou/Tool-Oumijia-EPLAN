using System;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace Oumijia.EplanUi
{
    // Per-user UI preference only; never changes EPLAN settings or EDZ data.
    internal static class EdzTheme
    {
        private static readonly string PreferencePath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Tool Oumijia", "ui-theme.txt");
        private static readonly Color DarkHeading = Color.FromArgb(190, 218, 248);
        private static readonly Color DarkHint = Color.FromArgb(185, 192, 202);
        private static readonly Color Accent = Color.FromArgb(0, 102, 204);

        private static bool ReadDark()
        {
            try { return File.Exists(PreferencePath) && File.ReadAllText(PreferencePath).Trim() == "dark"; }
            catch { return false; }
        }

        private static void Save(bool dark)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(PreferencePath));
                File.WriteAllText(PreferencePath, dark ? "dark" : "light");
            }
            catch { /* preference failure must not block EDZ operations */ }
        }

        internal static void Attach(Form form, Panel header, Label title, Button primary, Action refreshTree, params Button[] toolbar)
        {
            var row = new TableLayoutPanel { Dock = DockStyle.Top, Height = 36, ColumnCount = 3 + toolbar.Length, RowCount = 1 };
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            foreach (Button action in toolbar)
                row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, action.Width + 4));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 74));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 74));
            var light = new Button { Text = "☀ Sáng", Dock = DockStyle.Fill, Margin = new Padding(2) };
            var dark = new Button { Text = "☾ Tối", Dock = DockStyle.Fill, Margin = new Padding(2) };
            title.Dock = DockStyle.Fill;
            title.TextAlign = ContentAlignment.MiddleLeft;
            row.Controls.Add(title, 0, 0);
            title.AutoEllipsis = true;
            for (int i = 0; i < toolbar.Length; i++)
            {
                toolbar[i].Dock = DockStyle.Fill;
                toolbar[i].Margin = new Padding(2);
                row.Controls.Add(toolbar[i], i + 1, 0);
            }
            row.Controls.Add(light, toolbar.Length + 1, 0);
            row.Controls.Add(dark, toolbar.Length + 2, 0);
            header.Controls.Add(row);
            // Docking is processed in reverse z-order: header must be first at top.
            row.SendToBack();

            bool? applied = null;
            Action<bool> apply = value =>
            {
                if (applied == value) return;
                applied = value;
                form.SuspendLayout();
                try
                {
                    Paint(form, value);
                    PaintAccent(value ? dark : light);
                    PaintPrimary(primary);
                    if (refreshTree != null) refreshTree();
                    form.Invalidate(true);
                }
                finally { form.ResumeLayout(true); }
            };
            light.Click += (s, e) => { apply(false); Save(false); };
            dark.Click += (s, e) => { apply(true); Save(true); };
            // Repaint on reopening, without rebuilding controls or clearing selections.
            primary.EnabledChanged += (s, e) => PaintPrimary(primary);
            apply(ReadDark());
            form.Activated += (s, e) => apply(ReadDark());
        }

        private static void PaintPrimary(Button button)
        {
            PaintAccent(button);
            if (!button.Enabled && button.Parent != null)
            {
                button.BackColor = button.Parent.BackColor;
                button.ForeColor = SystemColors.GrayText;
                button.FlatAppearance.BorderColor = SystemColors.GrayText;
            }
        }

        private static void PaintAccent(Button button)
        {
            button.FlatStyle = FlatStyle.Flat;
            button.UseVisualStyleBackColor = false;
            button.BackColor = Accent;
            button.ForeColor = Color.White;
            button.FlatAppearance.BorderColor = Accent;
        }

        private static void Paint(Control control, bool dark)
        {
            Color background = dark ? Color.FromArgb(39, 42, 46) : Color.FromArgb(241, 245, 250);
            Color surface = dark ? Color.FromArgb(30, 33, 37) : Color.White;
            Color text = dark ? Color.FromArgb(232, 235, 239) : Color.FromArgb(27, 34, 44);
            Color border = dark ? Color.FromArgb(83, 90, 100) : Color.FromArgb(176, 193, 213);
            var label = control as Label;
            bool heading = label != null && (label.ForeColor == EdzDialogStyle.HeaderColor || label.ForeColor == DarkHeading);
            bool hint = label != null && (label.ForeColor == EdzDialogStyle.HintColor || label.ForeColor == DarkHint);
            control.BackColor = background;
            control.ForeColor = heading ? (dark ? DarkHeading : EdzDialogStyle.HeaderColor)
                : hint ? (dark ? DarkHint : EdzDialogStyle.HintColor) : text;

            if (control is TreeView || control is ListView || control is TextBoxBase || control is ListBox)
                control.BackColor = surface;
            if (control is PictureBox) control.BackColor = Color.White;
            var list = control as ListView;
            if (list != null && list.View == View.Details)
            {
                list.DrawColumnHeader -= DrawColumn;
                list.DrawItem -= DrawRow;
                list.DrawSubItem -= DrawCell;
                list.OwnerDraw = dark;
                if (dark)
                {
                    list.DrawColumnHeader += DrawColumn;
                    list.DrawItem += DrawRow;
                    list.DrawSubItem += DrawCell;
                }
            }
            var button = control as Button;
            if (button != null)
            {
                button.UseVisualStyleBackColor = false;
                button.FlatStyle = FlatStyle.Flat;
                button.BackColor = dark ? Color.FromArgb(51, 56, 63) : Color.FromArgb(230, 238, 248);
                button.FlatAppearance.BorderColor = border;
            }
            var tabs = control as TabControl;
            if (tabs != null)
            {
                tabs.DrawMode = TabDrawMode.OwnerDrawFixed;
                tabs.DrawItem -= DrawTab;
                tabs.DrawItem += DrawTab;
            }
            var tree = control as TreeView;
            if (tree != null)
                foreach (TreeNode node in tree.Nodes) ResetNode(node, text);
            foreach (Control child in control.Controls) Paint(child, dark);
            var preview = control as EdzPreviewPanel;
            if (preview != null) preview.RefreshSelectionStyle();
        }

        private static void ResetNode(TreeNode node, Color color)
        {
            node.ForeColor = color;
            foreach (TreeNode child in node.Nodes) ResetNode(child, color);
        }

        private static void DrawColumn(object sender, DrawListViewColumnHeaderEventArgs e)
        {
            using (var brush = new SolidBrush(Color.FromArgb(48, 52, 58)))
                e.Graphics.FillRectangle(brush, e.Bounds);
            TextRenderer.DrawText(e.Graphics, e.Header.Text, ((ListView)sender).Font,
                Rectangle.Inflate(e.Bounds, -5, 0), DarkHeading,
                TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine);
        }

        private static void DrawRow(object sender, DrawListViewItemEventArgs e)
        {
            if (((ListView)sender).View != View.Details) e.DrawDefault = true;
        }

        private static void DrawCell(object sender, DrawListViewSubItemEventArgs e)
        {
            var list = (ListView)sender;
            Color back = e.Item.Selected ? Color.FromArgb(38, 82, 135) : list.BackColor;
            using (var brush = new SolidBrush(back)) e.Graphics.FillRectangle(brush, e.Bounds);
            TextRenderer.DrawText(e.Graphics, e.SubItem.Text, list.Font, Rectangle.Inflate(e.Bounds, -4, 0),
                list.ForeColor, TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
            if (e.Item.Focused && e.Item.Selected && list.Focused)
                ControlPaint.DrawFocusRectangle(e.Graphics, e.Bounds);
        }

        private static void DrawTab(object sender, DrawItemEventArgs e)
        {
            var tabs = (TabControl)sender;
            bool selected = e.Index == tabs.SelectedIndex;
            Rectangle rect = tabs.GetTabRect(e.Index);
            using (var brush = new SolidBrush(tabs.BackColor))
                e.Graphics.FillRectangle(brush, rect);
            TextRenderer.DrawText(e.Graphics, tabs.TabPages[e.Index].Text, tabs.Font,
                rect, tabs.ForeColor, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            if (selected)
                using (var pen = new Pen(Accent, 2))
                    e.Graphics.DrawLine(pen, rect.Left + 2, rect.Bottom - 2, rect.Right - 2, rect.Bottom - 2);
        }
    }
}
