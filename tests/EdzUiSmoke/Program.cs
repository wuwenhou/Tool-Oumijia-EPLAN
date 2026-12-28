using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Oumijia.EplanUi;

internal static class Program
{
    private static void Assert(bool condition, string name)
    {
        if (!condition) throw new Exception("FAIL " + name);
        Console.WriteLine("PASS " + name);
    }

    private static byte[] MakeImage(Color color)
    {
        using (var b = new Bitmap(32, 32))
        using (var g = Graphics.FromImage(b))
        using (var ms = new MemoryStream())
        {
            g.Clear(color);
            b.Save(ms, ImageFormat.Png);
            return ms.ToArray();
        }
    }

    private static void Add(ZipArchive z, string key, byte[] bytes)
    {
        using (var s = z.CreateEntry(key).Open()) s.Write(bytes, 0, bytes.Length);
    }

    private static void CheckImages(List<Image> items, Color expected, string name)
    {
        try
        {
            Assert(items.Count == 1, name + " count");
            var pixel = ((Bitmap)items[0]).GetPixel(16, 16);
            Assert(pixel.ToArgb() == expected.ToArgb(), name + " correct image");
        }
        finally { foreach (var image in items) image.Dispose(); }
    }

    private static void CheckEmpty(List<Image> items, string name)
    {
        try { Assert(items.Count == 0, name); }
        finally { foreach (var image in items) image.Dispose(); }
    }

    private static T FindControl<T>(Control root) where T : Control
    {
        var result = root as T;
        if (result != null) return result;
        foreach (Control child in root.Controls)
        {
            result = FindControl<T>(child);
            if (result != null) return result;
        }
        return null;
    }

    private static void CheckSchematicSelector()
    {
        using (var form = new Form { ClientSize = new Size(420, 220), ShowInTaskbar = false })
        using (var preview = new EdzPreviewPanel())
        {
            form.Controls.Add(preview);
            var trace = new List<string>();
            var view = new Label { Text = "Synthetic view (not a real schematic)" };
            preview.SetSchematic(() => view, trace.Add);
            form.Show();
            Application.DoEvents();
            var selector = FindButton(preview, "Xem sơ đồ điện từ macro EPLAN");
            Assert(selector != null && selector.Visible && selector.Height > 0, "schematic selector visible");
            preview.ReplaceImages(new[] { new Bitmap(16, 16) });
            Assert(ReferenceEquals(selector, FindButton(preview, "Xem sơ đồ điện từ macro EPLAN")), "selector stable across raster refresh");
            selector.PerformClick();
            Application.DoEvents();
            Assert(trace.Contains("selector.click") && view.Visible && view.Width > 0 && view.Height > 0, "schematic click switches visible host");
            preview.ReplaceImages(new[] { new Bitmap(16, 16) });
            Assert(view.Visible && !view.IsDisposed, "raster completion preserves schematic view");
            var image = FindButton(preview, "Xem ảnh 1");
            Assert(image != null, "image selector remains available");
            image.PerformClick();
            Assert(!view.Visible, "image selection switches back");
            selector.PerformClick();
            Assert(view.Visible, "schematic can reopen");
            preview.Clear("test");
            Assert(view.IsDisposed && !selector.Visible, "part change disposes schematic and hides selector");
            form.Close();
        }
    }

    private static Button FindButton(Control root, string name)
    {
        var button = root as Button;
        if (button != null && button.AccessibleName == name) return button;
        foreach (Control child in root.Controls)
        {
            var found = FindButton(child, name);
            if (found != null) return found;
        }
        return null;
    }

