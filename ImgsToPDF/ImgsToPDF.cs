using ImgsToPDF.Lang;
using ImgsToPDF.Shared;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;
using WebPWrapper;
using Thread = System.Threading.Thread;

namespace ImgsToPDF
{
    public partial class ImgsToPDF : Form
    {
        private List<PageEdit> organizedPages = new List<PageEdit>();
        private readonly List<string> pathQueue = new List<string>();
        private int queueIndex = -1;
        private readonly Button previousQueueButton = new Button();
        private readonly Button nextQueueButton = new Button();
        private readonly Button clearCurrentButton = new Button();
        private readonly Label queueStatusLabel = new Label();
        private Image ownedPreviewImage;
        private int previewRequestVersion;
        private readonly System.Threading.SemaphoreSlim previewLoadGate = new System.Threading.SemaphoreSlim(1, 1);
        private readonly CheckBox pinWindow = new CheckBox();
        private static readonly Color AccentColor = Color.FromArgb(41, 98, 255);
        private readonly Button openFolder = new Button();
        private readonly Button openArchive = new Button();
        private const int MainActionButtonHorizontalPadding = 26;

        public ImgsToPDF() {
            string language = Properties.Settings.Default.DefaultLanguage != "" ? Properties.Settings.Default.DefaultLanguage : System.Globalization.CultureInfo.CurrentCulture.Name;
            System.Threading.Thread.CurrentThread.CurrentUICulture = new System.Globalization.CultureInfo(language);

            this.StartPosition = FormStartPosition.CenterScreen; // Center the window.
            InitializeComponent();
            InitializeQueueControls();
            InitializeExportSettings();
            UniformWidth.Checked = true;
            TopMost = Properties.Settings.Default.AlwaysOnTop;
            pinWindow.AutoSize = true;
            pinWindow.Cursor = Cursors.Hand;
            pinWindow.Checked = TopMost;
            pinWindow.CheckedChanged += PinWindow_CheckedChanged;
            menuStripMain.Items.Add(new ToolStripControlHost(pinWindow) {
                Name = "pinHost", Alignment = ToolStripItemAlignment.Right, Margin = new Padding(4, 3, 16, 3)
            });
            openFolder.Click += toolStripMenuOpenFolder_Click;
            openArchive.Click += toolStripMenuImportArchive_Click;
            StyleQueueButton(openFolder);
            StyleQueueButton(openArchive);
            StyleQueueButton(StartButton);
            StyleQueueButton(GalleryButton);
            StartButton.EnabledChanged += (s, e) => StylePrimary(StartButton);
            Controls.AddRange(new Control[] { openFolder, openArchive });
            FormBorderStyle = FormBorderStyle.Sizable;
            MaximizeBox = true;
            MinimumSize = SizeFromClientSize(new Size(900, 610));
            Size work = Screen.FromControl(this).WorkingArea.Size;
            ClientSize = new Size(Math.Min(1012, work.Width - 64), Math.Min(819, work.Height - 90));
            var uiFont = new Font("Microsoft YaHei UI", 20, GraphicsUnit.Pixel);
            foreach (Control control in Controls) { control.Font = uiFont; }
            pinWindow.Font = uiFont;
            StartButton.Font = new Font(uiFont, FontStyle.Bold);
            DoubleBuffered = true;
            ApplyMainStyle();
            RepositionExportSettings();
            ClientSizeChanged += (s, e) => {
                if (WindowState == FormWindowState.Minimized) { return; }
                LayoutMainPanel();
                RepositionExportSettings();
            };
        }

        private void ImgsToPDF_Load(object sender, EventArgs e) {
            UpdateLanguageMenuState();
            ReloadGenerateModeOptions();
            ReloadQualityOptions();
            LayoutMainPanel();
            RepositionExportSettings();
        }

        protected override void OnFormClosed(FormClosedEventArgs e) {
            ReleaseOwnedPreviewImage();
            base.OnFormClosed(e);
        }

