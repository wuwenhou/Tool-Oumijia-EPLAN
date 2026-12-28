using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Windows.Forms;
using System.Threading;
using System.Threading.Tasks;

namespace Oumijia.EplanUi
{
    // UI-only gallery. Resource resolution is a separate, read-only task.
    // Images passed to ReplaceImages are owned by this control.
    internal interface IEdzPreviewTheme
    {
        void ApplyPreviewTheme(bool dark);
    }

    internal sealed class EdzPreviewPanel : UserControl
    {
        private readonly PictureBox _main = new PictureBox { Dock = DockStyle.Fill, SizeMode = PictureBoxSizeMode.Zoom };
        private readonly FlowLayoutPanel _thumbs = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown,
            WrapContents = false, AutoScroll = true, Padding = new Padding(4)
        };
        private readonly Label _empty = new Label
        {
            Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter,
            Text = "Chưa có hình ảnh để xem."
        };
        private readonly List<Image> _images = new List<Image>();
        private readonly System.Windows.Forms.Timer _poll = new System.Windows.Forms.Timer { Interval = 140 };
        private Func<CancellationToken, List<Image>> _pending;
        private CancellationTokenSource _activeCancel;
        private Task<List<Image>> _active;
        private bool _closed;
        private Func<Control> _schematicFactory;
        private Control _schematic;
        private readonly Button _schematicButton = new Button
        {
            Text = "Sơ đồ điện", Height = 30, Dock = DockStyle.Top,
            FlatStyle = FlatStyle.Flat, UseVisualStyleBackColor = false,
            AccessibleName = "Xem sơ đồ điện từ macro EPLAN", Visible = false
        };
        private Action<string> _schematicReport;
        private readonly Panel _schematicHost = new Panel { Dock = DockStyle.Fill, Visible = false };
        private readonly Panel _imageHost = new Panel { Dock = DockStyle.Fill };
        private bool _schematicSelected;
        private readonly Panel _stage;
        private readonly Button _zoom = new Button { Text = "⤢", Width = 32, Height = 24, Dock = DockStyle.Right, Enabled = false };

