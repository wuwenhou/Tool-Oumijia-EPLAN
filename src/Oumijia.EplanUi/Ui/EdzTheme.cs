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
                button.ForeColor = button.BackColor.GetBrightness() < 0.5f ? Color.FromArgb(170, 177, 186) : Color.FromArgb(99, 109, 121);
                button.FlatAppearance.BorderColor = button.ForeColor;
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

        internal static void Paint(Control control, bool dark)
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
            // Native row rendering respects ListView BackColor/ForeColor.
            // No owner-drawn blank first row or native header in either mode.
            var list = control as ListView;
            if (list != null) list.OwnerDraw = false;
            var button = control as Button;
            if (button != null)
            {
                button.UseVisualStyleBackColor = false;
                button.FlatStyle = FlatStyle.Flat;
                button.BackColor = dark ? Color.FromArgb(51, 56, 63) : Color.FromArgb(230, 238, 248);
                button.FlatAppearance.BorderColor = border;
            }
            var tree = control as TreeView;
            if (tree != null)
                foreach (TreeNode node in tree.Nodes) ResetNode(node, text);
            foreach (Control child in control.Controls) Paint(child, dark);
            var header = control as EdzPropertyHeader;
            if (header != null) header.ApplyPalette(dark);
            var tabs = control as EdzDetailTabs;
            if (tabs != null) tabs.ApplyPalette(dark);
            var nativePreview = control as IEdzPreviewTheme;
            if (nativePreview != null) nativePreview.ApplyPreviewTheme(dark);
            var preview = control as EdzPreviewPanel;
            if (preview != null) preview.RefreshSelectionStyle();
        }

        private static void ResetNode(TreeNode node, Color color)
        {
            node.ForeColor = color;
            foreach (TreeNode child in node.Nodes) ResetNode(child, color);
        }

    }
}