        protected override void OnFormClosing(FormClosingEventArgs e) {
            if (isExporting) {
                closeAfterExport = true;
                RequestExportStop();
                e.Cancel = true;
            }
            base.OnFormClosing(e);
        }

        static readonly string[] compressExtensions = { ".zip", ".rar", ".7z" };

        private void InitializeQueueControls() {
            previousQueueButton.Name = "previousQueueButton";
            nextQueueButton.Name = "nextQueueButton";
            clearCurrentButton.Name = "clearCurrentButton";
            queueStatusLabel.Name = "queueStatusLabel";
            previousQueueButton.Text = "‹";
            nextQueueButton.Text = "›";
            clearCurrentButton.Text = "清空当前";
            queueStatusLabel.TextAlign = ContentAlignment.MiddleCenter;
            queueStatusLabel.ForeColor = Color.FromArgb(80, 80, 80);

            StyleQueueButton(previousQueueButton);
            StyleQueueButton(nextQueueButton);
            StyleQueueButton(clearCurrentButton);

            previousQueueButton.Click += (s, e) => MoveQueue(-1);
            nextQueueButton.Click += (s, e) => MoveQueue(1);
            clearCurrentButton.Click += (s, e) => RemoveCurrentQueueItem();

            Controls.Add(previousQueueButton);
            Controls.Add(nextQueueButton);
            Controls.Add(clearCurrentButton);
            Controls.Add(queueStatusLabel);
            previousQueueButton.BringToFront();
            nextQueueButton.BringToFront();
            clearCurrentButton.BringToFront();
            queueStatusLabel.BringToFront();
        }

        private static void StyleQueueButton(Button button) {
            button.FlatStyle = FlatStyle.Flat;
            button.FlatAppearance.BorderSize = 1;
            button.FlatAppearance.BorderColor = Color.LightGray;
            button.FlatAppearance.MouseOverBackColor = Color.FromArgb(232, 240, 255);
            button.BackColor = Color.White;
            button.ForeColor = Color.FromArgb(35, 42, 52);
            button.UseVisualStyleBackColor = false;
            button.Cursor = Cursors.Hand;
        }

        private void MoveQueue(int delta) {
            if (isExporting) { return; }
            int nextIndex = queueIndex + delta;
            if (nextIndex < 0 || nextIndex >= pathQueue.Count) { return; }
            queueIndex = nextIndex;
            DisplayCurrentQueueItem();
        }

        private void RemoveCurrentQueueItem() {
            if (isExporting) { return; }
            if (queueIndex < 0 || queueIndex >= pathQueue.Count) { return; }
            pathQueue.RemoveAt(queueIndex);
            if (queueIndex >= pathQueue.Count) {
                queueIndex = pathQueue.Count - 1;
            }
            if (pathQueue.Count == 0) {
                queueIndex = -1;
                ClearCurrentView();
            }
            else {
                DisplayCurrentQueueItem();
            }
            UpdateQueueControls();
        }

        private void ClearCurrentView() {
            ReleaseOwnedPreviewImage();
            PicInFolder.Image = Properties.Resources.folder;
            FolderImg.Image = null;
            PathLabel.Text = null;
            organizedPages.Clear();
            GalleryButton.Enabled = false;
            StartButton.Enabled = false;
            MsgLabel.Text = Extra.ApplyResource(this.GetType(), "MsgLabel.Text");
        }

        private void UpdateQueueControls() {
            bool hasQueue = pathQueue.Count > 0 && queueIndex >= 0;
            openFolder.Visible = openArchive.Visible = !hasQueue && !isExporting;
            FolderImg.Visible = hasQueue && FolderImg.Image != null;
            LayoutPreview(hasQueue);
            previousQueueButton.Visible = hasQueue && queueIndex > 0;
            nextQueueButton.Visible = hasQueue && queueIndex < pathQueue.Count - 1;
            clearCurrentButton.Visible = hasQueue;
            queueStatusLabel.Visible = hasQueue;
            queueStatusLabel.Text = hasQueue ? $"{queueIndex + 1} / {pathQueue.Count}" : string.Empty;
            StartButton.Enabled = isExporting ? !exportCancellation.WaitOne(0) : hasQueue;
            GalleryButton.Enabled = !isExporting && hasQueue && Directory.Exists(PathLabel.Text);
        }