        public EdzPreviewPanel()
        {
            Dock = DockStyle.Fill;
            BackColor = EdzDialogStyle.PanelBg;
            ForeColor = EdzDialogStyle.TextPrimary;
            var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, BackColor = EdzDialogStyle.PanelBg };
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 116));
            var stage = new Panel { Dock = DockStyle.Fill, Padding = new Padding(4), BackColor = EdzDialogStyle.PanelBg };
            _stage = stage;
            var toolbar = new Panel { Dock = DockStyle.Top, Height = 28, BackColor = EdzDialogStyle.PanelBg };
            EdzDialogStyle.ApplyToolbarButton(_zoom);
            _zoom.Width = 32;
            _zoom.Height = 24;
            _zoom.Margin = new Padding(0);
            toolbar.Controls.Add(_zoom);
            // Two mutually exclusive view hosts; no overlapping fill controls
            // with a toolbar inside the same docking sequence.
            _imageHost.BackColor = EdzDialogStyle.PanelBg;
            _schematicHost.BackColor = EdzDialogStyle.PanelBg;
            _main.BackColor = EdzDialogStyle.PanelBg;
            _empty.BackColor = EdzDialogStyle.PanelBg;
            _empty.ForeColor = EdzDialogStyle.TextPrimary;
            _imageHost.Controls.Add(_main);
            _imageHost.Controls.Add(_empty);
            _imageHost.Controls.Add(toolbar);
            stage.Controls.Add(_imageHost);
            stage.Controls.Add(_schematicHost);
            var selectors = new Panel { Dock = DockStyle.Fill, Padding = new Padding(2), BackColor = EdzDialogStyle.PanelBg };
            _thumbs.BackColor = EdzDialogStyle.PanelBg;
            EdzDialogStyle.ApplyToolbarButton(_schematicButton);
            _schematicButton.Dock = DockStyle.Top;
            _schematicButton.Height = 30;
            _schematicButton.Margin = new Padding(0);
            selectors.Controls.Add(_thumbs);
            selectors.Controls.Add(_schematicButton);
            _schematicButton.Click += (s, e) => SelectSchematic();
            grid.Controls.Add(stage, 0, 0);
            grid.Controls.Add(selectors, 1, 0);
            Controls.Add(grid);
            _zoom.Click += (s, e) => ShowFullImage();
            _main.DoubleClick += (s, e) => ShowFullImage();
            _poll.Tick += (s, e) => Poll();
            ReplaceImages(null);
        }

        public void Clear(string message)
        {
            _pending = null;
            if (_activeCancel != null) _activeCancel.Cancel();
            _schematicFactory = null;
            _schematicReport = null;
            _schematicButton.Visible = false;
            CloseSchematic();
            ReplaceImages(null);
            _empty.Text = message;
        }

        // UI timer serializes jobs and delivers results on the owning EPLAN UI thread.
        // Never queue unlimited archive reads while scrolling through parts.
        internal void LoadImages(Func<CancellationToken, List<Image>> loader)
        {
            if (_closed || loader == null) return;
            if (_activeCancel != null) _activeCancel.Cancel();
            _pending = loader;
            _empty.Text = "Đang đọc hình ảnh…";
            _poll.Start();
        }

        private static void DisposeImages(IEnumerable<Image> images)
        {
            if (images != null) foreach (Image image in images) if (image != null) image.Dispose();
        }

        private void Poll()
        {
            if (_active != null)
            {
                if (!_active.IsCompleted) return;
                bool canceled = _activeCancel.IsCancellationRequested;
                if (_active.Status == TaskStatus.RanToCompletion)
                {
                    if (canceled) DisposeImages(_active.Result);
                    else
                    {
                        ReplaceImages(_active.Result);
                        _empty.Text = "Không có ảnh raster được hỗ trợ hoặc ảnh không khả dụng.";
                    }
                }
                else
                {
                    if (_active.IsFaulted) { var ignored = _active.Exception; }
                    if (!canceled) _empty.Text = "Không đọc được hình ảnh.";
                }
                _activeCancel.Dispose();
                _activeCancel = null;
                _active = null;
            }
            if (_pending != null)
            {
                var loader = _pending;
                _pending = null;
                _activeCancel = new CancellationTokenSource();
                var token = _activeCancel.Token;
                _active = Task.Run(() => loader(token));
            }
            else _poll.Stop();
        }

        public void ReplaceImages(IEnumerable<Image> images)
        {
            _main.Image = null;
            while (_thumbs.Controls.Count > 0)
            {
                Control c = _thumbs.Controls[0];
                c.BackgroundImage = null;
                _thumbs.Controls.RemoveAt(0);
                c.Dispose();
            }
            foreach (Image image in _images) image.Dispose();
            _images.Clear();
            if (images != null)
                foreach (Image image in images)
                    if (image != null && !_images.Contains(image)) _images.Add(image);
            foreach (Image image in _images)
            {
                var thumbnail = new Button
                {
                    Width = 92, Height = 72, FlatStyle = FlatStyle.Flat,
                    UseVisualStyleBackColor = false,
                    BackgroundImage = image, BackgroundImageLayout = ImageLayout.Zoom,
                    BackColor = EdzDialogStyle.PanelBg, ForeColor = EdzDialogStyle.TextPrimary,
                    Cursor = Cursors.Hand, Margin = new Padding(2, 2, 2, 6),
                    AccessibleName = "Xem ảnh " + (_thumbs.Controls.Count + 1)
                };
                thumbnail.FlatAppearance.BorderSize = 1;
                thumbnail.FlatAppearance.BorderColor = EdzDialogStyle.BorderColor;
                thumbnail.Click += (s, e) => SelectImage(image);
                _thumbs.Controls.Add(thumbnail);
            }
            // Image completion must not recreate the schematic selector or reset its view.
            _empty.Visible = !_schematicSelected && _images.Count == 0;
            _main.Visible = !_schematicSelected && _images.Count > 0;
            _zoom.Enabled = !_schematicSelected && _images.Count > 0;
            if (_schematicSelected) RefreshSelectionStyle();
            else if (_images.Count > 0) SelectImage(_images[0]);
        }

        // Explicit selection only: do not open/render a macro during tree scrolling.
        internal void SetSchematic(Func<Control> factory, Action<string> report = null)
        {
            CloseSchematic();
            _schematicFactory = factory;
            _schematicReport = report;
            _schematicButton.Visible = factory != null;
            _schematicButton.Enabled = factory != null;
            RefreshSelectionStyle();
        }

        private void Report(string message)
        {
            try { if (_schematicReport != null) _schematicReport(message); } catch { }
        }

        private void SelectSchematic()
        {
            if (_schematicFactory == null || _closed) return;
            Report("selector.click");
            _schematicSelected = true;
            // Switch immediately, before native file IO or API work.
            _imageHost.Hide();
            _schematicHost.Show();
            _schematicHost.BringToFront();
            _stage.PerformLayout();
            _schematicHost.PerformLayout();
            try
            {
                if (_schematic == null)
                {
                    _schematic = _schematicFactory();
                    if (_schematic == null) throw new InvalidOperationException("Schematic factory returned null.");
                    _schematic.Dock = DockStyle.Fill;
                    _schematicHost.Controls.Add(_schematic);
                    EdzTheme.Paint(_schematic, true);
                }
                _schematic.Visible = true;
                _schematic.BringToFront();
                _schematicHost.PerformLayout();
                Report("selector.view: " + _schematic.ClientSize.Width + "x" + _schematic.ClientSize.Height);
            }
            catch (Exception ex)
            {
                Report("selector.error: " + ex.GetType().FullName + ": " + ex.Message);
                if (_schematic != null)
                {
                    _schematicHost.Controls.Remove(_schematic);
                    _schematic.Dispose();
                }
                _schematic = new Label
                {
                    Dock = DockStyle.Fill,
                    Text = "Không mở được macro. Xem Nhật ký.",
                    TextAlign = ContentAlignment.MiddleCenter,
                    BackColor = EdzDialogStyle.PanelBg,
                    ForeColor = EdzDialogStyle.TextPrimary
                };
                _schematicHost.Controls.Add(_schematic);
                EdzTheme.Paint(_schematic, true);
            }
            _zoom.Enabled = false;
            RefreshSelectionStyle();
        }

        private void CloseSchematic()
        {
            _schematicSelected = false;
            _schematicHost.Hide();
            _imageHost.Show();
            if (_schematic == null) return;
            _schematicHost.Controls.Remove(_schematic);
            _schematic.Dispose();
            _schematic = null;
        }

        internal void RefreshSelectionStyle()
        {
            _schematicButton.BackColor = _schematicSelected ? EdzDialogStyle.Accent : EdzDialogStyle.SecondaryButton;
            _schematicButton.ForeColor = Color.White;
            _schematicButton.FlatAppearance.BorderSize = 0;
            _schematicButton.FlatAppearance.BorderColor = _schematicButton.BackColor;
            _schematicButton.FlatAppearance.MouseOverBackColor = _schematicSelected ? EdzDialogStyle.AccentHover : EdzDialogStyle.SecondaryHover;
            _schematicButton.FlatAppearance.MouseDownBackColor = _schematicSelected ? EdzDialogStyle.AccentDown : EdzDialogStyle.SecondaryDown;
            foreach (Control c in _thumbs.Controls)
            {
                var button = c as Button;
                if (button == null) continue;
                bool selected = _schematicSelected ? ReferenceEquals(button, _schematicButton) :
                    button.BackgroundImage != null && ReferenceEquals(button.BackgroundImage, _main.Image);
                button.FlatAppearance.BorderColor = selected ? EdzDialogStyle.Accent : EdzDialogStyle.BorderColor;
                button.FlatAppearance.BorderSize = selected ? 2 : 1;
                button.BackColor = EdzDialogStyle.PanelBg;
                button.ForeColor = EdzDialogStyle.TextPrimary;
            }
        }

        private void SelectImage(Image image)
        {
            _schematicSelected = false;
            _schematicHost.Hide();
            _imageHost.Show();
            _imageHost.BringToFront();
            _main.Image = image;
            _main.Visible = image != null;
            _empty.Visible = image == null;
            _zoom.Enabled = image != null;
            RefreshSelectionStyle();
        }

        private void ShowFullImage()
        {
            if (_main.Image == null) return;
            using (var dialog = new Form
            {
                Text = "Tool Oumijia — Hình ảnh",
                StartPosition = FormStartPosition.CenterParent,
                ClientSize = new Size(900, 650),
                BackColor = EdzDialogStyle.WindowBg,
                ForeColor = EdzDialogStyle.TextPrimary
            })
            using (var copy = new Bitmap(_main.Image))
            {
                dialog.HandleCreated += delegate { EdzDialogStyle.ApplyDarkTitleBar(dialog); };
                var picture = new PictureBox
                {
                    Dock = DockStyle.Fill, SizeMode = PictureBoxSizeMode.Zoom,
                    Image = copy, BackColor = EdzDialogStyle.PanelBg
                };
                dialog.Controls.Add(picture);
                dialog.ShowDialog(FindForm());
                picture.Image = null;
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && !_closed)
            {
                _closed = true;
                _schematicFactory = null;
                CloseSchematic();
                _poll.Stop();
                _poll.Dispose();
                _pending = null;
                if (_activeCancel != null)
                {
                    var cancel = _activeCancel;
                    cancel.Cancel();
                    if (_active != null)
                        _active.ContinueWith(task =>
                        {
                            try
                            {
                                if (task.Status == TaskStatus.RanToCompletion) DisposeImages(task.Result);
                                else if (task.IsFaulted) { var ignored = task.Exception; }
                            }
                            finally { cancel.Dispose(); }
                        }, TaskScheduler.Default);
                    else cancel.Dispose();
                    _active = null;
                    _activeCancel = null;
                }
                _main.Image = null;
                foreach (Control c in _thumbs.Controls) c.BackgroundImage = null;
                DisposeImages(_images);
                _images.Clear();
            }
            base.Dispose(disposing);
        }

        // Local diagnostics, bounded; no vendor assets or telemetry uploaded.
        internal static void WriteSchematicTrace(Action<string> uiLog, string message)
        {
            try { if (uiLog != null) uiLog("[Sơ đồ] " + message); } catch { }
            try
            {
                string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "Tool Oumijia", "logs");
                Directory.CreateDirectory(dir);
                string path = Path.Combine(dir, "schematic-preview.log");
                if (File.Exists(path) && new FileInfo(path).Length > 512 * 1024)
                    File.WriteAllText(path, "");
                File.AppendAllText(path, DateTime.Now.ToString("s") + " " + message.Replace("\r", " ").Replace("\n", " ") + Environment.NewLine);
            }
            catch (Exception) { }
        }

        internal static Control BuildTabs(EdzPreviewPanel preview, ListView properties)
        {
            return new EdzDetailTabs(preview, properties);
        }
    }

    // The native Windows TabControl paints its own header/unused area, ignoring
    // BackColor under visual styles. Use a fully themed two-page host instead.
    // Selected tab blends into the #1E1E1E panel (no pill); inactive tab is a #757575 pill.
    // The original gallery and property ListView stay alive across page changes.
    internal sealed class EdzDetailTabs : UserControl
    {
        private readonly FlowLayoutPanel _header = new FlowLayoutPanel
        {
            Dock = DockStyle.Top, Height = 28, WrapContents = false, AutoScroll = false,
            BackColor = EdzDialogStyle.PanelBg, Padding = new Padding(0, 3, 0, 0), Margin = new Padding(0)
        };
        private readonly Panel _body = new Panel { Dock = DockStyle.Fill, Padding = new Padding(9, 0, 8, 8), BackColor = EdzDialogStyle.PanelBg };
        private readonly Panel _detailPage = new Panel { Dock = DockStyle.Fill, BackColor = EdzDialogStyle.PanelBg };
        private readonly Panel _propertiesPage = new Panel { Dock = DockStyle.Fill, BackColor = EdzDialogStyle.PanelBg };
        private readonly EdzTabButton _propertiesButton = NewTab("Thuộc tính", 104);
        private readonly EdzTabButton _detailButton = NewTab("Xem trước", 98);
        private int _selected;
        private readonly ListView _properties;

        internal EdzDetailTabs(EdzPreviewPanel preview, ListView properties)
        {
            Dock = DockStyle.Fill;
            AutoScaleMode = AutoScaleMode.Inherit;
            BackColor = EdzDialogStyle.PanelBg;
            ForeColor = EdzDialogStyle.TextPrimary;
            AccessibleName = "Thuộc tính và xem trước linh kiện";
            _properties = properties;
            _propertiesButton.Margin = new Padding(0);
            _detailButton.Margin = new Padding(0);
            _header.Controls.Add(_propertiesButton);
            _header.Controls.Add(_detailButton);
            _detailPage.Controls.Add(preview);
            _propertiesPage.Controls.Add(properties);
            _body.Controls.Add(_propertiesPage);
            _body.Controls.Add(_detailPage);
            Controls.Add(_body);
            Controls.Add(_header);
            _propertiesButton.Click += (s, e) => SelectPage(0);
            _detailButton.Click += (s, e) => SelectPage(1);
            _propertiesButton.Navigate += NavigateTabs;
            _detailButton.Navigate += NavigateTabs;
            ApplyPalette(true);
            SelectPage(0);
        }

        private static EdzTabButton NewTab(string text, int width)
        {
            return new EdzTabButton
            {
                Text = text, Width = width, Height = 20, FlatStyle = FlatStyle.Flat,
                UseVisualStyleBackColor = false, TextAlign = ContentAlignment.MiddleCenter,
                TabStop = true, AccessibleName = text, AccessibleRole = AccessibleRole.PushButton,
                AutoEllipsis = true
            };
        }

        internal int SelectedPage { get { return _selected; } }

        internal void SelectPage(int index)
        {
            if (index != 0 && index != 1) throw new ArgumentOutOfRangeException("index");
            _selected = index;
            _detailPage.Visible = index == 1;
            _propertiesPage.Visible = index == 0;
            if (index == 0)
            {
                _propertiesPage.BringToFront();
                _propertiesPage.PerformLayout();
                EdzDialogStyle.AdjustDetailsColumns(_properties);
                var list = _properties as EdzPropertyList;
                if (list != null) list.FitColumnsAfterLayout();
            }
            else
            {
                _detailPage.BringToFront();
            }
            _propertiesButton.AccessibleDescription = index == 0 ? "Đang chọn" : "Chưa chọn";
            _detailButton.AccessibleDescription = index == 1 ? "Đang chọn" : "Chưa chọn";
            ApplyPalette(true);
        }

        private void NavigateTabs(Keys key)
        {
            int next = key == Keys.Home ? 0 : key == Keys.End ? 1 : 1 - _selected;
            SelectPage(next);
            (next == 0 ? _propertiesButton : _detailButton).Focus();
        }

        // Dark-only redesign: the bool parameter is retained for source/test compatibility.
        internal void ApplyPalette(bool dark)
        {
            BackColor = EdzDialogStyle.PanelBg;
            ForeColor = EdzDialogStyle.TextPrimary;
            _header.BackColor = _body.BackColor = _detailPage.BackColor = _propertiesPage.BackColor = EdzDialogStyle.PanelBg;
            PaintTab(_propertiesButton, _selected == 0);
            PaintTab(_detailButton, _selected == 1);
            Invalidate(true);
        }

        private static void PaintTab(Button button, bool selected)
        {
            button.UseVisualStyleBackColor = false;
            button.FlatStyle = FlatStyle.Flat;
            button.FlatAppearance.BorderSize = 0;
            button.FlatAppearance.BorderColor = selected ? EdzDialogStyle.PanelBg : EdzDialogStyle.SecondaryButton;
            button.BackColor = selected ? EdzDialogStyle.PanelBg : EdzDialogStyle.SecondaryButton;
            button.ForeColor = Color.White;
            button.Font = selected ? EdzDialogStyle.HeaderFont : EdzDialogStyle.UiFont;
            button.FlatAppearance.MouseOverBackColor = selected ? EdzDialogStyle.PanelBg : EdzDialogStyle.SecondaryHover;
            button.FlatAppearance.MouseDownBackColor = selected ? EdzDialogStyle.PanelBg : EdzDialogStyle.SecondaryDown;
        }
    }
    // Button treats arrows as dialog navigation by default. Intercept the
    // actual command/dialog key preprocessing and consume only unmodified tab keys.
    internal sealed class EdzTabButton : Button
    {
        internal event Action<Keys> Navigate;
        private bool TryNavigate(Keys keyData)
        {
            if (keyData != Keys.Left && keyData != Keys.Right &&
                keyData != Keys.Home && keyData != Keys.End) return false;
            var handler = Navigate;
            if (handler == null) return false;
            handler(keyData);
            return true;
        }
        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            return TryNavigate(keyData) || base.ProcessCmdKey(ref msg, keyData);
        }
        protected override bool ProcessDialogKey(Keys keyData)
        {
            return TryNavigate(keyData) || base.ProcessDialogKey(keyData);
        }
        protected override bool IsInputKey(Keys keyData)
        {
            return keyData == Keys.Left || keyData == Keys.Right ||
                keyData == Keys.Home || keyData == Keys.End || base.IsInputKey(keyData);
        }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (TryNavigate(e.KeyData))
            {
                e.Handled = true;
                e.SuppressKeyPress = true;
                return;
            }
            base.OnKeyDown(e);
        }
    }
}
