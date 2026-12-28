using System;
using System.Drawing;
using System.Windows.Forms;

namespace Oumijia.EplanUi
{
    /// <summary>
    /// Hộp thoại "Cách xuất" — chứa panel tùy chọn sống lâu dài của <see cref="ExportEdzForm"/>
    /// (panel được chuyển qua lại giữa form chính và hộp thoại nên mọi lựa chọn/đường dẫn
    /// được giữ nguyên, không bị dựng lại). Dark-only theo bộ màu của bốn mockup đã duyệt.
    /// </summary>
    internal sealed class EdzExportOptionsDialog : Form
    {
        private readonly Panel _optionsHost;
        private readonly Button _done = new EdzActionButton();

        internal EdzExportOptionsDialog(Panel optionsHost)
        {
            if (optionsHost == null) throw new ArgumentNullException("optionsHost");
            _optionsHost = optionsHost;

            EdzDialogStyle.ApplyForm(this, "Cách xuất");
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            MinimumSize = Size.Empty;
            ClientSize = new Size(840, 398);
            BuildUi();
            FormClosing += OnFormClosing;
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            FitToContent();
        }

        /// <summary>Co giãn hộp thoại vừa đúng nội dung đang hiển thị (chế độ cây / theo loại bản ghi).</summary>
        internal void FitToContent()
        {
            if (IsDisposed || _optionsHost == null || _optionsHost.IsDisposed) return;
            _optionsHost.PerformLayout();
            int bottom = 0;
            foreach (Control child in _optionsHost.Controls)
            {
                if (child.Visible) bottom = Math.Max(bottom, child.Bottom);
            }
            int hostHeight = Math.Max(150, bottom + _optionsHost.Padding.Bottom + 2);
            // content padding (12+8) + heading 30 + subtitle 24 + host top margin 4 + footer 60
            int clientHeight = 138 + hostHeight;
            if (ClientSize.Height != clientHeight)
                ClientSize = new Size(840, clientHeight);
        }

        private void BuildUi()
        {
            var content = new Panel
            {
                Dock = DockStyle.Fill,
                BackColor = EdzDialogStyle.WindowBg,
                Padding = new Padding(16, 12, 16, 8)
            };
            var grid = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 3,
                BackColor = EdzDialogStyle.WindowBg,
                Margin = new Padding(0),
                Padding = new Padding(0)
            };
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 30f));
            grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 24f));
            grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

            var heading = new Label
            {
                Text = "Cách xuất EDZ",
                Dock = DockStyle.Fill,
                Font = EdzDialogStyle.HeaderFont,
                ForeColor = EdzDialogStyle.TextPrimary,
                BackColor = EdzDialogStyle.WindowBg,
                TextAlign = ContentAlignment.MiddleLeft,
                Margin = new Padding(4, 0, 0, 0)
            };
            var subtitle = new Label
            {
                Text = "Chọn phạm vi xuất, loại bản ghi và thư mục đích. Thay đổi có hiệu lực ngay khi đóng hộp thoại.",
                Dock = DockStyle.Fill,
                Font = EdzDialogStyle.StatusFont,
                ForeColor = EdzDialogStyle.HintColor,
                BackColor = EdzDialogStyle.WindowBg,
                TextAlign = ContentAlignment.MiddleLeft,
                AutoEllipsis = true,
                Margin = new Padding(4, 0, 0, 2)
            };

            _optionsHost.Dock = DockStyle.Fill;
            _optionsHost.BackColor = EdzDialogStyle.PanelBg;
            _optionsHost.Padding = new Padding(14, 10, 14, 10);
            _optionsHost.Margin = new Padding(0, 4, 0, 0);

            grid.Controls.Add(heading, 0, 0);
            grid.Controls.Add(subtitle, 0, 1);
            grid.Controls.Add(_optionsHost, 0, 2);
            content.Controls.Add(grid);

            var footer = new Panel
            {
                Dock = DockStyle.Bottom,
                Height = 60,
                BackColor = EdzDialogStyle.WindowBg,
                Padding = new Padding(16, 10, 16, 12)
            };
            var buttons = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                FlowDirection = FlowDirection.RightToLeft,
                WrapContents = false,
                BackColor = EdzDialogStyle.WindowBg,
                Margin = new Padding(0),
                Padding = new Padding(0)
            };
            _done.Text = "Xong";
            _done.AccessibleName = "Đóng hộp thoại Cách xuất";
            _done.Width = 120;
            _done.Height = 36;
            _done.DialogResult = DialogResult.OK;
            _done.Margin = new Padding(0);
            EdzDialogStyle.ApplyPrimaryButton(_done);
            _done.Height = 36;
            buttons.Controls.Add(_done);
            footer.Controls.Add(buttons);

            Controls.Add(content);
            Controls.Add(footer);
            AcceptButton = _done;
            CancelButton = _done;
        }

        private void OnFormClosing(object sender, FormClosingEventArgs e)
        {
            // Trả panel tùy chọn về cho ExportEdzForm trước khi hộp thoại bị Dispose,
            // nếu không WinForms sẽ Dispose luôn panel và mất toàn bộ trạng thái.
            if (_optionsHost.Parent != null)
                _optionsHost.Parent.Controls.Remove(_optionsHost);
        }
    }
}