        private void ImgsToPDF_DragEnter(object sender, DragEventArgs e) {
            if (isExporting || !e.Data.GetDataPresent(DataFormats.FileDrop)) {
                e.Effect = DragDropEffects.None;
                return;
            }

            var paths = ((System.Array)e.Data.GetData(DataFormats.FileDrop)).Cast<object>().Select(x => x.ToString());
            if (paths.Any(IsSupportedInputPath)) {
                e.Effect = DragDropEffects.All;
            }
            else {
                e.Effect = DragDropEffects.None;
            }
        }
        private static bool IsSupportedInputPath(string path) {
            return Directory.Exists(path) || compressExtensions.Contains(Path.GetExtension(path)?.ToLower());
        }

        private void AppendToQueue(IEnumerable<string> paths) {
            if (isExporting) { return; }
            foreach (string path in paths.Where(IsSupportedInputPath)) {
                if (!pathQueue.Contains(path, StringComparer.OrdinalIgnoreCase)) {
                    pathQueue.Add(path);
                }
            }
            if (queueIndex < 0 && pathQueue.Count > 0) {
                queueIndex = 0;
                DisplayCurrentQueueItem();
            }
            UpdateQueueControls();
        }

        private void DisplayCurrentQueueItem() {
            if (queueIndex < 0 || queueIndex >= pathQueue.Count) {
                ClearCurrentView();
                return;
            }
            DisplayPath(pathQueue[queueIndex]);
            UpdateQueueControls();
        }

        private void DisplayPath(string directoryPath) {
            ReleaseOwnedPreviewImage();

            PathLabel.Text = directoryPath;
            organizedPages.Clear();
            GalleryButton.Enabled = false;

            // Validate the selected path.
            if (Directory.Exists(directoryPath)) {
                PicInFolder.Image = Properties.Resources.no_photo;
                FolderImg.Image = Properties.Resources.folder;
                _ = UpdatePreviewAsync(directoryPath, true);
            }
            else if (compressExtensions.Contains(Path.GetExtension(directoryPath)?.ToLower())) {
                PicInFolder.Image = Properties.Resources.compressedFile;
                FolderImg.Image = null;
            }
            else {
                PicInFolder.Image = Properties.Resources.no_photo;
                FolderImg.Image = null;
                MsgLabel.Text = "Invalid directory path";
                return;
            }

            StartButton.Enabled = true;
            GalleryButton.Enabled = Directory.Exists(directoryPath);
            MsgLabel.Text = Extra.ApplyResource(typeof(Extra), "strClickToStart");
        }

        private void ReleaseOwnedPreviewImage() {
            previewRequestVersion++;
            if (ownedPreviewImage == null) { return; }
            PicInFolder.Image = null;
            ownedPreviewImage.Dispose();
            ownedPreviewImage = null;
        }

        private async Task UpdatePreviewAsync(string path, bool isDirectory) {
            int requestVersion = previewRequestVersion;
            Size previewSize = QueuePreviewBounds.Size;
            await previewLoadGate.WaitAsync();
            Bitmap preview = null;
            try {
                if (IsDisposed || Disposing || requestVersion != previewRequestVersion) { return; }
                preview = await Task.Run(() => isDirectory
                    ? LoadDirectoryPreviewBitmap(path, previewSize)
                    : LoadPreviewBitmap(path, previewSize));
                if (IsDisposed || Disposing || requestVersion != previewRequestVersion) { return; }
                if (preview != null) {
                    ownedPreviewImage = preview;
                    PicInFolder.Image = preview;
                    preview = null;
                }
            }
            catch (Exception ex) {
                if (!IsDisposed && !Disposing && requestVersion == previewRequestVersion) {
                    MsgLabel.Text = ex.Message;
                }
            }
            finally {
                preview?.Dispose();
                previewLoadGate.Release();
            }
        }

