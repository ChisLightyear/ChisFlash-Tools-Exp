using System.ComponentModel;
using System.Diagnostics;
using GbaMultiMenuBuilder.Services;
using ClientConfig = ChisFlashWaterClient.Services.AppConfigService;

namespace ChisFlashWaterClient;

public partial class Form1
{
    private readonly ToolStripMenuItem menuResources = new() { Name = "menuResources" };
    private readonly ToolStripMenuItem menuImportGbcFonts = new() { Name = "menuImportGbcFonts" };
    private readonly ToolStripMenuItem menuOpenFonts = new() { Name = "menuOpenFonts" };
    private readonly ToolStripMenuItem menuOpenCovers = new() { Name = "menuOpenCovers" };

    private void BuildResourceMenu()
    {
        menuImportGbcFonts.Click += (_, _) => ChooseGbcFonts();
        menuOpenFonts.Click += (_, _) => OpenResourceFolder(GbcFontService.GetBuiltInFontsDirectory);
        menuOpenCovers.Click += (_, _) => OpenResourceFolder(GbaMultiMenuBuilder.Services.GbaCoverCatalog.GetLocalCatalogDirectory);
        menuResources.DropDownItems.AddRange([menuImportGbcFonts, menuOpenFonts, menuOpenCovers]);
        mainMenuStrip.Items.Add(menuResources);
    }

    private void RefreshResourceMenuText()
    {
        menuResources.Text = T("resources", "menu", "Resources");
        menuImportGbcFonts.Text = T("resources", "import_fonts", "Import GBC Fonts…");
        menuOpenFonts.Text = T("resources", "open_fonts", "Open Fonts Folder");
        menuOpenCovers.Text = T("resources", "open_covers", "Open Cover Library Folder");
    }

    private void OpenResourceFolder(Func<string> getDirectory)
    {
        try { Process.Start(new ProcessStartInfo(getDirectory()) { UseShellExecute = true })?.Dispose(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception)
        {
            MessageBox.Show(this, ex.Message, menuResources.Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private void ChooseGbcFonts()
    {
        using var picker = new OpenFileDialog
        {
            Title = menuImportGbcFonts.Text,
            Filter = T("resources", "ttf_filter", "TrueType fonts (*.ttf)|*.ttf"),
            Multiselect = true,
        };
        if (picker.ShowDialog(this) != DialogResult.OK) return;
        ImportGbcFontFiles(picker.FileNames, name => MessageBox.Show(this,
            Tf("resources", "replace_font", "Replace the existing font {0}?", name), menuResources.Text,
            MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.Yes);
    }

    private void ImportGbcFontFiles(IReadOnlyList<string> sources, Func<string, bool> replace)
    {
        HashSet<string> imported = new(StringComparer.OrdinalIgnoreCase);
        int skipped = 0;
        foreach (string source in sources)
        {
            string name = Path.GetFileName(source);
            try
            {
                if (!string.Equals(Path.GetExtension(name), ".ttf", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException(T("resources", "ttf_required", "Choose a .ttf file."));
                string directory = GbcFontService.GetBuiltInFontsDirectory();
                string target = Path.Combine(directory, name);
                if (!string.Equals(Path.GetFullPath(source), target, StringComparison.OrdinalIgnoreCase))
                {
                    bool exists = File.Exists(target);
                    if (exists && !replace(name)) { skipped++; continue; }
                    // 复制完成后才替换同名字体，避免复制中断损坏原文件。
                    string temp = Path.Combine(directory, Path.GetRandomFileName());
                    using var input = File.OpenRead(source);
                    var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                    try
                    {
                        using (output) input.CopyTo(output);
                        File.Move(temp, target, overwrite: exists);
                    }
                    finally { File.Delete(temp); }
                }
                else if (!File.Exists(target)) throw new FileNotFoundException(null, source);
                imported.Add(name);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                skipped++;
                AppendLog(Tf("resources", "import_failed", "Could not import {0}. {1}", name, ex.Message));
            }
        }
        if (imported.Count == 1)
        {
            string name = imported.Single();
            SelectGbcFont(name);
            ClientConfig.SaveGbcFontName(name);
        }
        if (imported.Count > 0 && currentPreviewUsesGbcListMode)
            UpdateMenuBackgroundPreview(currentScanResult);
        string result = Tf("resources", "import_result", "GBC fonts ready: {0}. Skipped: {1}.", imported.Count, skipped);
        AppendLog(result);
        if (!isBusy && !isAnalyzingQueueImports) labelStatus.Text = result;
    }
}
