using System;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
// Import only the required EPLAN types. Avoid collisions with WinForms.Label,
// and other UI types exposed in the EPLAN namespaces.
using DrawingService = Eplan.EplApi.HEServices.DrawingService;
using SelectionSet = Eplan.EplApi.HEServices.SelectionSet;
using WindowMacro = Eplan.EplApi.DataModel.MasterData.WindowMacro;

namespace Oumijia.EplanUi
{
    // All native EPLAN calls occur on the owning WinForms UI thread.
    // A display list is read-only; no project insertion, save or import.
    internal sealed class EdzSchematicView : UserControl, IEdzPreviewTheme
    {
        private const int MaxMacroBytes = 16 * 1024 * 1024;
        private readonly Panel _canvas = new Panel { Dock = DockStyle.Fill, BackColor = Color.White };
        private readonly System.Windows.Forms.Label _message = new System.Windows.Forms.Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter };
        private readonly FlowLayoutPanel _tools = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 34, WrapContents = true, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink };
        private readonly ComboBox _representation = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 112 };
        private readonly NumericUpDown _variant = new NumericUpDown { Minimum = 1, Maximum = 16, Width = 45 };
        private readonly Button _load = new EdzActionButton { Text = "Xem", Width = 52 };
        private readonly Button _fit = new EdzActionButton { Text = "Vừa", Width = 48, Enabled = false };
        private readonly Button _plus = new EdzActionButton { Text = "+", Width = 30, Enabled = false };
        private readonly Button _minus = new EdzActionButton { Text = "−", Width = 30, Enabled = false };
        private readonly CancellationTokenSource _cancel = new CancellationTokenSource();
        private DrawingService _drawing;
        private string _path;
        private string _temporaryDirectory;
        private bool _started;
        private bool _disposed;
        private bool _loadRunning;
        private Func<CancellationToken, byte[]> _read;
        private readonly string _extension;
        private readonly string _localReference;
        private readonly Action<string> _report;
        private bool _paintReported;

        private EdzSchematicView(string localReference, string extension, Func<CancellationToken, byte[]> read, Action<string> report)
        {
            _localReference = localReference;
            _report = report;
            _extension = extension;
            _read = read;
            _representation.Items.AddRange(new object[] { "Nhiều dây", "Một dây", "Tổng quan" });
            _representation.SelectedIndex = 0;
            _variant.Value = 1;
            _tools.Controls.AddRange(new Control[] { _representation, _variant, _load, _fit, _plus, _minus });
            _canvas.Controls.Add(_message);
            Controls.Add(_canvas);
            Controls.Add(_tools);
            _canvas.Paint += PaintSchematic;
            _canvas.Resize += (s, e) => _canvas.Invalidate();
            _load.Click += (s, e) => Render();
            _fit.Click += (s, e) => Zoom(d => d.ZoomAll());
            _plus.Click += (s, e) => Zoom(d => d.ZoomIn(1.5));
            _minus.Click += (s, e) => Zoom(d => d.ZoomOut(1.5));
            _load.Enabled = false;
            _message.Text = "Đang chuẩn bị macro…";
        }

        internal static Control FromArchive(string archive, string key, string xml, string reference, Action<string> report)
        {
            return new EdzSchematicView(null, Path.GetExtension(reference).ToLowerInvariant(),
                token => EdzPreviewImages.ReadSchematicMacro(archive, key, xml, reference, token), report);
        }

        internal static Control FromLocalReference(string reference, Action<string> report)
        {
            return new EdzSchematicView(reference, null, null, report);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            if (_started || _disposed) return;
            _started = true;
            BeginInvoke((MethodInvoker)StartLoad);
        }

        private void Report(string message)
        {
            try { if (_report != null) _report(message); } catch { }
        }

        private void ReportException(string stage, Exception ex)
        {
            Report(stage + ": " + ex.GetType().FullName + " (0x" + ex.HResult.ToString("X8") + ") " + ex.Message);
        }

        private async void StartLoad()
        {
            if (_disposed) return;
            _loadRunning = true;
            Report("load.start");
            try
            {
                if (_read != null)
                {
                    var read = _read;
                    var token = _cancel.Token;
                    byte[] bytes = await Task.Run(() => read(token));
                    if (_disposed || token.IsCancellationRequested) return;
                    if (bytes == null || bytes.Length == 0 || bytes.Length > MaxMacroBytes)
                    {
                        Fail("Không tìm thấy macro sơ đồ đúng với part trong EDZ.");
                        return;
                    }
                    _temporaryDirectory = Path.Combine(Path.GetTempPath(), "oumijia-macro-" + Guid.NewGuid().ToString("N"));
                    Directory.CreateDirectory(_temporaryDirectory);
                    _path = Path.Combine(_temporaryDirectory, "schematic" + _extension);
                    using (var file = new FileStream(_path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                        file.Write(bytes, 0, bytes.Length);
                }
                else
                {
                    Report("local.reference: " + _localReference);
                    _path = ResolveLocal(_localReference);
                    if (_path == null) { Fail("Macro chưa có trên ổ đĩa cục bộ hoặc không được hỗ trợ."); return; }
                }
                Report("load.ok: " + _path);
                _load.Enabled = true;
                Render();
            }
            catch (Exception ex) { if (!_disposed) { ReportException("load.error", ex); Fail("Không đọc được macro sơ đồ."); } }
            finally
            {
                _loadRunning = false;
                if (_disposed) _cancel.Dispose();
            }
        }

        private static string ResolveLocal(string reference)
        {
            if (!EdzPreviewImages.IsSchematicMacro(reference)) return null;
            string path = Eplan.EplApi.Base.PathMap.SubstitutePath(reference);
            if (String.IsNullOrWhiteSpace(path)) return null;
            if (!Path.IsPathRooted(path))
                path = Path.Combine(Eplan.EplApi.Base.PathMap.SubstitutePath("$(MD_MACROS)"), path);
            if (path.Length < 3 || !Char.IsLetter(path[0]) || path[1] != ':' ||
                (path[2] != '\\' && path[2] != '/')) return null;
            path = Path.GetFullPath(path);
            var drive = new DriveInfo(Path.GetPathRoot(path));
            if (drive.DriveType != DriveType.Fixed && drive.DriveType != DriveType.Removable) return null;
            if (!File.Exists(path) || new FileInfo(path).Length > MaxMacroBytes) return null;
            for (string current = path; current != null; current = Path.GetDirectoryName(current))
                if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0) return null;
            return path;
        }

        private void Render()
        {
            if (_disposed || _path == null) return;
            ReleaseDrawing();
            _paintReported = false;
            Report("render.start: representation=" + _representation.SelectedIndex + ", variant=" + _variant.Value);
            try
            {
                var selection = new SelectionSet { LockProjectByDefault = false };
                var project = selection.GetCurrentProject(false);
                if (project == null || !project.IsOpen)
                {
                    Fail("Mở một project EPLAN trước khi xem sơ đồ điện.");
                    return;
                }
                var kind = _representation.SelectedIndex == 1 ? WindowMacro.Enums.RepresentationType.SingleLine :
                    _representation.SelectedIndex == 2 ? WindowMacro.Enums.RepresentationType.Overview :
                    WindowMacro.Enums.RepresentationType.MultiLine;
                Report("render.project.ok");
                _drawing = new DrawingService
                {
                    MacroPreview = true, DrawConnections = true, CenterView = true,
                    DrawBackGround = false, UseThumbnail = false
                };
                _drawing.CreateDisplayList(_path, "", kind, (int)_variant.Value - 1, project);
                Report("render.display-list.ok");
                _drawing.ZoomAll();
                _message.Visible = false;
                _fit.Enabled = _plus.Enabled = _minus.Enabled = true;
                _canvas.Invalidate();
            }
            catch (Exception ex)
            {
                ReportException("render.error", ex);
                ReleaseDrawing();
                Fail("Không render được kiểu biểu diễn / biến thể này. Chọn kiểu khác hoặc kiểm tra dữ liệu macro.");
            }
        }

        private void PaintSchematic(object sender, PaintEventArgs e)
        {
            if (_drawing == null || _disposed) return;
            if (_canvas.ClientSize.Width <= 0 || _canvas.ClientSize.Height <= 0) return;
            try
            {
                _drawing.DrawDisplayList(e, _canvas.ClientRectangle);
                if (!_paintReported)
                {
                    _paintReported = true;
                    Report("paint.ok: " + _canvas.ClientSize.Width + "x" + _canvas.ClientSize.Height);
                }
            }
            catch (Exception ex) { ReportException("paint.error", ex); ReleaseDrawing(); Fail("EPLAN không thể vẽ macro này."); }
        }

        private void Zoom(Action<DrawingService> action)
        {
            if (_drawing == null) return;
            try { action(_drawing); _canvas.Invalidate(); }
            catch (Exception) { ReleaseDrawing(); Fail("Không thể thay đổi mức zoom."); }
        }

        private void Fail(string message)
        {
            _fit.Enabled = _plus.Enabled = _minus.Enabled = false;
            Report("view.message: " + message);
            _message.Text = message;
            _message.Visible = true;
            _message.BringToFront();
            _canvas.Invalidate();
        }

        public void ApplyPreviewTheme(bool dark)
        {
            // Keep schematic canvas white so EPLAN's native wire/symbol colors
            // remain legible regardless of the surrounding application's theme.
            _canvas.BackColor = Color.White;
            _message.BackColor = Color.White;
            _message.ForeColor = Color.FromArgb(35, 37, 40);
            _canvas.Invalidate();
        }

        private void ReleaseDrawing()
        {
            if (_drawing == null) return;
            try { _drawing.Dispose(); } catch (Exception) { }
            _drawing = null;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && !_disposed)
            {
                _disposed = true;
                _cancel.Cancel();
                if (!_loadRunning) _cancel.Dispose();
                ReleaseDrawing();
                if (_temporaryDirectory != null)
                    try { Directory.Delete(_temporaryDirectory, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
            base.Dispose(disposing);
        }
    }
}