        private static Bitmap LoadDirectoryPreviewBitmap(string directoryPath, Size previewSize) {
            foreach (string imagePath in Directory.EnumerateFiles(directoryPath).Where(ImageFileExtensions.IsSupported)) {
                try {
                    return LoadPreviewBitmap(imagePath, previewSize);
                }
                catch (Exception) {
                    // Skip invalid image files.
                }
            }
            return null;
        }

        private static Bitmap LoadPreviewBitmap(string imagePath, Size previewSize) {
            Bitmap source;
            if (string.Equals(Path.GetExtension(imagePath), ".webp", StringComparison.OrdinalIgnoreCase)) {
                using (var webp = new WebP()) {
                    source = webp.Load(imagePath);
                }
            }
            else {
                source = new Bitmap(imagePath);
            }
            using (source) {
                double scale = Math.Min(1, Math.Min(
                    Math.Max(1, previewSize.Width) / (double)source.Width,
                    Math.Max(1, previewSize.Height) / (double)source.Height));
                int width = Math.Max(1, (int)Math.Round(source.Width * scale));
                int height = Math.Max(1, (int)Math.Round(source.Height * scale));
                var preview = new Bitmap(width, height);
                try {
                    using (Graphics graphics = Graphics.FromImage(preview)) {
                        graphics.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                        graphics.DrawImage(source, 0, 0, width, height);
                    }
                    return preview;
                }
                catch {
                    preview.Dispose();
                    throw;
                }
            }
        }

        private void ImgsToPDF_DragDrop(object sender, DragEventArgs e) {
            var paths = ((System.Array)e.Data.GetData(DataFormats.FileDrop)).Cast<object>().Select(x => x.ToString());
            AppendToQueue(paths);
        }
        private void GalleryButton_Click(object sender, EventArgs e) {
            if (isExporting || !Directory.Exists(PathLabel.Text)) {
                return;
            }
            using (var galleryForm = new GalleryForm(PathLabel.Text, organizedPages, generateModeBox.SelectedIndex)) {
                var result = galleryForm.ShowDialog(this);
                if (result == DialogResult.OK) {
                    organizedPages = galleryForm.SelectedPages;
                    generateModeBox.SelectedIndex = galleryForm.SelectedLayout;
                    MsgLabel.Text = string.Format(Extra.ApplyResource(typeof(Extra), "strGallerySelected"), organizedPages.Count(page => page.IsSelected));
                    RefreshOrganizedPreview();
                }
            }
        }

        private void RefreshOrganizedPreview() {
            PageEdit previewPage = organizedPages.FirstOrDefault(page => page.IsSelected && page.IsCover)
                ?? organizedPages.FirstOrDefault(page => page.IsSelected);
            if (previewPage == null || !File.Exists(previewPage.Path)) { return; }
            ReleaseOwnedPreviewImage();
            PicInFolder.Image = Properties.Resources.no_photo;
            _ = UpdatePreviewAsync(previewPage.Path, false);
        }
        private void toolStripMenuExit_Click(object sender, EventArgs e) {
            this.Close();
        }
        private void toolStripMenuConfigFile_Click(object sender, EventArgs e) {
            Process.Start(AppDomain.CurrentDomain.BaseDirectory + "/Core/Config.lua");
        }
        private void toolStripMenuAbout_Click(object sender, EventArgs e) {
            MessageBox.Show(
                "ImagesToPDF v" + System.Reflection.Assembly.GetExecutingAssembly().GetName().Version + "\nCopyright (c) 2022-2024 Sinryou. At MIT License.",
                "About",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information,
                MessageBoxDefaultButton.Button1,
                0,
                "https://github.com/Aiyanye123/ImagesToPDF"
            );
        }
        private void toolStripMenuOpenFolder_Click(object sender, EventArgs e) {
            AppendToQueue(FolderPicker.Show(this.Handle, toolStripMenuOpenFolder.Text.Replace("&", string.Empty).Split('(')[0].TrimEnd()));
        }
        private void toolStripMenuImportArchive_Click(object sender, EventArgs e) {
            using (var dialog = new OpenFileDialog {
                Filter = "ZIP/RAR/7Z (*.zip;*.rar;*.7z)|*.zip;*.rar;*.7z",
                Multiselect = true,
                Title = toolStripMenuImportArchive.Text.Replace("&", string.Empty).Split('(')[0].TrimEnd()
            }) {
                if (dialog.ShowDialog(this) == DialogResult.OK) {
                    AppendToQueue(dialog.FileNames);
                }
            }
        }
        private void toolStripMenuClearChosen_Click(object sender, EventArgs e) {
            if (isExporting) { return; }
            pathQueue.Clear();
            queueIndex = -1;
            ClearCurrentView();
            UpdateQueueControls();
        }

