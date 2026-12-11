using System;
using System.Drawing;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Oumijia.EplanUi
{
    internal sealed class EdzLibrarySettingsForm : Form
    {
        private readonly TextBox _url = new TextBox();
        private readonly TextBox _token = new TextBox();
        private readonly Button _save = new EdzActionButton();
        private readonly Button _test = new EdzActionButton();
        private readonly Label _status = new Label();

        internal EdzLibrarySettingsForm()
        {
            EdzDialogStyle.ApplyForm(this, "Tool Oumijia — Kết nối kho EDZ");
            ClientSize = new Size(620, 300);
            MinimumSize = new Size(620, 300);
            MaximizeBox = false;
            BuildUi();
            var saved = EdzLibrarySettingsStore.Load();
            _url.Text = saved == null ? "https://oumijia.auxois-alkaid.ts.net/edz-library" : saved.BaseUrl;
            _token.Text = saved == null ? "" : saved.Token;
            EdzTheme.Paint(this, IsDark());
        }

        private void BuildUi()
        {
            var layout = new TableLayoutPanel
            {
                Dock = DockStyle.Fill, Padding = new Padding(16),
                ColumnCount = 2, RowCount = 6
            };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 112));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 56));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));

            layout.Controls.Add(new Label { Text = "Địa chỉ API", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft }, 0, 0);
            _url.Dock = DockStyle.Fill;
            layout.Controls.Add(_url, 1, 0);
            layout.Controls.Add(new Label { Text = "API token", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft }, 0, 1);
            _token.Dock = DockStyle.Fill;
            _token.UseSystemPasswordChar = true;
            layout.Controls.Add(_token, 1, 1);

            var help = new Label
            {
                Text = "Token do quản trị server OUMIJIA cung cấp. Token được mã hóa bằng Windows DPAPI theo tài khoản hiện tại.",
                Dock = DockStyle.Fill
            };
            layout.Controls.Add(help, 0, 2);
            layout.SetColumnSpan(help, 2);

            _status.Dock = DockStyle.Fill;
            _status.Text = "Chưa kiểm tra kết nối.";
            layout.Controls.Add(_status, 0, 3);
            layout.SetColumnSpan(_status, 2);

            var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft };
            _save.Text = "Lưu";
            _save.Width = 92;
            _save.Click += delegate { SaveSettings(); };
            _test.Text = "Kiểm tra";
            _test.Width = 100;
            _test.Click += async delegate { await TestConnectionAsync(); };
            buttons.Controls.Add(_save);
            buttons.Controls.Add(_test);
            layout.Controls.Add(buttons, 0, 5);
            layout.SetColumnSpan(buttons, 2);
            Controls.Add(layout);
        }

        private async Task TestConnectionAsync()
        {
            try
            {
                _test.Enabled = false;
                _status.Text = "Đang kiểm tra...";
                bool ok = await new EdzLibraryApiClient(ReadSettings()).HealthAsync();
                _status.Text = ok ? "Kết nối kho OUMIJIA thành công." : "API chưa sẵn sàng.";
            }
            catch (Exception ex) { _status.Text = "Kết nối thất bại: " + ex.Message; }
            finally { _test.Enabled = true; }
        }

        private void SaveSettings()
        {
            try
            {
                EdzLibrarySettingsStore.Save(ReadSettings());
                DialogResult = DialogResult.OK;
                Close();
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, ex.Message, "Tool Oumijia", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        private EdzLibraryConnectionSettings ReadSettings()
        {
            return new EdzLibraryConnectionSettings { BaseUrl = _url.Text.Trim(), Token = _token.Text.Trim() };
        }

        private static bool IsDark()
        {
            try
            {
                string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "Tool Oumijia", "ui-theme.txt");
                return File.Exists(path) && String.Equals(File.ReadAllText(path).Trim(), "dark", StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }
    }
}