    private static void CheckTabs()
    {
        using (var preview = new EdzPreviewPanel())
        using (var props = new EdzPropertyList())
        using (var tabs = (EdzDetailTabs)EdzPreviewPanel.BuildTabs(preview, props))
        {
            EdzDialogStyle.ApplyDetails(props);
            Assert(EdzDialogStyle.ValueColumnWidth(600, 190) == 408, "value column fills available viewport");
            Assert(EdzDialogStyle.ValueColumnWidth(320, 250) == 120, "value column minimum width");
            props.Items.Add(new ListViewItem("Preserve this property"));
            Assert(tabs.SelectedPage == 0, "properties tab is the default");
            Assert(props.HeaderStyle == ColumnHeaderStyle.None, "native property header disabled");
            Assert(props.ShowItemToolTips, "full value tooltip enabled");
            var header = FindControl<EdzPropertyHeader>(tabs);
            Assert(header == null, "redesigned property table has no separate header strip");
            var buttons = FindControls<EdzTabButton>(tabs);
            Assert(buttons.Count == 2 && buttons[0].Text == "Thuộc tính" &&
                buttons[1].Text == "Xem trước" && buttons[0].Width == 104 && buttons[1].Width == 98,
                "properties and preview tabs match the mockup order and widths");
            var button = FindControl<EdzTabButton>(tabs);
            Assert(button != null, "keyboard-aware tab button");
            var method = typeof(EdzTabButton).GetMethod("ProcessDialogKey",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            Assert((bool)method.Invoke(button, new object[] { Keys.Right }) && tabs.SelectedPage == 1, "Right dialog key consumed and changes tab");
            Assert((bool)method.Invoke(button, new object[] { Keys.Left }) && tabs.SelectedPage == 0, "Left dialog key consumed and changes tab");
            Assert((bool)method.Invoke(button, new object[] { Keys.End }) && tabs.SelectedPage == 1, "End dialog key consumed");
            Assert((bool)method.Invoke(button, new object[] { Keys.Home }) && tabs.SelectedPage == 0, "Home dialog key consumed");
            tabs.ApplyPalette(true);
            Assert(tabs.BackColor.ToArgb() == Color.FromArgb(30, 30, 30).ToArgb(), "dark tab surface");
            tabs.SelectPage(1);
            Assert(tabs.SelectedPage == 1 && props.Items.Count == 1, "properties page preserves data");
            tabs.ApplyPalette(false);
            Assert(tabs.SelectedPage == 1 && tabs.BackColor.ToArgb() == Color.FromArgb(30, 30, 30).ToArgb(), "dark-only palette keeps selected tab");
            tabs.ApplyPalette(true);
            tabs.SelectPage(0);
            Assert(tabs.SelectedPage == 0 && props.Items[0].Text == "Preserve this property", "tab round trip preserves data");
        }
    }

    private static List<T> FindControls<T>(Control root) where T : Control
    {
        var result = new List<T>();
        CollectControls(root, result);
        return result;
    }

    private static void CollectControls<T>(Control root, List<T> result) where T : Control
    {
        var typed = root as T;
        if (typed != null) result.Add(typed);
        foreach (Control child in root.Controls) CollectControls(child, result);
    }

    [STAThread]
    private static int Main()
    {
        string dir = Path.Combine(Path.GetTempPath(), "oumijia-preview-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string local = Path.Combine(dir, "test.png");
            File.WriteAllBytes(local, MakeImage(Color.Red));
            CheckImages(EdzPreviewImages.FromLocalFile(local, CancellationToken.None), Color.Red, "local raster");
            string archive = Path.Combine(dir, "synthetic.edz");
            string manifest = "<manifest><packages>" +
                "<package type='part' key='A'><item type='partxml' name='part' locator='a.part.xml'/><item type='picture' locator='a.png'/></package>" +
                "<package type='part' key='B'><item type='partxml' name='part' locator='b.part.xml'/><item type='picture' locator='b.png'/></package>" +
                "<package type='part' key='C'><item type='partxml' name='part' locator='c.part.xml'/><item type='picture' locator='broken.png'/></package>" +
                "</packages></manifest>";
            using (var fs = File.Create(archive))
            using (var z = new ZipArchive(fs, ZipArchiveMode.Create))
            {
                Add(z, "manifest.xml", Encoding.UTF8.GetBytes(manifest));
                Add(z, "items/partxml/a.part.xml", Encoding.UTF8.GetBytes("<part/>"));
                Add(z, "items/partxml/b.part.xml", Encoding.UTF8.GetBytes("<part/>"));
                Add(z, "items/partxml/c.part.xml", Encoding.UTF8.GetBytes("<part/>"));
                Add(z, "items/picture/a.png", MakeImage(Color.Red));
                Add(z, "items/picture/b.png", MakeImage(Color.Blue));
                Add(z, "items/picture/broken.png", new byte[30]);
            }
            CheckImages(EdzPreviewImages.FromArchive(archive, "A", "items/partxml/a.part.xml", CancellationToken.None), Color.Red, "part A");
            CheckImages(EdzPreviewImages.FromArchive(archive, "B", "items/partxml/b.part.xml", CancellationToken.None), Color.Blue, "part B");
            CheckEmpty(EdzPreviewImages.FromArchive(archive, "A", "items/partxml/b.part.xml", CancellationToken.None), "mismatched package/XML");
            CheckEmpty(EdzPreviewImages.FromArchive(archive, "C", "items/partxml/c.part.xml", CancellationToken.None), "corrupt image");
            CheckEmpty(EdzPreviewImages.FromArchive(archive, "missing", "items/partxml/a.part.xml", CancellationToken.None), "missing part");
            CheckEmpty(EdzPreviewImages.FromArchive(archive, "A", "items/partxml/a.part.xml", new CancellationToken(true)), "cancelled");
            var big = MakeImage(Color.Red);
            big[16] = 0x7f; big[17] = 0xff; big[18] = 0xff; big[19] = 0xff;
            File.WriteAllBytes(local, big);
            CheckEmpty(EdzPreviewImages.FromLocalFile(local, CancellationToken.None), "oversize raster header");
            Assert(EdzPreviewImages.MacroRelativePath(@"$(MD_MACROS)\EUC\test.ema") == "EUC/test.ema", "macro variable path");
            Assert(EdzPreviewImages.MacroRelativePath("../other.ema") == null, "macro traversal rejected");
            Assert(EdzPreviewImages.MacroRelativePath(@"C:\test.ema") == null, "archive macro absolute path rejected");
            Assert(EdzPreviewImages.MacroRelativePath("test.edz") == null, "unsupported macro extension rejected");
            string macroArchive = Path.Combine(dir, "macro.edz");
            string macroManifest = "<manifest><package type='part' key='A'><item type='partxml' name='part' locator='a.xml'/><item type='macro' locator='EUC/a.ema'/></package><package type='part' key='B'><item type='partxml' name='part' locator='b.xml'/><item type='macro' locator='OTHER/a.ema'/></package></manifest>";
            using (var fs = File.Create(macroArchive))
            using (var z = new ZipArchive(fs, ZipArchiveMode.Create))
            {
                Add(z, "manifest.xml", Encoding.UTF8.GetBytes(macroManifest));
                Add(z, "items/partxml/a.xml", Encoding.UTF8.GetBytes("<part/>"));
                Add(z, "items/partxml/b.xml", Encoding.UTF8.GetBytes("<part/>"));
                Add(z, "items/macro/EUC/a.ema", new byte[] { 1, 2, 3 });
                Add(z, "items/macro/OTHER/a.ema", new byte[] { 4, 5, 6 });
            }
            var macroBytes = EdzPreviewImages.ReadSchematicMacro(macroArchive, "A", "items/partxml/a.xml", "$(MD_MACROS)/EUC/a.ema", CancellationToken.None);
            Assert(macroBytes != null && macroBytes.Length == 3 && macroBytes[0] == 1, "exact part macro bytes");
            Assert(EdzPreviewImages.ReadSchematicMacro(macroArchive, "A", "items/partxml/a.xml", "OTHER/a.ema", CancellationToken.None) == null, "unrelated part macro rejected");
            Assert(EdzPreviewImages.ReadSchematicMacro(macroArchive, "A", "items/partxml/a.xml", "a.ema", CancellationToken.None) == null, "ambiguous basename not guessed");
            CheckTabs();
            CheckSchematicSelector();
            Console.WriteLine("PASS all synthetic preview and tab tests; no EPLAN API used.");
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        finally { Directory.Delete(dir, true); }
    }
}