        private void englishToolStripMenuItem_Click(object sender, EventArgs e) {
            SwitchLanguage("en-US");
        }

        private void chineseToolStripMenuItem_Click(object sender, EventArgs e) {
            SwitchLanguage("zh-CN");
        }

        private void PinWindow_CheckedChanged(object sender, EventArgs e) {
            TopMost = pinWindow.Checked;
            pinWindow.ForeColor = TopMost ? AccentColor : ForeColor;
            Properties.Settings.Default.AlwaysOnTop = TopMost;
            Properties.Settings.Default.Save();
        }

        private void UpdateLanguageMenuState() {
            bool isChinese = Thread.CurrentThread.CurrentUICulture.Name.StartsWith("zh", StringComparison.OrdinalIgnoreCase);
            chineseToolStripMenuItem.Checked = isChinese;
            chineseToolStripMenuItem.Enabled = !isChinese;
            englishToolStripMenuItem.Checked = !isChinese;
            englishToolStripMenuItem.Enabled = isChinese;
        }

        private void ReloadGenerateModeOptions() {
            int selectedIndex = generateModeBox.SelectedIndex;
            generateModeBox.Items.Clear();
            generateModeBox.Items.AddRange(new string[] {
                Extra.ApplyResource(typeof(Extra), "strSingle"),
                Extra.ApplyResource(typeof(Extra), "strDuplex"),
                Extra.ApplyResource(typeof(Extra), "strDuplexRightToLeft")
            });
            if (selectedIndex < 0 || selectedIndex >= generateModeBox.Items.Count) {
                selectedIndex = 0;
            }
            generateModeBox.SelectedIndex = selectedIndex;
        }

        private void ReloadQualityOptions() {
            int value = GetSelectedQualityValue();
            bool isChinese = Thread.CurrentThread.CurrentUICulture.Name.StartsWith("zh", StringComparison.OrdinalIgnoreCase);
            qualityLabel.Text = isChinese ? "PDF质量:" : "PDF Quality:";
            qualityBox.Items.Clear();
            qualityBox.Items.AddRange(new object[] {
                new PdfQualityOption(isChinese ? "默认 (90)" : "Default (90)", 90),
                new PdfQualityOption(isChinese ? "快速 (85)" : "Fast (85)", 85),
                new PdfQualityOption(isChinese ? "极速 (75)" : "Fastest (75)", 75),
                new PdfQualityOption(isChinese ? "原图" : "Original", 0)
            });
            for (int i = 0; i < qualityBox.Items.Count; i++) {
                if (((PdfQualityOption)qualityBox.Items[i]).Value == value) {
                    qualityBox.SelectedIndex = i;
                    return;
                }
            }
            qualityBox.SelectedIndex = 0;
        }

        private int GetSelectedQualityValue() {
            return qualityBox?.SelectedItem is PdfQualityOption option ? option.Value : 90;
        }

