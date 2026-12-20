using System;
using System.Drawing;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Oumijia.EplanUi
{
    /// <summary>Searches the private OUMIJIA EDZ catalog and downloads verified single-part EDZ files.</summary>
    public sealed class EdzLibraryForm : Form
    {
        private readonly TextBox _query = new TextBox();
        private readonly ComboBox _brand = new ComboBox();
        private readonly Button _search = new EdzActionButton();
        private readonly Button _download = new EdzActionButton();
        private readonly Button _downloadImport = new EdzActionButton();
        private readonly Button _settings = new EdzActionButton();
        private readonly Label _status = new Label();
        private readonly Label _detail = new Label();
        private readonly DataGridView _grid = new DataGridView();
        private readonly ProgressBar _progress = new ProgressBar();
        private EdzLibraryApiClient _client;
        private bool _busy;

        public EdzLibraryForm()
        {
            EdzDialogStyle.ApplyForm(this, "Tool Oumijia — Kho EDZ");
            ClientSize = new Size(1120, 760);
            MinimumSize = new Size(980, 680);
            BuildUi();
            Load += async delegate { await ConnectAndSearchAsync(); };
            FormClosing += delegate(object sender, FormClosingEventArgs e)
            {
                // Do not dispose the form while a verified transfer is still writing progress/UI state.
                if (_busy)
                {
                    e.Cancel = true;
                    _status.Text = "Đang tải EDZ. Vui lòng đợi tải hoàn tất trước khi đóng cửa sổ.";
                }
            };
        }

        private void BuildUi()
        {
            var header = new Panel { Dock = DockStyle.Top, Height = 42, Padding = new Padding(10, 4, 10, 2) };
            var title = new Label
            {
                Text = "Kho EDZ OUMIJIA", Dock = DockStyle.Left, Width = 260,
                TextAlign = ContentAlignment.MiddleLeft, Font = new Font("Segoe UI", 10F, FontStyle.Bold)
            };
            _settings.Text = "Kết nối";
            _settings.Width = 88;
            _settings.Dock = DockStyle.Right;
            header.Controls.Add(_settings);
            header.Controls.Add(title);
            _settings.Click += async delegate { await ConfigureAsync(); };

            var searchBar = new TableLayoutPanel
            {
                Dock = DockStyle.Top, Height = 46, Padding = new Padding(10, 4, 10, 4),
                ColumnCount = 3, RowCount = 1
            };
            searchBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            searchBar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 190));
            searchBar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 100));
            _query.Dock = DockStyle.Fill;
            _query.AccessibleName = "Mã hàng, tên file hoặc hãng sản xuất";
            _query.KeyDown += async (s, e) =>
            {
                if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; await SearchAsync(); }
            };
            _brand.Dock = DockStyle.Fill;
            _brand.DropDownStyle = ComboBoxStyle.DropDown;
            _brand.Items.AddRange(new object[] { "Tất cả hãng", "Siemens", "Schneider Electric", "ABB",
                "Mitsubishi Electric", "Festo", "Rittal", "Omron" });
            _brand.Text = "Tất cả hãng";
            _search.Text = "Tìm kiếm";
            _search.Dock = DockStyle.Fill;
            _search.Click += async delegate { await SearchAsync(); };
            searchBar.Controls.Add(_query, 0, 0);
            searchBar.Controls.Add(_brand, 1, 0);
            searchBar.Controls.Add(_search, 2, 0);

            var split = new SplitContainer
            {
                Dock = DockStyle.Fill, Orientation = Orientation.Vertical, SplitterDistance = 650,
                FixedPanel = FixedPanel.None
            };
            split.Panel1.Padding = new Padding(10, 4, 4, 4);
            ConfigureGrid();
            split.Panel1.Controls.Add(_grid);

            var detailPanel = new Panel { Dock = DockStyle.Fill, Padding = new Padding(10, 6, 10, 6) };
            _detail.Dock = DockStyle.Fill;
            _detail.TextAlign = ContentAlignment.TopLeft;
            _detail.Font = new Font("Segoe UI", 9F);
            detailPanel.Controls.Add(_detail);
            split.Panel2.Controls.Add(detailPanel);

            var bottom = new Panel { Dock = DockStyle.Bottom, Height = 76, Padding = new Padding(10, 4, 10, 8) };
            var actions = new FlowLayoutPanel
            {
                Dock = DockStyle.Right, Width = 300, FlowDirection = FlowDirection.RightToLeft,
                WrapContents = false
            };
            _downloadImport.Text = "Tải & nhập EPLAN";
            _downloadImport.Width = 142;
            _downloadImport.Height = 32;
            _downloadImport.Enabled = false;
            _downloadImport.Click += async delegate { await DownloadSelectedAsync(true); };
            _download.Text = "Tải EDZ";
            _download.Width = 100;
            _download.Height = 32;
            _download.Enabled = false;
            _download.Click += async delegate { await DownloadSelectedAsync(false); };
            actions.Controls.Add(_downloadImport);
            actions.Controls.Add(_download);

            _status.Dock = DockStyle.Top;
            _status.Height = 24;
            _progress.Dock = DockStyle.Bottom;
            _progress.Height = 12;
            _progress.Visible = false;
            bottom.Controls.Add(actions);
            bottom.Controls.Add(_status);
            bottom.Controls.Add(_progress);

            Controls.Add(split);
            Controls.Add(bottom);
            Controls.Add(searchBar);
            Controls.Add(header);
            EdzTheme.Attach(this, header, title, _downloadImport, null, _settings);
        }

        private void ConfigureGrid()
        {
            _grid.Dock = DockStyle.Fill;
            _grid.ReadOnly = true;
            _grid.AllowUserToAddRows = false;
            _grid.AllowUserToDeleteRows = false;
            _grid.AllowUserToResizeRows = false;
            _grid.RowHeadersVisible = false;
            _grid.MultiSelect = false;
            _grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
            _grid.AutoGenerateColumns = false;
            _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "PartNumber", HeaderText = "Mã hàng", Width = 150 });
            _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Brand", HeaderText = "Hãng", Width = 140 });
            _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "FileName", HeaderText = "File EDZ", AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill });
            _grid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Size", HeaderText = "Dung lượng", Width = 90 });
            _grid.SelectionChanged += delegate { ShowSelectedDetails(); };
            _grid.CellDoubleClick += async delegate { await DownloadSelectedAsync(false); };
        }

        private async Task ConnectAndSearchAsync()
        {
            var settings = EdzLibrarySettingsStore.Load();
            if (settings == null)
            {
                using (var dialog = new EdzLibrarySettingsForm())
                {
                    if (dialog.ShowDialog(this) != DialogResult.OK)
                    {
                        _status.Text = "Chưa cấu hình kết nối kho EDZ.";
                        return;
                    }
                }
                settings = EdzLibrarySettingsStore.Load();
            }
            try
            {
                _client = new EdzLibraryApiClient(settings);
                if (!await _client.HealthAsync()) throw new InvalidOperationException("API health check không thành công.");
                _status.Text = "Đã kết nối kho OUMIJIA.";
                await SearchAsync();
            }
            catch (Exception ex) { _status.Text = "Không kết nối được kho EDZ: " + ex.Message; }
        }

        private async Task ConfigureAsync()
        {
            using (var dialog = new EdzLibrarySettingsForm())
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
            await ConnectAndSearchAsync();
        }

        private async Task SearchAsync()
        {
            if (_busy) return;
            if (_client == null) { await ConnectAndSearchAsync(); return; }
            SetBusy(true);
            _status.Text = "Đang tìm kiếm...";
            try
            {
                string brand = _brand.Text.Trim();
                if (String.Equals(brand, "Tất cả hãng", StringComparison.OrdinalIgnoreCase)) brand = "";
                EdzLibrarySearchResponse result = await _client.SearchAsync(_query.Text.Trim(), brand, 100, 0);
                _grid.Rows.Clear();
                if (result.Items != null)
                {
                    foreach (EdzLibraryItem item in result.Items)
                    {
                        int row = _grid.Rows.Add(item.PartNumber ?? "", item.Brand ?? "", item.FileName ?? "", FormatBytes(item.SizeBytes));
                        _grid.Rows[row].Tag = item;
                    }
                }
                if (_grid.Rows.Count > 0) _grid.Rows[0].Selected = true;
                ShowSelectedDetails();
                _status.Text = String.Format("Tìm thấy {0} kết quả (hiển thị {1}).", result.Total, _grid.Rows.Count);
            }
            catch (Exception ex) { _status.Text = "Tìm kiếm thất bại: " + ex.Message; }
            finally { SetBusy(false); }
        }

        private void ShowSelectedDetails()
        {
            EdzLibraryItem item = SelectedItem();
            _download.Enabled = item != null && !_busy;
            _downloadImport.Enabled = item != null && !_busy;
            if (item == null) { _detail.Text = "Chọn một linh kiện để xem thông tin."; return; }
            _detail.Text =
                "THÔNG TIN EDZ\r\n\r\n" +
                "Mã hàng: " + Value(item.PartNumber) + "\r\n" +
                "Hãng sản xuất: " + Value(item.Brand) + "\r\n" +
                "Tên file: " + Value(item.FileName) + "\r\n" +
                "Dung lượng: " + FormatBytes(item.SizeBytes) + "\r\n" +
                "Nguồn: " + Value(item.Origin) + "\r\n" +
                "Xác minh: " + Value(item.Validation) + "\r\n\r\n" +
                "SHA-256:\r\n" + (String.IsNullOrWhiteSpace(item.Sha256)
                    ? "Chưa có trong kho — sẽ xác minh khi tải." : item.Sha256) + "\r\n\r\n" +
                "File EDZ được lấy từ kho Telegram và kiểm tra dung lượng + SHA-256 trước khi lưu.";
        }

        private async Task DownloadSelectedAsync(bool importAfterDownload)
        {
            EdzLibraryItem item = SelectedItem();
            if (item == null || _client == null || _busy) return;
            SetBusy(true);
            _progress.Visible = true;
            _progress.Minimum = 0;
            _progress.Maximum = 1000;
            _progress.Value = 0;
            string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "OUMIJIA-EDZ");
            try
            {
                _status.Text = "Đang yêu cầu server tải " + item.FileName + "...";
                string file = await _client.DownloadVerifiedAsync(item, folder, delegate(long done, long total)
                {
                    if (IsDisposed || !IsHandleCreated) return;
                    try
                    {
                        BeginInvoke((MethodInvoker)delegate
                        {
                            if (IsDisposed) return;
                            int value = total <= 0 ? 0 : (int)Math.Max(0, Math.Min(1000, done * 1000 / total));
                            _progress.Value = value;
                            _status.Text = "Đang tải: " + FormatBytes(done) + " / " + FormatBytes(total);
                        });
                    }
                    catch { }
                });
                _status.Text = "Đã tải và xác minh: " + file;
                if (importAfterDownload)
                {
                    using (var form = new ImportEdzForm(new[] { file })) form.ShowDialog(this);
                }
                else
                {
                    MessageBox.Show(this, "File EDZ đã tải và xác minh SHA-256 thành công:\r\n" + file,
                        "Tool Oumijia", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
            }
            catch (Exception ex)
            {
                _status.Text = "Tải EDZ thất bại: " + ex.Message;
                MessageBox.Show(this, ex.Message, "Tool Oumijia", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                _progress.Visible = false;
                SetBusy(false);
            }
        }

        private EdzLibraryItem SelectedItem()
        {
            return _grid.SelectedRows.Count == 0 ? null : _grid.SelectedRows[0].Tag as EdzLibraryItem;
        }

        private void SetBusy(bool busy)
        {
            _busy = busy;
            _search.Enabled = !busy;
            _settings.Enabled = !busy;
            _query.Enabled = !busy;
            _brand.Enabled = !busy;
            _download.Enabled = !busy && SelectedItem() != null;
            _downloadImport.Enabled = !busy && SelectedItem() != null;
        }

        private static string Value(string value)
        {
            return String.IsNullOrWhiteSpace(value) ? "—" : value;
        }

        private static string FormatBytes(long bytes)
        {
            string[] units = { "B", "KB", "MB", "GB" };
            double value = Math.Max(0, bytes);
            int unit = 0;
            while (value >= 1024 && unit < units.Length - 1) { value /= 1024; unit++; }
            return String.Format("{0:0.##} {1}", value, units[unit]);
        }
    }
}
