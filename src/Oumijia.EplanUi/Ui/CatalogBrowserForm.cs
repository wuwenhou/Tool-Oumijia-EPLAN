using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using Oumijia.CatalogRuntime;

namespace Oumijia.EplanUi
{
    /// <summary>
    /// Catalog browser wired to the real CatalogRuntime facade. It does not replace or modify
    /// the EDZ import/export forms: a verified download is handed to ImportEdzForm.
    /// Customer routes are disabled unless configuration explicitly enables Remote mode.
    /// </summary>
    public sealed class CatalogBrowserForm : Form
    {
        private readonly ICatalogFacade _facade;
        private readonly TextBox _search;
        private readonly TextBox _detail;
        private readonly DataGridView _grid;
        private readonly Label _status;
        private readonly TextBox _license;
        private readonly TextBox _device;

        public CatalogBrowserForm(ICatalogFacade facade)
        {
            _facade = facade ?? throw new ArgumentNullException("facade");
            Text = "Tool Oumijia - Catalog (M3)";
            StartPosition = FormStartPosition.CenterParent;
            Size = new Size(980, 680);
            MinimumSize = new Size(760, 520);

            var header = new Panel { Dock = DockStyle.Top, Height = 46 };
            var title = new Label { Text = "   Catalog tim kiem / tai EDZ da xac minh", Font = new Font(Font.FontFamily, 11, FontStyle.Bold) };

            var searchButton = new Button { Text = "Tim kiem", Width = 90 };
            var detailButton = new Button { Text = "Chi tiet", Width = 80 };
            var downloadButton = new Button { Text = "Tai & Nhap EDZ", Width = 130 };
            var bootstrapButton = new Button { Text = "Cap nhat catalogue", Width = 140 };

            var searchRow = new TableLayoutPanel { Dock = DockStyle.Top, Height = 40, ColumnCount = 4, RowCount = 1, Padding = new Padding(8, 4, 8, 4) };
            searchRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            searchRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 92));
            searchRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 88));
            searchRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 138));
            _search = new TextBox { Dock = DockStyle.Fill, Text = "part key / ten san pham" };
            searchRow.Controls.Add(_search, 0, 0);
            searchRow.Controls.Add(searchButton, 1, 0);
            searchRow.Controls.Add(detailButton, 2, 0);
            searchRow.Controls.Add(downloadButton, 3, 0);

            _grid = new DataGridView
            {
                Dock = DockStyle.Fill,
                ReadOnly = true,
                AllowUserToAddRows = false,
                AllowUserToDeleteRows = false,
                SelectionMode = DataGridViewSelectionMode.FullRowSelect,
                MultiSelect = false,
                AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill
            };
            _grid.Columns.Add("PartKey", "Part key");
            _grid.Columns.Add("ManufacturerName", "Hang san xuat");
            _grid.Columns.Add("FileName", "Ten file EDZ");
            _grid.Columns.Add("Availability", "Trang thai");
            _grid.Columns.Add("Size", "Kich thuoc");

            _detail = new TextBox { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Height = 110 };

            var activation = new GroupBox { Text = "Activation (License Key chi nhap thoi gian; khong luu ra dia)", Dock = DockStyle.Bottom, Height = 86, Padding = new Padding(8) };
            var activationRow = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 5, RowCount = 1 };
            activationRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 80));
            activationRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 55));
            activationRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 70));
            activationRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 35));
            activationRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 90));
            activationRow.Controls.Add(new Label { Text = "License Key", AutoSize = true, Anchor = AnchorStyles.Left }, 0, 0);
            _license = new TextBox { Dock = DockStyle.Fill, UseSystemPasswordChar = true };
            activationRow.Controls.Add(_license, 1, 0);
            activationRow.Controls.Add(new Label { Text = "Device ID", AutoSize = true, Anchor = AnchorStyles.Left }, 2, 0);
            _device = new TextBox { Dock = DockStyle.Fill };
            activationRow.Controls.Add(_device, 3, 0);
            var activateButton = new Button { Text = "Activate", Dock = DockStyle.Fill };
            activationRow.Controls.Add(activateButton, 4, 0);
            activation.Controls.Add(activationRow);

            _status = new Label { Dock = DockStyle.Bottom, Height = 28, Padding = new Padding(8, 6, 8, 0), AutoEllipsis = true };

            var detailPanel = new Panel { Dock = DockStyle.Bottom, Height = 116, Padding = new Padding(8) };
            detailPanel.Controls.Add(_detail);
            var center = new Panel { Dock = DockStyle.Fill };
            center.Controls.Add(_grid);

            Controls.Add(center);
            Controls.Add(detailPanel);
            Controls.Add(activation);
            Controls.Add(_status);
            Controls.Add(searchRow);
            Controls.Add(header);
            header.Controls.Add(title);

            EdzTheme.Attach(this, header, title, searchButton, RefreshStatus, detailButton, downloadButton, bootstrapButton);

            _search.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) { Search(); e.Handled = true; } };
            searchButton.Click += (s, e) => Search();
            detailButton.Click += (s, e) => ShowDetail();
            _grid.DoubleClick += (s, e) => ShowDetail();
            downloadButton.Click += (s, e) => DownloadAndImport();
            bootstrapButton.Click += (s, e) => Bootstrap();
            activateButton.Click += (s, e) => ActivateSession();

            FormClosed += (s, e) => RefreshStatus();
            RefreshStatus();
        }

        private void RefreshStatus()
        {
            _status.Text = "Mode=" + _facade.Mode + "  Status=" + _facade.Status +
                           "  Client=" + _facade.ClientVersionDisplay +
                           "  (customer routes remain disabled unless Remote mode is configured)";
        }

        private void Run(Action action, string context)
        {
            Cursor previous = Cursor;
            try
            {
                Cursor = Cursors.WaitCursor;
                action();
            }
            catch (Exception ex)
            {
                AddinLog.WriteError(context, ex);
                _detail.Text = "ERROR: " + ex.Message;
            }
            finally
            {
                Cursor = previous;
                RefreshStatus();
            }
        }

        private void ActivateSession()
        {
            string key = _license.Text;
            string device = _device.Text;
            _license.Clear(); // keep the key transient even when activation fails
            Run(() =>
            {
                var result = _facade.Activate(key, device, System.Threading.CancellationToken.None);
                _detail.Text = result.Success
                    ? "Activation OK. Token stored with DPAPI; not written to log. Expiry=" +
                      result.ExpiresAtUtc.ToString("o")
                    : "Activation failed: " + result.ErrorCode;
            }, "CatalogBrowser.Activate");
        }

        private void Bootstrap()
        {
            Run(() =>
            {
                var result = _facade.Bootstrap(System.Threading.CancellationToken.None);
                _detail.Text = result.Applied
                    ? "Verified snapshot=" + result.SnapshotId + " generation=" + result.Generation +
                      " records=" + result.RecordCount
                    : "Bootstrap rejected: " + result.ErrorCode + " - " + result.Message;
            }, "CatalogBrowser.Bootstrap");
        }

        private void Search()
        {
            Run(() =>
            {
                var result = _facade.Search(_search.Text, 50, System.Threading.CancellationToken.None);
                _grid.Rows.Clear();
                if (!result.Ready)
                {
                    _detail.Text = "Catalog not searchable: " + result.Notice;
                    return;
                }
                foreach (CatalogItem item in result.Items ?? new List<CatalogItem>())
                {
                    var row = _grid.Rows[_grid.Rows.Add()];
                    row.Cells["PartKey"].Value = item.PartKey;
                    row.Cells["ManufacturerName"].Value = item.ManufacturerName;
                    row.Cells["FileName"].Value = item.FileName;
                    row.Cells["Availability"].Value = item.Availability;
                    row.Cells["Size"].Value = item.SizeBytes;
                    row.Tag = item;
                }
                _detail.Text = result.Items == null || result.Items.Count == 0
                    ? "No results" + (String.IsNullOrEmpty(result.Notice) ? "" : " (" + result.Notice + ")")
                    : result.Items.Count + " result(s)" + (result.HasMore ? " - more available" : "");
            }, "CatalogBrowser.Search");
        }

        private CatalogItem SelectedItem()
        {
            if (_grid.CurrentRow == null) return null;
            return _grid.CurrentRow.Tag as CatalogItem;
        }

        private void ShowDetail()
        {
            CatalogItem item = SelectedItem();
            if (item == null) { _detail.Text = "Chon mot part trong bang."; return; }
            _detail.Text =
                "Part key: " + item.PartKey + Environment.NewLine +
                "Version: " + item.VersionId + Environment.NewLine +
                "Manufacturer: " + item.ManufacturerName + Environment.NewLine +
                "File: " + item.FileName + Environment.NewLine +
                "SHA-256: " + item.Sha256 + Environment.NewLine +
                "Size: " + item.SizeBytes + Environment.NewLine +
                "Availability: " + item.Availability + "  Validation: " + item.ValidationLevel +
                "  Download capable: " + item.DownloadCapable + Environment.NewLine +
                item.Description;
        }

        private void DownloadAndImport()
        {
            CatalogItem item = SelectedItem();
            if (item == null) { _detail.Text = "Chon mot part truoc khi tai."; return; }
            if (!item.DownloadCapable) { _detail.Text = "Part khong kha dung de tai (PENDING_CACHE / UNAVAILABLE)."; return; }
            Run(() =>
            {
                var request = new CatalogDownloadRequest
                {
                    VersionId = item.VersionId,
                    FileName = item.FileName,
                    DeviceId = _device.Text
                };
                var result = _facade.Download(request, null, System.Threading.CancellationToken.None);
                if (!result.Success || !result.Verified)
                {
                    _detail.Text = "Download rejected: " + result.ErrorCode + " - " + result.Message +
                                   (result.FileRetained ? " (verified file retained)" : "");
                    return;
                }
                using (var import = new ImportEdzForm(new[] { result.FinalPath }))
                    import.ShowDialog(this);
            }, "CatalogBrowser.DownloadAndImport");
        }
    }
}
