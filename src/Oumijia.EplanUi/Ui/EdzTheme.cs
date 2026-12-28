using System;
using System.Drawing;
using System.Windows.Forms;

namespace Oumijia.EplanUi
{
    /// <summary>
    /// Dark-only palette helper for dynamically created controls (schematic preview,
    /// context menus, etc.) and for repainting existing dialogs. The redesign follows the
    /// approved mockups and no longer stores or switches a per-user theme preference.
    /// </summary>
    internal static class EdzTheme
    {
        internal static void Paint(Control control)
        {
            Paint(control, true);
        }

        // The legacy bool parameter is kept for binary/source compatibility with callers and
        // tests; the redesign is dark-only, so both values apply the same dark palette.
        internal static void Paint(Control control, bool dark)
        {
            if (control == null) return;
            control.BackColor = EdzDialogStyle.WindowBg;
            control.ForeColor = EdzDialogStyle.TextPrimary;

            if (control is TreeView || control is ListView || control is TextBoxBase || control is ListBox ||
                control is ComboBox || control is NumericUpDown)
                control.BackColor = EdzDialogStyle.PanelBg;
            if (control is PictureBox) control.BackColor = Color.White;
            // Native row rendering respects ListView BackColor/ForeColor.
            var list = control as ListView;
            if (list != null && !(list is EdzPropertyList)) list.OwnerDraw = false;
            var button = control as Button;
            if (button != null)
            {
                bool primary = Object.ReferenceEquals(button.Tag, EdzDialogStyle.PrimaryTag) ||
                    String.Equals(button.Tag as string, EdzDialogStyle.PrimaryTag, StringComparison.Ordinal);
                if (primary)
                {
                    EdzDialogStyle.ApplyPrimaryButton(button);
                }
                else
                {
                    button.UseVisualStyleBackColor = false;
                    button.FlatStyle = FlatStyle.Flat;
                    button.BackColor = EdzDialogStyle.SecondaryButton;
                    button.ForeColor = Color.White;
                    button.FlatAppearance.BorderSize = 0;
                    button.FlatAppearance.MouseOverBackColor = EdzDialogStyle.SecondaryHover;
                    button.FlatAppearance.MouseDownBackColor = EdzDialogStyle.SecondaryDown;
                }
            }
            var tree = control as TreeView;
            if (tree != null)
                foreach (TreeNode node in tree.Nodes) ResetNode(node, EdzDialogStyle.TextPrimary);
            var grid = control as DataGridView;
            if (grid != null)
            {
                grid.EnableHeadersVisualStyles = false;
                grid.BackgroundColor = EdzDialogStyle.PanelBg;
                grid.GridColor = EdzDialogStyle.BorderColor;
                grid.DefaultCellStyle.BackColor = EdzDialogStyle.PanelBg;
                grid.DefaultCellStyle.ForeColor = EdzDialogStyle.TextPrimary;
                grid.DefaultCellStyle.SelectionBackColor = EdzDialogStyle.Accent;
                grid.DefaultCellStyle.SelectionForeColor = Color.White;
                grid.AlternatingRowsDefaultCellStyle.BackColor = EdzDialogStyle.PanelAltBg;
                grid.AlternatingRowsDefaultCellStyle.ForeColor = EdzDialogStyle.TextPrimary;
                grid.ColumnHeadersDefaultCellStyle.BackColor = EdzDialogStyle.WindowBg;
                grid.ColumnHeadersDefaultCellStyle.ForeColor = EdzDialogStyle.TextPrimary;
                grid.ColumnHeadersDefaultCellStyle.SelectionBackColor = EdzDialogStyle.WindowBg;
                grid.ColumnHeadersDefaultCellStyle.SelectionForeColor = EdzDialogStyle.TextPrimary;
                grid.RowHeadersDefaultCellStyle.BackColor = EdzDialogStyle.WindowBg;
                grid.RowHeadersDefaultCellStyle.ForeColor = EdzDialogStyle.TextPrimary;
            }
            foreach (Control child in control.Controls) Paint(child, true);
            var header = control as EdzPropertyHeader;
            if (header != null) header.ApplyPalette(true);
            var tabs = control as EdzDetailTabs;
            if (tabs != null) tabs.ApplyPalette(true);
            var nativePreview = control as IEdzPreviewTheme;
            if (nativePreview != null) nativePreview.ApplyPreviewTheme(true);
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