        private void SwitchLanguage(string languageName) {
            if (string.IsNullOrWhiteSpace(languageName)) { return; }
            if (Thread.CurrentThread.CurrentUICulture.Name.Equals(languageName, StringComparison.OrdinalIgnoreCase)) { return; }

            var culture = new CultureInfo(languageName);
            Thread.CurrentThread.CurrentUICulture = culture;
            Thread.CurrentThread.CurrentCulture = culture;

            Properties.Settings.Default.DefaultLanguage = languageName;
            Properties.Settings.Default.Save();

            ApplyLocalizedResources();
        }

        private void ApplyLocalizedResources() {
            var resources = new ComponentResourceManager(typeof(ImgsToPDF));
            foreach (Control control in Controls) {
                ApplyResourcesRecursively(control, resources);
            }
            ApplyToolStripResources(menuStripMain.Items, resources);

            ReloadGenerateModeOptions();
            ReloadQualityOptions();
            UpdateLanguageMenuState();
            ApplyMainStyle();
            ReloadExportSettingsLanguage();
            LayoutMainPanel();

            if (organizedPages.Any()) {
                MsgLabel.Text = string.Format(Extra.ApplyResource(typeof(Extra), "strGallerySelected"), organizedPages.Count(page => page.IsSelected));
            }
            else if (StartButton.Enabled && Directory.Exists(PathLabel.Text)) {
                MsgLabel.Text = Extra.ApplyResource(typeof(Extra), "strClickToStart");
            }
        }

        private void AdjustMainActionButtonsLayout() {
            int top = ClientSize.Height - 80;
            int galleryWidth = GetPreferredButtonWidth(GalleryButton, 178);
            StartButton.SetBounds(ClientSize.Width - 196, top, 168, 56);
            GalleryButton.SetBounds(StartButton.Left - 18 - galleryWidth, top, galleryWidth, 56);
            progressBar.SetBounds(28, PreviewArea.Bottom + 4, ClientSize.Width - 56, 8);
            progressBar.Visible = isExporting;
        }

        private static int GetPreferredButtonWidth(Button button, int minWidth) {
            if (button == null) { return minWidth; }
            var textSize = TextRenderer.MeasureText(button.Text ?? string.Empty, button.Font);
            return Math.Max(minWidth, textSize.Width + MainActionButtonHorizontalPadding);
        }

        private static void ApplyResourcesRecursively(Control control, ComponentResourceManager resources) {
            resources.ApplyResources(control, control.Name);
            foreach (Control child in control.Controls) {
                ApplyResourcesRecursively(child, resources);
            }
        }

        private static void ApplyToolStripResources(ToolStripItemCollection items, ComponentResourceManager resources) {
            foreach (ToolStripItem item in items) {
                resources.ApplyResources(item, item.Name);
                if (item is ToolStripMenuItem menuItem && menuItem.DropDownItems.Count > 0) {
                    ApplyToolStripResources(menuItem.DropDownItems, resources);
                }
            }
        }

        private static void StylePrimary(Button button) {
            Color fill = button.Enabled ? AccentColor : Color.Gainsboro;
            button.BackColor = fill;
            button.FlatAppearance.BorderColor = fill;
            button.FlatAppearance.MouseOverBackColor = Color.FromArgb(36, 83, 210);
            button.ForeColor = button.Enabled ? Color.White : SystemColors.GrayText;
        }

        private Rectangle PreviewArea => new Rectangle(0, 58, ClientSize.Width, ClientSize.Height - 292);

        private Rectangle QueuePreviewBounds {
            get {
                Rectangle area = PreviewArea;
                return new Rectangle(184, area.Top + 16, area.Width - 368, area.Height - 126);
            }
        }

