using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace Oumijia.EplanUi
{
    // UI-only gallery. Resource resolution is a separate, read-only task.
    // Images passed to ReplaceImages are owned by this control.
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
        private readonly Button _zoom = new Button { Text = "⤢", Width = 32, Height = 28, Dock = DockStyle.Right, Enabled = false };

        public EdzPreviewPanel()
        {
            Dock = DockStyle.Fill;
            var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1 };
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 116));
            var stage = new Panel { Dock = DockStyle.Fill, Padding = new Padding(4) };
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
        }

        public void Clear(string message)
        {
            ReplaceImages(null);
            _empty.Text = message;
        }

        public void ReplaceImages(IEnumerable<Image> images)
        {
            _main.Image = null;
            while (_thumbs.Controls.Count > 0)
            {
                Control c = _thumbs.Controls[0];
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
                var thumbnail = new PictureBox
                {
                    Width = 92, Height = 72, SizeMode = PictureBoxSizeMode.Zoom,
                    Image = image, BorderStyle = BorderStyle.FixedSingle,
                    Cursor = Cursors.Hand, Margin = new Padding(2, 2, 2, 6),
                    AccessibleName = "Xem ảnh " + (_thumbs.Controls.Count + 1)
                };
                thumbnail.Click += (s, e) => SelectImage(image);
                _thumbs.Controls.Add(thumbnail);
            }
            _empty.Visible = _images.Count == 0;
            _main.Visible = _images.Count > 0;
            _zoom.Enabled = _images.Count > 0;
            if (_images.Count > 0) SelectImage(_images[0]);
        }

        private void SelectImage(Image image)
        {
            _main.Image = image;
            foreach (Control c in _thumbs.Controls)
            {
                var thumb = c as PictureBox;
                if (thumb != null) thumb.BorderStyle = ReferenceEquals(thumb.Image, image)
                    ? BorderStyle.Fixed3D : BorderStyle.FixedSingle;
            }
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
            if (disposing) { _main.Image = null; foreach (Image image in _images) image.Dispose(); _images.Clear(); }
            base.Dispose(disposing);
        }

        internal static TabControl BuildTabs(EdzPreviewPanel preview, ListView properties)
        {
            var tabs = new TabControl { Dock = DockStyle.Fill };
            var detail = new TabPage("Chi tiết") { Padding = new Padding(4) };
            var all = new TabPage("Thuộc tính (Tất cả)") { Padding = new Padding(4) };
            detail.Controls.Add(preview);
            all.Controls.Add(properties);
            tabs.TabPages.Add(detail);
            tabs.TabPages.Add(all);
            // Until a verified resource resolver is available, retain the old property view by default.
            tabs.SelectedTab = all;
            return tabs;
        }
    }
}
