using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Oumijia.EplanUi
{
    /// <summary>
    /// Thư viện EDZ — tra cứu part (tên file EDZ bỏ đuôi .edz) trên Worker OUMIJIA,
    /// đưa part vào danh sách chờ tải (Yêu cầu tải) rồi tải + xác minh SHA-256 các part đã tick
    /// và mở hộp Nhập EDZ. Giao diện dark-only theo mockup đã duyệt.
    /// </summary>
    public sealed class EdzLibraryForm : Form
    {
        // ----- toolbar trái
        private readonly Button _settings = new EdzActionButton();
        private readonly Button _request = new EdzActionButton();
        private readonly Button _logButton = new EdzActionButton();

        // ----- ô tra cứu bên phải + nút Tìm kiếm
        private readonly TextBox _query = new TextBox();
        private readonly Button _check = new EdzActionButton();

        // ----- footer: log 1 dòng + nút chính + progress
        private readonly EdzFooterBar _footer;
        private readonly Button _downloadImport;
        private readonly EdzProgressBar _progress;
        private readonly TextBox _status;
        private readonly List<string> _logLines = new List<string>();

        // ----- cột trái: danh sách part chờ tải (checkbox)
        private readonly ListView _queue = new ListView();
        private readonly List<QueueEntry> _queueEntries = new List<QueueEntry>();

        // ----- cột phải: Danh sách Part (kết quả tra cứu) + chi tiết
        private readonly ListView _results = new ListView();
        private readonly List<LookupEntry> _resultEntries = new List<LookupEntry>();
        private readonly Panel _resultsHost = new Panel();
        private readonly Panel _resultHeader = new Panel();
        private readonly Panel _detailDividerHost = new Panel();
        private readonly Panel _detailsHost = new Panel();
        private readonly EdzPropertyList _details = new EdzPropertyList();
        private readonly SplitContainer _split = new SplitContainer();

        private EdzLibraryApiClient _client;
        private bool _catalogSyncing;
        private bool _catalogReady;
        private EdzLibraryCatalogMeta _catalogMeta;
        private LookupEntry _currentLookup;
        private string _checkedName;
        private bool _resultShown;
        private bool _busy;

        public EdzLibraryForm()
        {
            _footer = new EdzFooterBar("Tải & nhập EDZ", 186, false);
            _downloadImport = _footer.Primary;
            _progress = _footer.Progress;
            _status = _footer.LogLine;
            EdzDialogStyle.ApplyForm(this, "Thư viện EDZ");
            BuildUi();
            _downloadImport.AccessibleName = "Tải và nhập EDZ";
            _catalogMeta = EdzLibraryCatalogStore.LoadMeta();
            _catalogReady = _catalogMeta != null && EdzLibraryCatalogStore.Exists;
            _downloadImport.Click += async delegate { await DownloadAsync(); };
            Load += async delegate { await ConnectAsync(true); };
            FormClosing += delegate(object sender, FormClosingEventArgs e)
            {
                // Do not dispose the form while a verified transfer is still writing progress/UI state.
                if (_busy)
                {
                    e.Cancel = true;
                    Log("Đang xử lý EDZ. Vui lòng đợi hoàn tất trước khi đóng cửa sổ.");
                }
            };
        }

        // ================================================================ giao diện

        private void BuildUi()
        {
            _status.AccessibleName = "Dòng nhật ký gần nhất";

            // ----- vùng trên: toolbar trái + ô tra cứu phải, hàng gợi ý bên dưới
            var top = new Panel
            {
                Dock = DockStyle.Top,
                Height = 54,
                BackColor = EdzDialogStyle.WindowBg,
                Padding = new Padding(EdzDialogStyle.WindowMargin, 7, 10, 0)
            };
            var topGrid = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 2,
                RowCount = 2,
                BackColor = EdzDialogStyle.WindowBg,
                Margin = new Padding(0),
                Padding = new Padding(0)
            };
            topGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
            topGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
            topGrid.RowStyles.Add(new RowStyle(SizeType.Absolute, 24f));
            topGrid.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

            var toolbar = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                WrapContents = false,
                FlowDirection = FlowDirection.LeftToRight,
                BackColor = EdzDialogStyle.WindowBg,
                Margin = new Padding(0),
                Padding = new Padding(0)
            };
            ConfigureToolbarButton(_settings, "Cấu hình", "Cấu hình kết nối Worker OUMIJIA");
            ConfigureToolbarButton(_request, "Yêu cầu tải", "Đưa part đang tra cứu vào danh sách chờ tải");
            ConfigureToolbarButton(_logButton, "Nhật ký", "Xem toàn bộ nhật ký");
            _settings.Click += async delegate { await ConfigureAsync(); };
            _request.Click += async delegate { await RequestAsync(); };
            _logButton.Click += delegate { ShowLog(); };
            toolbar.Controls.Add(_settings);
            toolbar.Controls.Add(_request);
            toolbar.Controls.Add(_logButton);
            topGrid.Controls.Add(toolbar, 0, 0);

            var searchRow = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 2,
                RowCount = 1,
                BackColor = EdzDialogStyle.WindowBg,
                Margin = new Padding(0),
                Padding = new Padding(0)
            };
            searchRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            searchRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 104f));
            searchRow.RowStyles.Add(new RowStyle(SizeType.Absolute, 24f));

            _query.AccessibleName = "Tên part (tên file EDZ, không cần đuôi .edz)";
            // Never let a suggestion list replace the part name the user typed (C3 #3).
            _query.AutoCompleteMode = AutoCompleteMode.None;
            _query.AutoCompleteSource = AutoCompleteSource.None;
            _query.AutoCompleteCustomSource = null;
            _query.KeyDown += async (s, e) =>
            {
                if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; await CheckAsync(); }
            };
            _query.TextChanged += delegate
            {
                if (_busy || !_resultShown) return;
                if (_checkedName != null &&
                    String.Equals(NormalizePartName(_query.Text), _checkedName, StringComparison.Ordinal)) return;
                ClearCurrentLookup();
            };
            Panel searchHost = EdzDialogStyle.CreateInputHost(_query, "Tên part: ABB.123", 24);
            searchHost.Dock = DockStyle.Fill;
            searchHost.Margin = new Padding(0);
            searchRow.Controls.Add(searchHost, 0, 0);

            _check.Text = "Tìm kiếm";
            _check.AccessibleName = "Tìm kiếm part";
            EdzDialogStyle.ApplyToolbarButton(_check);
            _check.Dock = DockStyle.Fill;
            _check.Margin = new Padding(6, 0, 0, 0);
            _check.Click += async delegate { await CheckAsync(); };
            searchRow.Controls.Add(_check, 1, 0);
            topGrid.Controls.Add(searchRow, 1, 0);

            var hintLeft = new Label { Text = "Tick part cần để nhập vào EPLAN", Margin = new Padding(0) };
            EdzDialogStyle.ApplyHint(hintLeft);
            hintLeft.Margin = new Padding(0);
            hintLeft.Padding = new Padding(10, 1, 0, 0);
            topGrid.Controls.Add(hintLeft, 0, 1);

            var hintRight = new Label { Text = "Tên part là tên file EDZ không gồm đuôi .edz", Margin = new Padding(0) };
            EdzDialogStyle.ApplyHint(hintRight);
            hintRight.Margin = new Padding(0);
            hintRight.Padding = new Padding(9, 1, 0, 0);
            topGrid.Controls.Add(hintRight, 1, 1);

            top.Controls.Add(topGrid);

            // ----- cột trái: danh sách chờ tải (checkbox native, không header)
            EdzDialogStyle.ApplyDarkListView(_queue, true, 26);
            _queue.Dock = DockStyle.Fill;
            _queue.MultiSelect = false;
            _queue.AccessibleName = "Danh sách part chờ tải";
            _queue.Columns.Add("Part", 250);
            _queue.Columns.Add("Trạng thái", 220);
            _queue.Columns.Add("Dung lượng", 100);
            _queue.ItemChecked += delegate { UpdateActionState(); };

            BuildRightPanel();

            Panel queueHost = new Panel
            {
                Dock = DockStyle.Fill, BackColor = EdzDialogStyle.PanelBg,
                Padding = new Padding(8, 6, 8, 8)
            };
            queueHost.Controls.Add(_queue);

            _split.Dock = DockStyle.Fill;
            _split.Orientation = Orientation.Vertical;
            _split.SplitterWidth = 10;
            _split.BackColor = EdzDialogStyle.WindowBg;
            _split.Panel1.BackColor = EdzDialogStyle.PanelBg;
            _split.Panel2.BackColor = EdzDialogStyle.PanelBg;
            _split.Panel1.Controls.Add(queueHost);
            _split.Panel2.Resize += delegate { EdzDialogStyle.AdjustDetailsColumns(_details); };
            _split.SplitterMoved += delegate { EdzDialogStyle.AdjustDetailsColumns(_details); };

            var main = new Panel
            {
                Dock = DockStyle.Fill,
                BackColor = EdzDialogStyle.WindowBg,
                Padding = new Padding(EdzDialogStyle.WindowMargin, 0, 10, 0)
            };
            main.Controls.Add(_split);

            Controls.Add(main);
            Controls.Add(top);
            Controls.Add(_footer);
        }

        private void BuildRightPanel()
        {
            Panel right = new Panel { Dock = DockStyle.Fill, BackColor = EdzDialogStyle.PanelBg, Padding = new Padding(0) };

            // Chi tiết (fill phần còn lại, ẩn khi chưa có kết quả tra cứu).
            _detailsHost.Dock = DockStyle.Fill;
            _detailsHost.BackColor = EdzDialogStyle.PanelBg;
            _detailsHost.Padding = new Padding(9, 4, 8, 8);
            _detailsHost.Visible = false;
            EdzDialogStyle.ApplyDetails(_details);
            _details.DoubleClick += delegate
            {
                if (_details.SelectedItems.Count == 0) return;
                ListViewItem row = _details.SelectedItems[0];
                if (row.SubItems.Count < 2) return;
                string value = row.SubItems[1].Text;
                if (String.IsNullOrEmpty(value) || value == "—") return;
                try { Clipboard.SetText(value); Log("Đã copy giá trị vào clipboard."); }
                catch (Exception ex) { Log("Không copy được: " + ex.Message); }
            };
            _detailsHost.Controls.Add(_details);

            // Đường phân cách mảnh phía trên phần chi tiết.
            _detailDividerHost.Dock = DockStyle.Top;
            _detailDividerHost.Height = 1;
            _detailDividerHost.BackColor = EdzDialogStyle.PanelBg;
            _detailDividerHost.Padding = new Padding(9, 0, 16, 0);
            _detailDividerHost.Visible = false;
            _detailDividerHost.Controls.Add(new Panel { Dock = DockStyle.Fill, BackColor = EdzDialogStyle.BorderColor });

            // Danh sách kết quả tra cứu (ẩn khi chưa tra cứu).
            _resultsHost.Dock = DockStyle.Top;
            _resultsHost.Height = 28;
            _resultsHost.BackColor = EdzDialogStyle.PanelBg;
            _resultsHost.Padding = new Padding(9, 0, 16, 0);
            _resultsHost.Visible = false;
            EdzDialogStyle.ApplyDarkListView(_results, false, 26);
            _results.Dock = DockStyle.Fill;
            _results.MultiSelect = false;
            _results.AccessibleName = "Danh sách Part";
            _results.Columns.Add("Part", 240);
            _results.Columns.Add("Trạng thái", 210);
            _results.Columns.Add("Dung lượng", 120);
            _results.SelectedIndexChanged += delegate { OnResultSelected(); };
            _resultsHost.Controls.Add(_results);

            Panel line2 = CreateInsetLine(Color.White);
            Panel headerHost = new Panel
            {
                Dock = DockStyle.Top, Height = 24, BackColor = EdzDialogStyle.PanelBg,
                Padding = new Padding(9, 0, 16, 0)
            };
            _resultHeader.Dock = DockStyle.Fill;
            _resultHeader.BackColor = EdzDialogStyle.PanelBg;
            _resultHeader.Visible = false;
            var headerGrid = new TableLayoutPanel
            {
                Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1,
                BackColor = EdzDialogStyle.PanelBg, Margin = new Padding(0), Padding = new Padding(0)
            };
            headerGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 240f));
            headerGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 210f));
            headerGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            headerGrid.Controls.Add(CreateHeaderLabel("Part"), 0, 0);
            headerGrid.Controls.Add(CreateHeaderLabel("Trạng thái"), 1, 0);
            headerGrid.Controls.Add(CreateHeaderLabel("Dung lượng"), 2, 0);
            _resultHeader.Controls.Add(headerGrid);
            headerHost.Controls.Add(_resultHeader);
            Panel line1 = CreateInsetLine(Color.White);

            var caption = new Label
            {
                Text = "Danh sách Part",
                Dock = DockStyle.Top,
                Height = 47,
                BackColor = EdzDialogStyle.PanelBg,
                ForeColor = EdzDialogStyle.TextPrimary,
                Font = EdzDialogStyle.HeaderFont,
                TextAlign = ContentAlignment.TopLeft,
                Padding = new Padding(9, 6, 0, 0)
            };

            // Dock=Top: control thêm sau nằm trên → thêm ngược thứ tự hiển thị.
            right.Controls.Add(_detailsHost);
            right.Controls.Add(_detailDividerHost);
            right.Controls.Add(_resultsHost);
            right.Controls.Add(line2);
            right.Controls.Add(headerHost);
            right.Controls.Add(line1);
            right.Controls.Add(caption);
            _split.Panel2.Controls.Add(right);
        }

        private static Panel CreateInsetLine(Color color)
        {
            var host = new Panel
            {
                Dock = DockStyle.Top,
                Height = 1,
                BackColor = EdzDialogStyle.PanelBg,
                Padding = new Padding(9, 0, 16, 0),
                Margin = new Padding(0)
            };
            host.Controls.Add(new Panel { Dock = DockStyle.Fill, BackColor = color });
            return host;
        }

        private static Label CreateHeaderLabel(string text)
        {
            return new Label
            {
                Text = text,
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleLeft,
                ForeColor = EdzDialogStyle.TextSecondary,
                BackColor = Color.Transparent,
                Font = EdzDialogStyle.StatusFont,
                Margin = new Padding(0)
            };
        }

        private static void ConfigureToolbarButton(Button button, string text, string accessibleName)
        {
            EdzDialogStyle.ConfigureToolbarButton(button, text, accessibleName);
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            try
            {
                _split.Panel1MinSize = 360;
                _split.Panel2MinSize = 400;
            }
            catch { /* giữ mặc định nếu form chưa đủ rộng */ }
            try { _split.SplitterDistance = Math.Max(380, (int)Math.Round(_split.Width * 0.4913)); }
            catch { /* giữ mặc định */ }
            EdzDialogStyle.AdjustDetailsColumns(_details);
        }

        // ================================================================ kết nối / cấu hình

        private async Task<bool> ConnectAsync(bool promptIfMissing)
        {
            EdzLibraryConnectionSettings settings = EdzLibrarySettingsStore.Load();
            if (settings == null && promptIfMissing)
            {
                using (var dialog = new EdzLibrarySettingsForm())
                {
                    if (dialog.ShowDialog(this) != DialogResult.OK)
                    {
                        _client = null;
                        Log("Chưa cấu hình kết nối Worker EDZ.");
                        UpdateActionState();
                        return false;
                    }
                }
                settings = EdzLibrarySettingsStore.Load();
            }
            if (settings == null)
            {
                _client = null;
                Log("Chưa cấu hình kết nối Worker EDZ.");
                UpdateActionState();
                return false;
            }
            try
            {
                Log("Đang kết nối Worker OUMIJIA...");
                var client = new EdzLibraryApiClient(settings);
                bool healthy = await client.HealthAsync();
                if (!healthy)
                    throw new InvalidOperationException(
                        "Worker OUMIJIA chưa sẵn sàng hoặc địa chỉ không đúng. Bấm Cấu hình để kiểm tra URL và License key.");
                // Health is public; confirm the saved session/key is still accepted before pretending to be connected.
                await client.ValidateSessionAsync();
                _client = client;
                Log("Đã kết nối với thư viện EDZ");
                UpdateActionState();
#pragma warning disable CS4014
                Task catalogSync = EnsureCatalogSyncAsync();
                catalogSync.ContinueWith(delegate(Task t) { }, TaskScheduler.Default);
#pragma warning restore CS4014
                return true;
            }
            catch (Exception ex)
            {
                _client = null;
                string message = DescribeConnectionError(ex);
                if (IsAuthenticationError(ex)) message += " Bấm Cấu hình để nhập License key mới.";
                Log(message);
                UpdateActionState();
                return false;
            }
        }

        // Mirrors the whole catalogue metadata list into the local store in the
        // background. Metadata only: no file bytes are fetched here and no
        // demand is recorded on the Worker. An interrupted sync leaves the
        // previous local catalogue untouched (temp file is discarded).
        private async Task EnsureCatalogSyncAsync()
        {
            if (_catalogSyncing) return;
            _catalogSyncing = true;
            try
            {
                if (_client == null) return;
                EdzLibraryCatalogResponse first = await _client.CatalogAsync(null, null, null, null, 1, null);
                EdzLibraryCatalogMeta existing = EdzLibraryCatalogStore.LoadMeta();
                if (existing != null && EdzLibraryCatalogStore.Exists && existing.Count > 0 &&
                    String.Equals(existing.Etag, first.Data.CatalogEtag, StringComparison.Ordinal))
                {
                    _catalogMeta = existing;
                    _catalogReady = true;
                    Log("Danh mục cục bộ đã cập nhật (" + existing.Count + " part).");
                    return;
                }
                Log("Đang đồng bộ danh mục EDZ về máy (" + first.Data.TotalEstimate + " part)...");
                EdzLibraryCatalogMeta meta;
                using (var writer = new EdzLibraryCatalogStore.SyncWriter())
                {
                    writer.AppendPage(first.Data.Items);
                    string cursor = first.Data.NextCursor;
                    while (!String.IsNullOrEmpty(cursor))
                    {
                        EdzLibraryCatalogResponse page = await _client.CatalogAsync(null, null, null, null, 500, cursor);
                        writer.AppendPage(page.Data.Items);
                        cursor = page.Data.NextCursor;
                        if (writer.Count % 50000 < page.Data.Items.Count)
                            Log("Đang đồng bộ danh mục... " + writer.Count + " part");
                        if (IsDisposed) return;
                    }
                    meta = new EdzLibraryCatalogMeta
                    {
                        Etag = first.Data.CatalogEtag,
                        GeneratedAt = first.Data.SnapshotGeneratedAt,
                        Count = writer.Count,
                        SyncedAt = DateTimeOffset.UtcNow.ToUnixTimeSeconds()
                    };
                    writer.Commit(meta);
                }
                _catalogMeta = meta;
                _catalogReady = true;
                Log("Đã đồng bộ danh mục cục bộ: " + meta.Count + " part. Tìm kiếm sẽ chạy trong máy.");
            }
            catch (Exception ex)
            {
                if (IsAuthenticationError(ex)) _client = null;
                Log("Đồng bộ danh mục cục bộ thất bại: " + ex.Message + " (vẫn tìm trên server như cũ).");
            }
            finally { _catalogSyncing = false; }
        }

        private static string DescribeConnectionError(Exception ex)
        {
            string message = ex == null ? String.Empty : (ex.Message ?? String.Empty).Trim();
            if (message.Length == 0) return "Không kết nối được Worker OUMIJIA.";
            if (message.StartsWith("Không kết nối được Worker OUMIJIA", StringComparison.OrdinalIgnoreCase) ||
                message.StartsWith("Kết nối Worker OUMIJIA", StringComparison.OrdinalIgnoreCase) ||
                message.StartsWith("Worker OUMIJIA", StringComparison.OrdinalIgnoreCase) ||
                message.StartsWith("Địa chỉ Worker OUMIJIA", StringComparison.OrdinalIgnoreCase))
                return message;
            return "Không kết nối được Worker OUMIJIA: " + message;
        }

        private static bool IsAuthenticationError(Exception ex)
        {
            var api = ex as EdzLibraryApiException;
            return api != null && api.IsAuthenticationError;
        }

        private async Task ConfigureAsync()
        {
            if (_busy) return;
            using (var dialog = new EdzLibrarySettingsForm())
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
            bool connected = await ConnectAsync(false);
            if (!connected)
            {
                ClearCurrentLookup();
                return;
            }
            if ((_query.Text ?? String.Empty).Trim().Length > 0) await CheckAsync();
        }

        private void ShowLog()
        {
            EdzDialogStyle.ShowLogDialog(this, "Nhật ký — Thư viện EDZ", _logLines);
        }

        // ================================================================ tra cứu

        private async Task<bool> CheckAsync()
        {
            if (_busy) return false;
            string rawName = (_query.Text ?? String.Empty).Trim();
            if (rawName.Length == 0)
            {
                if (_catalogReady)
                {
                    ShowLocalMatches(String.Empty, EdzLibraryCatalogStore.Search(String.Empty, 200));
                    return true;
                }
                Log("Vui lòng nhập tên part cần tìm kiếm.");
                _query.Focus();
                return false;
            }
            if (_client == null && !await ConnectAsync(true)) return false;

            if (_catalogReady)
            {
                List<EdzLibraryCatalogEntry> localMatches = EdzLibraryCatalogStore.Search(rawName, 200);
                if (localMatches.Count > 0)
                {
                    ShowLocalMatches(rawName, localMatches);
                    return true;
                }
                Log("Không thấy trong danh mục cục bộ, tìm trực tiếp trên server...");
            }

            SetBusy(true);
            _checkedName = null;
            _resultShown = false;
            Log("Đang tìm kiếm trong kho EDZ...");
            try
            {
                EdzLibraryLookupResponse result = await _client.LookupAsync(rawName);
                _checkedName = NormalizePartName(rawName);
                _resultShown = true;
                string partName = result != null && result.Found && result.Item != null &&
                    !String.IsNullOrWhiteSpace(result.Item.PartName)
                    ? result.Item.PartName : rawName;
                var entry = new LookupEntry
                {
                    Query = rawName,
                    PartName = partName,
                    Response = result
                };
                UpsertResult(entry);
                Log(StatusLine(entry));
                return true;
            }
            catch (Exception ex)
            {
                _checkedName = null;
                _resultShown = true;
                string detail = ex.Message;
                if (IsAuthenticationError(ex))
                {
                    _client = null;
                    detail += "\r\n\r\nPhiên đăng nhập không còn hợp lệ. Bấm Cấu hình để nhập License key mới.";
                }
                var entry = new LookupEntry
                {
                    Query = rawName,
                    PartName = rawName,
                    IsError = true,
                    ErrorMessage = detail,
                    ErrorSummary = ex.Message
                };
                UpsertResult(entry);
                Log(StatusLine(entry));
                return true;
            }
            finally { SetBusy(false); }
        }

        private void ShowLocalMatches(string query, List<EdzLibraryCatalogEntry> matches)
        {
            _checkedName = null;
            _resultShown = true;
            LookupEntry first = null;
            foreach (EdzLibraryCatalogEntry match in matches)
            {
                var response = new EdzLibraryLookupResponse
                {
                    Query = query,
                    Found = true,
                    Status = String.Equals(match.Availability, "AVAILABLE", StringComparison.OrdinalIgnoreCase)
                        ? "available" : "pending",
                    Item = new EdzLibraryItem
                    {
                        PartName = match.PartKey,
                        FileName = match.FileName,
                        SizeBytes = match.SizeBytes,
                        Sha256 = match.Sha256
                    }
                };
                var entry = new LookupEntry { Query = query, PartName = match.PartKey, Response = response };
                UpsertResult(entry);
                if (first == null)
                {
                    foreach (LookupEntry candidate in _resultEntries)
                    {
                        if (String.Equals(NormalizePartName(candidate.PartName ?? candidate.Query),
                            NormalizePartName(match.PartKey), StringComparison.Ordinal))
                        {
                            first = candidate;
                            break;
                        }
                    }
                }
            }
            if (first != null && first.Row != null)
            {
                _results.BeginUpdate();
                try
                {
                    foreach (ListViewItem row in _results.Items) row.Selected = false;
                    first.Row.Selected = true;
                    first.Row.Focused = true;
                }
                finally { _results.EndUpdate(); }
                _currentLookup = first;
                FillDetails(first);
            }
            Log("Tìm thấy " + matches.Count + " part trong danh mục cục bộ." +
                (matches.Count >= 200 ? " Hiển thị 200 kết quả đầu — gõ hẹp từ khóa hơn để lọc." :
                " Bấm vào một part để xem chi tiết, Yêu cầu tải để đưa vào danh sách chờ."));
        }

        private void UpsertResult(LookupEntry entry)
        {
            string key = NormalizePartName(entry.PartName ?? entry.Query);
            LookupEntry existing = null;
            foreach (LookupEntry item in _resultEntries)
            {
                if (String.Equals(NormalizePartName(item.PartName ?? item.Query), key, StringComparison.Ordinal))
                {
                    existing = item;
                    break;
                }
            }
            if (existing != null)
            {
                existing.Query = entry.Query;
                existing.PartName = entry.PartName;
                existing.Response = entry.Response;
                existing.IsError = entry.IsError;
                existing.ErrorMessage = entry.ErrorMessage;
                existing.ErrorSummary = entry.ErrorSummary;
                entry = existing;
            }
            else
            {
                entry.Row = new ListViewItem(new[] { entry.PartName ?? entry.Query ?? String.Empty, String.Empty, String.Empty });
                entry.Row.Tag = entry;
                _resultEntries.Add(entry);
                _results.BeginUpdate();
                try { _results.Items.Add(entry.Row); }
                finally { _results.EndUpdate(); }
            }
            entry.Row.SubItems[0].Text = entry.PartName ?? entry.Query ?? String.Empty;
            entry.Row.SubItems[1].Text = StatusOf(entry);
            entry.Row.SubItems[2].Text = SizeOf(entry);
            entry.Row.ToolTipText = entry.PartName ?? entry.Query ?? String.Empty;
            entry.Row.Tag = entry;

            _resultHeader.Visible = true;
            _resultsHost.Visible = true;
            _resultsHost.Height = Math.Min(Math.Max(1, _resultEntries.Count), 5) * 26 + 2;
            _results.BeginUpdate();
            try
            {
                foreach (ListViewItem row in _results.Items) row.Selected = false;
                entry.Row.Selected = true;
                entry.Row.Focused = true;
            }
            finally { _results.EndUpdate(); }
            _currentLookup = entry;
            FillDetails(entry);
            try { _results.EnsureVisible(_resultEntries.IndexOf(entry)); } catch { }
        }

        private void OnResultSelected()
        {
            if (_results.SelectedItems.Count == 0) return;
            LookupEntry entry = _results.SelectedItems[0].Tag as LookupEntry;
            if (entry == null) return;
            _currentLookup = entry;
            FillDetails(entry);
            UpdateActionState();
        }

        private static string StatusOf(LookupEntry entry)
        {
            if (entry == null) return "—";
            if (entry.IsError) return "Lỗi";
            EdzLibraryLookupResponse response = entry.Response;
            if (response == null) return "—";
            if (!response.Found) return "Không có trong kho";
            if (String.Equals(response.Status, "available", StringComparison.OrdinalIgnoreCase)) return "Sẵn sàng tải";
            if (String.Equals(response.Status, "pending", StringComparison.OrdinalIgnoreCase)) return "Đã ghi nhận yêu cầu tải";
            return Value(response.Status);
        }

        private static string SizeOf(LookupEntry entry)
        {
            EdzLibraryLookupResponse response = entry == null ? null : entry.Response;
            if (response == null || !response.Found || response.Item == null || response.Item.SizeBytes <= 0) return "—";
            if (!String.Equals(response.Status, "available", StringComparison.OrdinalIgnoreCase)) return "—";
            return FormatBytes(response.Item.SizeBytes);
        }

        private static string MessageOf(LookupEntry entry)
        {
            if (entry == null) return String.Empty;
            if (entry.IsError) return Value(entry.ErrorMessage);
            EdzLibraryLookupResponse response = entry.Response;
            if (response == null) return String.Empty;
            if (!response.Found)
            {
                return "Part \"" + (entry.Query ?? entry.PartName) + "\" không có trong kho EDZ OUMIJIA.\r\n\r\n" +
                    "Kiểm tra lại chính tả tên part (ví dụ BAL.BCC0CPR) hoặc liên hệ quản trị để bổ sung file EDZ.";
            }
            if (String.Equals(response.Status, "available", StringComparison.OrdinalIgnoreCase))
            {
                return "File đã có trong kho R2. Bấm Yêu cầu tải để đưa vào danh sách chờ, rồi bấm Tải & nhập EDZ.\r\n" +
                    "Tool tải trực tiếp từ kho R2 và kiểm tra dung lượng + SHA-256 trước khi lưu.";
            }
            if (String.Equals(response.Status, "pending", StringComparison.OrdinalIgnoreCase))
            {
                return "Part có trong danh mục nhưng file EDZ chưa có trong cache R2 (kho tải lên theo yêu cầu).\r\n" +
                    "Đã ghi nhận yêu cầu tải; chờ Sync Agent đưa file EDZ lên kho R2, sau đó bấm Tìm kiếm lại sau ít phút.";
            }
            return "Trạng thái: " + Value(response.Status);
        }

        private static string StatusLine(LookupEntry entry)
        {
            if (entry == null) return String.Empty;
            if (entry.IsError) return "Tìm kiếm thất bại: " + Value(entry.ErrorSummary ?? entry.ErrorMessage);
            EdzLibraryLookupResponse response = entry.Response;
            if (response == null) return String.Empty;
            if (!response.Found) return "Không tìm thấy part trong kho.";
            if (String.Equals(response.Status, "available", StringComparison.OrdinalIgnoreCase))
                return "Part sẵn sàng tải: " + (response.Item != null ? Value(response.Item.FileName) : (entry.PartName ?? entry.Query));
            if (String.Equals(response.Status, "pending", StringComparison.OrdinalIgnoreCase))
                return "Đã ghi nhận yêu cầu tải part — chờ Sync Agent tải lên kho R2, sau đó bấm Tìm kiếm lại.";
            return "Trạng thái part: " + Value(response.Status);
        }

        private void FillDetails(LookupEntry entry)
        {
            _details.BeginUpdate();
            try
            {
                _details.Items.Clear();
                if (entry == null) return;
                EdzLibraryLookupResponse response = entry.Response;
                EdzLibraryItem item = response != null && response.Found ? response.Item : null;
                AddDetail("Part", item != null && !String.IsNullOrWhiteSpace(item.PartName)
                    ? item.PartName : Value(entry.PartName ?? entry.Query));
                AddDetail("File EDZ", item != null ? Value(item.FileName) : "—");
                AddDetail("Dung lượng", item != null && item.SizeBytes > 0 ? FormatBytes(item.SizeBytes) : "—");
                AddDetail("SHA-256", item != null ? Value(item.Sha256) : "—");
                AddDetail("Trạng thái", StatusOf(entry));
                AddDetail("Thông báo", MessageOf(entry));
            }
            finally
            {
                _details.EndUpdate();
                _detailsHost.Visible = true;
                _detailDividerHost.Visible = true;
                EdzDialogStyle.AdjustDetailsColumns(_details);
                _details.FitColumnsAfterLayout();
            }
        }

        private void AddDetail(string name, string value)
        {
            var row = new ListViewItem(name ?? String.Empty);
            row.SubItems.Add(String.IsNullOrWhiteSpace(value) ? "—" : value);
            row.ToolTipText = row.SubItems[1].Text;
            _details.Items.Add(row);
        }

        private void ClearCurrentLookup()
        {
            _currentLookup = null;
            _checkedName = null;
            _resultShown = false;
            UpdateActionState();
        }

        // ================================================================ yêu cầu tải

        private async Task RequestAsync()
        {
            if (_busy) return;
            string query = (_query.Text ?? String.Empty).Trim();
            LookupEntry entry = _currentLookup;
            bool matchesQuery = entry != null && query.Length > 0 &&
                String.Equals(NormalizePartName(entry.PartName ?? entry.Query), NormalizePartName(query), StringComparison.Ordinal);
            if (!matchesQuery)
            {
                if (query.Length == 0)
                {
                    Log("Vui lòng nhập tên part cần yêu cầu tải.");
                    _query.Focus();
                    return;
                }
                // Tra cứu tên đang chọn trước (part pending sẽ được Worker ghi nhận demand).
                bool completed = await CheckAsync();
                if (!completed) return;
                entry = _currentLookup;
            }
            if (entry == null || entry.IsError || entry.Response == null || !entry.Response.Found)
            {
                Log("Chỉ có thể yêu cầu tải part có trong kho EDZ OUMIJIA.");
                return;
            }
            if (_client == null && !await ConnectAsync(true)) return;

            SetBusy(true);
            try
            {
                string partName = entry.PartName ?? entry.Query;
                EdzLibraryLookupResponse response = entry.Response;
                bool pending = String.Equals(response.Status, "pending", StringComparison.OrdinalIgnoreCase);
                if (pending)
                {
                    // Ghi nhận yêu cầu tải: lookup part đang chờ sẽ ghi demand phía Worker.
                    Log("Đang ghi nhận yêu cầu tải " + partName + "...");
                    try
                    {
                        response = await _client.LookupAsync(partName);
                        entry.Response = response;
                        entry.Row.SubItems[1].Text = StatusOf(entry);
                        entry.Row.SubItems[2].Text = SizeOf(entry);
                        FillDetails(entry);
                    }
                    catch (Exception ex)
                    {
                        bool auth = IsAuthenticationError(ex);
                        if (auth) _client = null;
                        Log("Không ghi nhận được yêu cầu tải: " + ex.Message +
                            (auth ? " Phiên đăng nhập không còn hợp lệ; bấm Cấu hình để nhập License key mới." : String.Empty));
                        return;
                    }
                }

                bool available = String.Equals(response.Status, "available", StringComparison.OrdinalIgnoreCase);
                string displayName = response.Item != null && !String.IsNullOrWhiteSpace(response.Item.PartName)
                    ? response.Item.PartName : partName;
                QueueEntry queued = FindQueue(displayName);
                if (queued == null)
                {
                    queued = new QueueEntry { PartName = displayName, Response = response };
                    queued.Row = new ListViewItem(new[] { queued.PartName, String.Empty, String.Empty })
                    {
                        Tag = queued,
                        Checked = true,
                        ToolTipText = queued.PartName
                    };
                    _queueEntries.Add(queued);
                    _queue.BeginUpdate();
                    try { _queue.Items.Add(queued.Row); }
                    finally { _queue.EndUpdate(); }
                }
                else
                {
                    queued.Response = response;
                    queued.Row.Checked = true;
                }
                UpdateQueueRow(queued);
                queued.Row.Selected = true;
                if (available)
                    Log("Đã thêm part " + queued.PartName + " vào danh sách chờ tải.");
                else
                    Log("Đã ghi nhận yêu cầu tải " + queued.PartName + " — đã thêm vào danh sách chờ tải.");
            }
            finally
            {
                SetBusy(false);
            }
        }

        private QueueEntry FindQueue(string partName)
        {
            string key = NormalizePartName(partName);
            foreach (QueueEntry entry in _queueEntries)
            {
                if (String.Equals(NormalizePartName(entry.PartName), key, StringComparison.Ordinal)) return entry;
            }
            return null;
        }

        private static void UpdateQueueRowFields(QueueEntry entry)
        {
            if (entry == null || entry.Row == null) return;
            EdzLibraryLookupResponse response = entry.Response;
            bool available = response != null && response.Found &&
                String.Equals(response.Status, "available", StringComparison.OrdinalIgnoreCase);
            bool pending = response != null && response.Found &&
                String.Equals(response.Status, "pending", StringComparison.OrdinalIgnoreCase);
            string status = available ? "Sẵn sàng tải" : pending ? "Đã ghi nhận yêu cầu tải" : "Chưa sẵn sàng";
            entry.Row.SubItems[0].Text = entry.PartName;
            entry.Row.SubItems[1].Text = status;
            entry.Row.SubItems[2].Text = available && response.Item != null ? FormatBytes(response.Item.SizeBytes) : "—";
            entry.Row.ToolTipText = entry.PartName;
        }

        private static void UpdateQueueRow(QueueEntry entry)
        {
            UpdateQueueRowFields(entry);
        }

        // ================================================================ tải & nhập

        private async Task DownloadAsync()
        {
            if (_busy) return;
            var checkedEntries = new List<QueueEntry>();
            foreach (QueueEntry entry in _queueEntries)
                if (entry.Row != null && entry.Row.Checked) checkedEntries.Add(entry);
            if (checkedEntries.Count == 0)
            {
                Log("Chưa chọn part nào để tải. Bấm Yêu cầu tải để thêm part vào danh sách chờ rồi tick part cần tải.");
                return;
            }
            if (checkedEntries.Count > 10)
            {
                Log("Chỉ tải tối đa 10 file EDZ mỗi lần. Bỏ chọn bớt part rồi bấm Tải & nhập EDZ lại.");
                return;
            }
            if (_client == null && !await ConnectAsync(true)) return;

            SetBusy(true);
            var downloaded = new List<string>();
            var errors = new List<string>();
            try
            {
                // Refresh checked parts first: lookup a pending part records demand and may make it ready.
                foreach (QueueEntry entry in checkedEntries)
                {
                    bool available = entry.Response != null && entry.Response.Found &&
                        String.Equals(entry.Response.Status, "available", StringComparison.OrdinalIgnoreCase);
                    if (available) continue;
                    try
                    {
                        Log("Đang kiểm tra lại " + entry.PartName + "...");
                        EdzLibraryLookupResponse fresh = await _client.LookupAsync(entry.PartName);
                        entry.Response = fresh;
                        UpdateQueueRow(entry);
                    }
                    catch (Exception ex)
                    {
                        if (IsAuthenticationError(ex)) _client = null;
                        errors.Add(entry.PartName + ": " + ex.Message);
                        if (_client == null) break;
                    }
                }

                var ready = new List<QueueEntry>();
                foreach (QueueEntry entry in checkedEntries)
                {
                    if (entry.Response != null && entry.Response.Found &&
                        String.Equals(entry.Response.Status, "available", StringComparison.OrdinalIgnoreCase) &&
                        entry.Response.Item != null && !String.IsNullOrWhiteSpace(entry.Response.Item.Sha256))
                        ready.Add(entry);
                }
                int pendingCount = checkedEntries.Count - ready.Count;
                if (_client == null)
                {
                    if (errors.Count > 0)
                    {
                        Log("Tải & nhập EDZ thất bại: " + errors[0]);
                        MessageBox.Show(this, String.Join("\r\n", errors.ToArray()), "Tool Oumijia",
                            MessageBoxButtons.OK, MessageBoxIcon.Error);
                    }
                    return;
                }
                if (ready.Count == 0)
                {
                    if (pendingCount > 0 && errors.Count == 0)
                        Log("Part đã chọn chưa sẵn sàng tải — đã ghi nhận yêu cầu tải, vui lòng bấm Tải & nhập EDZ lại sau ít phút.");
                    if (errors.Count > 0)
                    {
                        Log("Tải & nhập EDZ thất bại: " + errors[0]);
                        MessageBox.Show(this, String.Join("\r\n", errors.ToArray()), "Tool Oumijia",
                            MessageBoxButtons.OK, MessageBoxIcon.Error);
                    }
                    return;
                }

                _progress.Visible = true;
                _progress.Reset();
                long totalBytes = 0;
                foreach (QueueEntry entry in ready) totalBytes += Math.Max(0, entry.Response.Item.SizeBytes);
                long completedBytes = 0;
                string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "OUMIJIA-EDZ");
                foreach (QueueEntry entry in ready)
                {
                    EdzLibraryItem item = entry.Response.Item;
                    string partName = entry.PartName;
                    entry.Row.SubItems[1].Text = "Đang tải...";
                    Log("Đang yêu cầu liên kết tải " + item.FileName + "...");
                    long baseBytes = completedBytes;
                    long allBytes = totalBytes;
                    try
                    {
                        string file = await _client.DownloadVerifiedAsync(item, partName, folder,
                            delegate(long done, long total)
                            {
                                if (IsDisposed || !IsHandleCreated) return;
                                try
                                {
                                    BeginInvoke((MethodInvoker)delegate
                                    {
                                        if (IsDisposed) return;
                                        _progress.SetProgress(baseBytes + done, allBytes);
                                        _status.Text = total > 0 && done >= total
                                            ? "Đã nhận đủ dữ liệu, đang kiểm tra SHA-256..."
                                            : "Đang tải: " + FormatBytes(done) + " / " + FormatBytes(total);
                                    });
                                }
                                catch { }
                            });
                        completedBytes += Math.Max(0, item.SizeBytes);
                        downloaded.Add(file);
                        entry.Row.SubItems[1].Text = "Đã tải";
                        Log("Đã tải và xác minh: " + file);
                    }
                    catch (Exception ex)
                    {
                        string message = ex.Message;
                        if (IsAuthenticationError(ex))
                        {
                            _client = null;
                            message += " Phiên đăng nhập không còn hợp lệ; bấm Cấu hình để nhập License key mới.";
                        }
                        entry.Row.SubItems[1].Text = "Lỗi tải";
                        errors.Add(partName + ": " + message);
                        Log("Tải & nhập EDZ thất bại (" + partName + "): " + ex.Message);
                        if (_client == null) break;
                    }
                }
                _progress.Visible = false;

                if (downloaded.Count > 0)
                {
                    Log("Đã tải và xác minh " + downloaded.Count + " part. Mở Nhập EDZ...");
                    using (var form = new ImportEdzForm(downloaded)) form.ShowDialog(this);
                    Log("Đã tải xong " + downloaded.Count + " part EDZ.");
                }
                if (errors.Count > 0)
                {
                    MessageBox.Show(this,
                        (downloaded.Count > 0 ? "Một số part không tải được:\r\n" : "Tải & nhập EDZ thất bại:\r\n") +
                        String.Join("\r\n", errors.ToArray()),
                        "Tool Oumijia", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            }
            finally
            {
                _progress.Visible = false;
                _progress.Reset();
                SetBusy(false);
            }
        }

        // ================================================================ trạng thái / tiện ích

        private void SetBusy(bool busy)
        {
            _busy = busy;
            UpdateActionState();
        }

        private void UpdateActionState()
        {
            _settings.Enabled = !_busy;
            _check.Enabled = !_busy;
            _request.Enabled = !_busy;
            _logButton.Enabled = true;
            _downloadImport.Enabled = !_busy;
            _query.ReadOnly = _busy;
        }

        private void Log(string message)
        {
            string text = message ?? String.Empty;
            _logLines.Add(DateTime.Now.ToString("HH:mm:ss") + "  " + text);
            if (_logLines.Count > 2000) _logLines.RemoveRange(0, _logLines.Count - 2000);
            try
            {
                _status.Text = text;
                _status.SelectionStart = 0;
                _status.SelectionLength = 0;
            }
            catch
            {
                // Không bao giờ để log làm hỏng thao tác.
            }
        }

        private static string NormalizePartName(string raw)
        {
            string text = (raw ?? String.Empty).Trim();
            if (text.EndsWith(".edz", StringComparison.OrdinalIgnoreCase))
                text = text.Substring(0, text.Length - 4).Trim();
            var builder = new StringBuilder(text.Length);
            bool pendingSpace = false;
            foreach (char ch in text)
            {
                if (Char.IsWhiteSpace(ch))
                {
                    pendingSpace = builder.Length > 0;
                    continue;
                }
                if (pendingSpace)
                {
                    builder.Append(' ');
                    pendingSpace = false;
                }
                builder.Append(ch);
            }
            return builder.ToString().ToLowerInvariant();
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

        private sealed class LookupEntry
        {
            public string Query;
            public string PartName;
            public EdzLibraryLookupResponse Response;
            public bool IsError;
            public string ErrorMessage;
            public string ErrorSummary;
            public ListViewItem Row;
        }

        private sealed class QueueEntry
        {
            public string PartName;
            public EdzLibraryLookupResponse Response;
            public ListViewItem Row;
        }
    }
}