        private void LayoutPreview(bool hasQueue) {
            Rectangle area = PreviewArea;
            int center = area.Left + area.Width / 2;
            int middle = area.Top + area.Height / 2;
            previousQueueButton.SetBounds(28, middle - 64, 52, 86);
            nextQueueButton.SetBounds(area.Right - 80, middle - 64, 52, 86);
            clearCurrentButton.SetBounds(area.Right - 164, area.Top + 18, 136, 46);
            FolderImg.SetBounds(28, area.Top + 24, 38, 34);
            queueStatusLabel.SetBounds(74, area.Top + 18, 108, 46);
            queueStatusLabel.TextAlign = ContentAlignment.MiddleLeft;
            PicInFolder.Bounds = hasQueue ? QueuePreviewBounds : new Rectangle(center - 90, middle - 140, 180, 136);
            PathLabel.SetBounds(40, area.Bottom - 102, area.Width - 80, 38);
            PathLabel.Visible = hasQueue;
            MsgLabel.SetBounds(area.Left + 16, hasQueue ? area.Bottom - 64 : middle + 2, area.Width - 32, 62);
            openFolder.SetBounds(center - 208, middle + 72, 200, 56);
            openArchive.SetBounds(center + 8, middle + 72, 200, 56);
            Invalidate();
        }

        private int SettingsLabelWidth {
            get {
                int width = TextRenderer.MeasureText(qualityLabel.Text, qualityLabel.Font).Width;
                width = Math.Max(width, TextRenderer.MeasureText(labelLayout.Text, labelLayout.Font).Width);
                return Math.Max(width, TextRenderer.MeasureText(outputDirectoryLabel.Text, outputDirectoryLabel.Font).Width) + 12;
            }
        }

        private void LayoutMainPanel() {
            LayoutPreview(pathQueue.Count > 0 && queueIndex >= 0);
            AdjustMainActionButtonsLayout();
            int top = PreviewArea.Bottom + 22;
            int labelWidth = SettingsLabelWidth;
            int columnWidth = (ClientSize.Width - 96) / 2;
            int second = 28 + columnWidth + 40;
            qualityLabel.SetBounds(28, top, labelWidth, 42);
            qualityBox.SetBounds(28 + labelWidth, top + 2, columnWidth - labelWidth, 40);
            labelLayout.SetBounds(second, top, labelWidth, 42);
            generateModeBox.SetBounds(second + labelWidth, top + 2, columnWidth - labelWidth, 40);
            UniformWidth.Location = new Point(28, StartButton.Top + (StartButton.Height - UniformWidth.Height) / 2);
            Recursive.Location = new Point(UniformWidth.Right + 30, UniformWidth.Top);
        }

        private void ApplyMainStyle() {
            bool zh = Thread.CurrentThread.CurrentUICulture.Name.StartsWith("zh", StringComparison.OrdinalIgnoreCase);
            BackColor = SystemColors.Control;
            menuStripMain.BackColor = Color.WhiteSmoke;
            ForeColor = Color.FromArgb(35, 42, 52);
            pinWindow.Text = Extra.ApplyResource(typeof(Extra), "strTopMost");
            pinWindow.ForeColor = TopMost ? AccentColor : ForeColor;
            pinWindow.BackColor = menuStripMain.BackColor;
            PathLabel.AutoEllipsis = true;
            PathLabel.TextAlign = ContentAlignment.MiddleCenter;
            MsgLabel.ForeColor = Color.FromArgb(59, 75, 99);
            clearCurrentButton.Text = zh ? "移除当前" : "Remove";
            openFolder.Text = zh ? "选择文件夹" : "Open folder";
            openArchive.Text = zh ? "导入压缩包" : "Open archive";
            StylePrimary(openFolder);
            StylePrimary(StartButton);
            labelLayout.TextAlign = ContentAlignment.MiddleLeft;
            LayoutMainPanel();
            UpdateQueueControls();
            Invalidate();
        }

        protected override void OnPaintBackground(PaintEventArgs e) {
            base.OnPaintBackground(e);
            int divider = PreviewArea.Bottom;
            e.Graphics.DrawLine(Pens.LightGray, 0, divider, ClientSize.Width, divider);
        }

        private sealed class PdfQualityOption {
            public PdfQualityOption(string text, int value) {
                Text = text;
                Value = value;
            }

            public string Text { get; }
            public int Value { get; }

            public override string ToString() {
                return Text;
            }
        }
    }

    internal static class FolderPicker
    {
        private const int Cancelled = unchecked((int)0x800704C7);
        private const uint FileSystemPath = 0x80058000;

