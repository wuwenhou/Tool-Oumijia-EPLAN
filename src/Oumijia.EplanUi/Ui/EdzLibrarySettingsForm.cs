using System;
using System.Drawing;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Oumijia.EplanUi
{
    /// <summary>Cấu hình kết nối Worker OUMIJIA (URL + License key). Dark-only redesign.</summary>
    internal sealed class EdzLibrarySettingsForm : Form
    {
        private readonly TextBox _url = new TextBox();
        private readonly TextBox _key = new TextBox();
        private readonly Button _save = new EdzActionButton();
        private readonly Button _test = new EdzActionButton();
        private readonly Label _status = new Label();
        private bool _working;

        internal EdzLibrarySettingsForm()
        {
            EdzDialogStyle.ApplyForm(this, "Cấu hình");
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            MinimumSize = Size.Empty;
            ClientSize = new Size(680, 340);
            BuildUi();
            var saved = EdzLibrarySettingsStore.Load();
            _url.Text = saved == null ? String.Empty : saved.BaseUrl;
            _key.Text = String.Empty;
            _status.Text = saved == null
                ? "Nhập địa chỉ Worker và License key được cấp."
                : "Đã có kết nối lưu sẵn. Nhập License key để kết nối lại.";
        }

        private void BuildUi()
        {
            var root = new Panel
            {
                Dock = DockStyle.Fill,
                BackColor = EdzDialogStyle.WindowBg,
                Padding = new Padding(20, 14, 20, 14)
            };
            var layout = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                BackColor = EdzDialogStyle.WindowBg,
                ColumnCount = 2,
                RowCount = 5,
                Margin = new Padding(0),
                Padding = new Padding(0)
            };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 112));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 66));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));

            layout.Controls.Add(new Label
            {
                Text = "Worker URL", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft,
                ForeColor = EdzDialogStyle.TextPrimary, BackColor = Color.Transparent,
                Font = EdzDialogStyle.UiFont
            }, 0, 0);
            _url.AccessibleName = "Địa chỉ Worker OUMIJIA";
            Panel urlHost = EdzDialogStyle.CreateInputHost(_url, "https://...workers.dev", 28);
            urlHost.Dock = DockStyle.Fill;
            urlHost.Margin = new Padding(0, 3, 0, 5);
            layout.Controls.Add(urlHost, 1, 0);

            layout.Controls.Add(new Label
            {
                Text = "License key", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft,
                ForeColor = EdzDialogStyle.TextPrimary, BackColor = Color.Transparent,
                Font = EdzDialogStyle.UiFont
            }, 0, 1);
            _key.UseSystemPasswordChar = true;
            _key.AccessibleName = "License key";
            Panel keyHost = EdzDialogStyle.CreateInputHost(_key, "OUM-XXXX-XXXX-XXXX-XXXX", 28);
            keyHost.Dock = DockStyle.Fill;
            keyHost.Margin = new Padding(0, 3, 0, 5);
            layout.Controls.Add(keyHost, 1, 1);

            var help = new Label
            {
                Text = "License key do quản trị OUMIJIA cấp (dạng OUM-XXXX-XXXX-XXXX-XXXX). " +
                       "Tool gửi key tới Worker để kích hoạt; máy chỉ lưu session token đã mã hóa bằng " +
                       "Windows DPAPI theo tài khoản hiện tại, không lưu License key.",
                Dock = DockStyle.Fill,
                ForeColor = EdzDialogStyle.HintColor,
                BackColor = Color.Transparent,
                Font = EdzDialogStyle.HintFont,
                TextAlign = ContentAlignment.TopLeft,
                Margin = new Padding(0, 2, 0, 0)
            };
            layout.Controls.Add(help, 0, 2);
            layout.SetColumnSpan(help, 2);

            _status.Dock = DockStyle.Fill;
            _status.ForeColor = EdzDialogStyle.TextPrimary;
            _status.BackColor = Color.Transparent;
            _status.Font = EdzDialogStyle.UiFont;
            _status.TextAlign = ContentAlignment.MiddleLeft;
            _status.Margin = new Padding(0, 0, 0, 4);
            layout.Controls.Add(_status, 0, 3);
            layout.SetColumnSpan(_status, 2);

            var buttons = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                FlowDirection = FlowDirection.RightToLeft,
                WrapContents = false,
                BackColor = EdzDialogStyle.WindowBg,
                Margin = new Padding(0),
                Padding = new Padding(0)
            };
            _save.Text = "Lưu";
            _save.Width = 112;
            _save.Height = 38;
            _save.Margin = new Padding(0);
            EdzDialogStyle.ApplyPrimaryButton(_save);
            _save.Height = 38;
            _save.Click += async delegate { await SaveAsync(); };
            _test.Text = "Kiểm tra";
            _test.Width = 108;
            _test.Height = 38;
            _test.Margin = new Padding(0, 0, 8, 0);
            EdzDialogStyle.ApplyToolbarButton(_test);
            _test.Height = 38;
            _test.Click += async delegate { await TestAsync(); };
            buttons.Controls.Add(_save);
            buttons.Controls.Add(_test);
            layout.Controls.Add(buttons, 0, 4);
            layout.SetColumnSpan(buttons, 2);

            root.Controls.Add(layout);
            Controls.Add(root);
            AcceptButton = _save;
        }

        private async Task<EdzLibraryActivation> ActivateAsync()
        {
            string url = EdzLibraryApiClient.NormalizeBaseUrl(_url.Text);
            string key = (_key.Text ?? String.Empty).Trim();
            if (key.Length == 0) throw new InvalidOperationException("Vui lòng nhập License key.");
            return await EdzLibraryApiClient.ActivateAsync(url, key);
        }

        private async Task TestAsync()
        {
            if (_working) return;
            SetWorking(true);
            _status.Text = "Đang kiểm tra License key với Worker...";
            try
            {
                await ActivateAsync();
                _status.Text = "License key hợp lệ. Kết nối Worker OUMIJIA thành công.";
            }
            catch (Exception ex) { _status.Text = "Kết nối thất bại: " + ex.Message; }
            finally { SetWorking(false); }
        }

        private async Task SaveAsync()
        {
            if (_working) return;
            SetWorking(true);
            _status.Text = "Đang kích hoạt License key...";
            try
            {
                string url = EdzLibraryApiClient.NormalizeBaseUrl(_url.Text);
                EdzLibraryActivation activation = await ActivateAsync();
                EdzLibrarySettingsStore.Save(new EdzLibraryConnectionSettings
                {
                    BaseUrl = url,
                    Token = activation.SessionToken
                });
                _key.Text = String.Empty;
                DialogResult = DialogResult.OK;
                Close();
            }
            catch (Exception ex)
            {
                _status.Text = "Kết nối thất bại: " + ex.Message;
                MessageBox.Show(this, ex.Message, "Tool Oumijia", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            finally { SetWorking(false); }
        }

        private void SetWorking(bool working)
        {
            _working = working;
            // ReadOnly keeps the dark input background (a disabled TextBox falls back to system grey).
            _url.ReadOnly = working;
            _key.ReadOnly = working;
            _save.Enabled = !working;
            _test.Enabled = !working;
        }
    }
}
