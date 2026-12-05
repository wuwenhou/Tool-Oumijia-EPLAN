using System;
using System.Collections.Generic;
using System.Drawing;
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
        private Button _schematicButton;
        private bool _schematicSelected;
        private readonly Panel _stage;
        private readonly Button _zoom = new Button { Text = "⤢", Width = 32, Height = 28, Dock = DockStyle.Right, Enabled = false };

        public EdzPreviewPanel()
        {
            Dock = DockStyle.Fill;
            var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1 };
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 116));
            var stage = new Panel { Dock = DockStyle.Fill, Padding = new Padding(4) };
            _stage = stage;
            var toolbar = new Panel { Dock = DockStyle.Top, Height = 28 };
            toolbar.Controls.Add(_zoom);
            stage.Controls.Add(_main);
            stage.Controls.Add(_empty);
            stage.Controls.Add(toolbar);
            grid.Controls.Add(stage, 0, 0);
            grid.Controls.Add(_thumbs, 1, 0);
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
                    BackgroundImage = image, BackgroundImageLayout = ImageLayout.Zoom,
                    BackColor = BackColor, Cursor = Cursors.Hand, Margin = new Padding(2, 2, 2, 6),
                    AccessibleName = "Xem ảnh " + (_thumbs.Controls.Count + 1)
                };
                thumbnail.Click += (s, e) => SelectImage(image);
                _thumbs.Controls.Add(thumbnail);
            }
            AddSchematicButton();
            _empty.Visible = !_schematicSelected && _images.Count == 0;
            _main.Visible = !_schematicSelected && _images.Count > 0;
            _zoom.Enabled = !_schematicSelected && _images.Count > 0;
            if (_schematicSelected) RefreshSelectionStyle();
            else if (_images.Count > 0) SelectImage(_images[0]);
        }

        // Explicit selection only: do not open/render a macro during tree scrolling.
        internal void SetSchematic(Func<Control> factory)
        {
            _schematicFactory = factory;
            if (_schematicButton != null && !_schematicButton.IsDisposed)
            {
                _thumbs.Controls.Remove(_schematicButton);
                _schematicButton.Dispose();
            }
            AddSchematicButton();
        }

        private void AddSchematicButton()
        {
            _schematicButton = null;
            if (_schematicFactory == null) return;
            _schematicButton = new Button
            {
                Text = "Sơ đồ điện", Width = 92, Height = 72,
                FlatStyle = FlatStyle.Flat, UseVisualStyleBackColor = false,
                BackColor = BackColor, ForeColor = ForeColor,
                Margin = new Padding(2, 2, 2, 6),
                AccessibleName = "Xem sơ đồ điện từ macro EPLAN"
            };
            _schematicButton.Click += (s, e) => SelectSchematic();
            _thumbs.Controls.Add(_schematicButton);
        }

        private void SelectSchematic()
        {
            if (_schematicFactory == null || _closed) return;
            if (_schematic == null)
            {
                try { _schematic = _schematicFactory(); }
                catch { _schematic = new Label { Text = "Không mở được macro.", TextAlign = ContentAlignment.MiddleCenter }; }
                if (_schematic == null) return;
                _schematic.Dock = DockStyle.Fill;
                _stage.Controls.Add(_schematic);
                _schematic.BringToFront();
                EdzTheme.Paint(_schematic, BackColor.GetBrightness() < 0.5f);
            }
            _schematicSelected = true;
            _main.Visible = false;
            _empty.Visible = false;
            _zoom.Enabled = false; // native schematic provides its own zoom controls
            _schematic.Visible = true;
            RefreshSelectionStyle();
        }

        private void CloseSchematic()
        {
            _schematicSelected = false;
            if (_schematic == null) return;
            _stage.Controls.Remove(_schematic);
            _schematic.Dispose();
            _schematic = null;
        }

        internal void RefreshSelectionStyle()
        {
            foreach (Control c in _thumbs.Controls)
            {
                var button = c as Button;
                if (button == null) continue;
                bool selected = _schematicSelected ? ReferenceEquals(button, _schematicButton) :
                    button.BackgroundImage != null && ReferenceEquals(button.BackgroundImage, _main.Image);
                button.FlatAppearance.BorderColor = selected ? Color.FromArgb(0, 102, 204) :
                    (BackColor.GetBrightness() < 0.5f ? Color.FromArgb(75, 77, 80) : Color.FromArgb(212, 214, 217));
                button.FlatAppearance.BorderSize = selected ? 2 : 1;
                button.BackColor = BackColor;
                button.ForeColor = ForeColor;
            }
        }

        private void SelectImage(Image image)
        {
            _schematicSelected = false;
            if (_schematic != null) _schematic.Visible = false;
            _main.Image = image;
            _main.Visible = image != null;
            _empty.Visible = image == null;
            _zoom.Enabled = image != null;
            RefreshSelectionStyle();
        }

        private void ShowFullImage()
        {
            if (_main.Image == null) return;
            using (var dialog = new Form { Text = "Tool Oumijia — Hình ảnh", StartPosition = FormStartPosition.CenterParent,
                ClientSize = new Size(900, 650), BackColor = BackColor, ForeColor = ForeColor })
            using (var copy = new Bitmap(_main.Image))
            {
                var picture = new PictureBox { Dock = DockStyle.Fill, SizeMode = PictureBoxSizeMode.Zoom, Image = copy };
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

        internal static Control BuildTabs(EdzPreviewPanel preview, ListView properties)
        {
            return new EdzDetailTabs(preview, properties);
        }
    }

    // The native Windows TabControl paints its own header/unused area, ignoring
    // BackColor under visual styles. Use a fully themed two-page host instead.
    // The original gallery and property ListView stay alive across page changes.
    internal sealed class EdzDetailTabs : UserControl
    {
        private readonly Panel _header = new Panel { Dock = DockStyle.Top, Height = 32 };
        private readonly Panel _line = new Panel { Dock = DockStyle.Top, Height = 1 };
        private readonly Panel _body = new Panel { Dock = DockStyle.Fill, Padding = new Padding(4) };
        private readonly Panel _detailPage = new Panel { Dock = DockStyle.Fill };
        private readonly Panel _propertiesPage = new Panel { Dock = DockStyle.Fill };
        private readonly EdzTabButton _detailButton = NewTab("Chi tiết", 110);
        private readonly EdzTabButton _propertiesButton = NewTab("Thuộc tính (Tất cả)", 180);
        private int _selected;
        private bool _dark;
        private readonly ListView _properties;

        internal EdzDetailTabs(EdzPreviewPanel preview, ListView properties)
        {
            Dock = DockStyle.Fill;
            AutoScaleMode = AutoScaleMode.Inherit;
            AccessibleName = "Chi tiết và thuộc tính linh kiện";
            _properties = properties;
            _detailButton.Dock = DockStyle.Left;
            _propertiesButton.Dock = DockStyle.Left;
            _header.Controls.Add(_propertiesButton);
            _header.Controls.Add(_detailButton);
            _detailPage.Controls.Add(preview);
            _propertiesPage.Controls.Add(properties);
            _propertiesPage.Controls.Add(new EdzPropertyHeader(properties));
            _body.Controls.Add(_propertiesPage);
            _body.Controls.Add(_detailPage);
            Controls.Add(_body);
            Controls.Add(_line);
            Controls.Add(_header);
            _detailButton.Click += (s, e) => SelectPage(0);
            _propertiesButton.Click += (s, e) => SelectPage(1);
            _detailButton.Navigate += NavigateTabs;
            _propertiesButton.Navigate += NavigateTabs;
            SelectPage(0);
        }

        private static EdzTabButton NewTab(string text, int width)
        {
            return new EdzTabButton
            {
                Text = text, Width = width, FlatStyle = FlatStyle.Flat,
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
            _detailPage.Visible = index == 0;
            _propertiesPage.Visible = index == 1;
            if (index == 0) _detailPage.BringToFront();
            else
            {
                _propertiesPage.BringToFront();
                _propertiesPage.PerformLayout();
                EdzDialogStyle.AdjustDetailsColumns(_properties);
                var list = _properties as EdzPropertyList;
                if (list != null) list.FitColumnsAfterLayout();
            }
            _detailButton.AccessibleDescription = index == 0 ? "Đang chọn" : "Chưa chọn";
            _propertiesButton.AccessibleDescription = index == 1 ? "Đang chọn" : "Chưa chọn";
            ApplyPalette(_dark);
        }

        private void NavigateTabs(Keys key)
        {
            int next = key == Keys.Home ? 0 : key == Keys.End ? 1 : 1 - _selected;
            SelectPage(next);
            (next == 0 ? _detailButton : _propertiesButton).Focus();
        }

        internal void ApplyPalette(bool dark)
        {
            _dark = dark;
            Color strip = dark ? Color.FromArgb(38, 39, 41) : Color.FromArgb(247, 247, 248);
            Color text = dark ? Color.FromArgb(234, 235, 237) : Color.FromArgb(35, 37, 40);
            Color edge = dark ? Color.FromArgb(75, 77, 80) : Color.FromArgb(212, 214, 217);
            BackColor = _header.BackColor = _body.BackColor = _detailPage.BackColor = _propertiesPage.BackColor = strip;
            ForeColor = _header.ForeColor = text;
            _line.BackColor = edge;
            PaintTab(_detailButton, _selected == 0, dark, strip, text, edge);
            PaintTab(_propertiesButton, _selected == 1, dark, strip, text, edge);
            Invalidate(true);
        }

        private static void PaintTab(Button button, bool selected, bool dark, Color strip, Color text, Color edge)
        {
            Color accent = Color.FromArgb(0, 102, 204);
            button.UseVisualStyleBackColor = false;
            button.FlatStyle = FlatStyle.Flat;
            button.BackColor = selected ? (dark ? Color.FromArgb(47, 49, 52) : Color.White) : strip;
            button.ForeColor = selected ? (dark ? Color.FromArgb(142, 191, 245) : accent) : text;
            button.FlatAppearance.BorderSize = selected ? 1 : 0;
            button.FlatAppearance.BorderColor = selected ? accent : edge;
            button.FlatAppearance.MouseOverBackColor = dark ? Color.FromArgb(57, 59, 62) : Color.FromArgb(232, 233, 235);
            button.FlatAppearance.MouseDownBackColor = dark ? Color.FromArgb(64, 66, 69) : Color.FromArgb(222, 224, 227);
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