        public static IEnumerable<string> Show(IntPtr owner, string title) {
            IFileOpenDialog dialog = (IFileOpenDialog)new FileOpenDialog();
            IShellItemArray results = null;
            try {
                dialog.GetOptions(out uint options);
                dialog.SetOptions(options | 0x20 | 0x40 | 0x200 | 0x800);
                dialog.SetTitle(title);

                int result = dialog.Show(owner);
                if (result == Cancelled) { return Array.Empty<string>(); }
                Marshal.ThrowExceptionForHR(result);

                dialog.GetResults(out results);
                results.GetCount(out uint count);
                var paths = new List<string>((int)count);
                for (uint index = 0; index < count; index++) {
                    results.GetItemAt(index, out IShellItem item);
                    try {
                        item.GetDisplayName(FileSystemPath, out IntPtr pathPointer);
                        try {
                            paths.Add(Marshal.PtrToStringUni(pathPointer));
                        }
                        finally {
                            Marshal.FreeCoTaskMem(pathPointer);
                        }
                    }
                    finally {
                        Marshal.ReleaseComObject(item);
                    }
                }
                return paths;
            }
            finally {
                if (results != null) { Marshal.ReleaseComObject(results); }
                Marshal.ReleaseComObject(dialog);
            }
        }

        [ComImport, Guid("DC1C5A9C-E88A-4DDE-A5A1-60F82A20AEF7")]
        private class FileOpenDialog { }

        [ComImport, Guid("D57C7288-D4AD-4768-BE02-9D969532D960"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IFileOpenDialog
        {
            [PreserveSig]
            int Show(IntPtr parent);
            void SetFileTypes(uint count, IntPtr filters);
            void SetFileTypeIndex(uint index);
            void GetFileTypeIndex(out uint index);
            void Advise(IntPtr events, out uint cookie);
            void Unadvise(uint cookie);
            void SetOptions(uint options);
            void GetOptions(out uint options);
            void SetDefaultFolder(IShellItem folder);
            void SetFolder(IShellItem folder);
            void GetFolder(out IShellItem folder);
            void GetCurrentSelection(out IShellItem item);
            void SetFileName([MarshalAs(UnmanagedType.LPWStr)] string name);
            void GetFileName([MarshalAs(UnmanagedType.LPWStr)] out string name);
            void SetTitle([MarshalAs(UnmanagedType.LPWStr)] string title);
            void SetOkButtonLabel([MarshalAs(UnmanagedType.LPWStr)] string text);
            void SetFileNameLabel([MarshalAs(UnmanagedType.LPWStr)] string label);
            void GetResult(out IShellItem item);
            void AddPlace(IShellItem item, uint alignment);
            void SetDefaultExtension([MarshalAs(UnmanagedType.LPWStr)] string extension);
            void Close(int errorCode);
            void SetClientGuid(ref Guid guid);
            void ClearClientData();
            void SetFilter(IntPtr filter);
            void GetResults(out IShellItemArray items);
            void GetSelectedItems(out IShellItemArray items);
        }

        [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellItem
        {
            void BindToHandler(IntPtr context, ref Guid handler, ref Guid interfaceId, out IntPtr pointer);
            void GetParent(out IShellItem parent);
            void GetDisplayName(uint displayName, out IntPtr name);
            void GetAttributes(uint mask, out uint attributes);
            void Compare(IShellItem item, uint hint, out int order);
        }

        [ComImport, Guid("B63EA76D-1F85-456F-A19C-48159EFA858B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellItemArray
        {
            void BindToHandler(IntPtr context, ref Guid handler, ref Guid interfaceId, out IntPtr pointer);
            void GetPropertyStore(int flags, ref Guid interfaceId, out IntPtr pointer);
            void GetPropertyDescriptionList(IntPtr keyType, ref Guid interfaceId, out IntPtr pointer);
            void GetAttributes(uint flags, uint mask, out uint attributes);
            void GetCount(out uint count);
            void GetItemAt(uint index, out IShellItem item);
        }
    }
}
