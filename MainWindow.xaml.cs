using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Imaging;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;
using PdfDocument = PdfSharp.Pdf.PdfDocument;
using PdfPageRenderOptions = Windows.Data.Pdf.PdfPageRenderOptions;
using Windows.Graphics;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.Storage.Streams;
using WinRT.Interop;

namespace Hpdf;

public sealed partial class MainWindow : Window
{
    readonly ObservableCollection<PageItem> pages = [];
    bool dirty;
    int previewRequest;

    public MainWindow()
    {
        InitializeComponent();
        if (AppWindowTitleBar.IsCustomizationSupported()) { ExtendsContentIntoTitleBar = true; SetTitleBar(AppTitleBar); }
        SetInitialWindowSize();
        PagesList.ItemsSource = pages;
        RibbonTabs.SelectedItem = FileTab;
        AppWindow.Closing += AppWindow_Closing;
    }

    void RibbonTabs_SelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        if (FileRibbon is null || EditRibbon is null) return;
        bool file = sender.SelectedItem == FileTab;
        FileRibbon.Visibility = file ? Visibility.Visible : Visibility.Collapsed;
        EditRibbon.Visibility = file ? Visibility.Collapsed : Visibility.Visible;
    }

    void PreviewScroll_ViewChanged(object sender, ScrollViewerViewChangedEventArgs e)
    {
        if (ZoomText is not null) ZoomText.Text = $"{Math.Round(PreviewScroll.ZoomFactor * 100)}%";
    }

    void ZoomOut_Click(object sender, RoutedEventArgs e) => ChangeZoom(-0.1f);

    void ZoomIn_Click(object sender, RoutedEventArgs e) => ChangeZoom(0.1f);

    void ChangeZoom(float delta)
    {
        float zoom = Math.Clamp((float)Math.Round(PreviewScroll.ZoomFactor + delta, 2), PreviewScroll.MinZoomFactor, PreviewScroll.MaxZoomFactor);
        PreviewScroll.ChangeView(null, null, zoom);
    }

    async void AppWindow_Closing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (!dirty) return;
        args.Cancel = true;
        if (await ConfirmDiscard()) { dirty = false; Close(); }
    }

    async Task<bool> ConfirmDiscard()
    {
        ContentDialog dialog = new() { XamlRoot = AppContentRoot(), Title = "変更を破棄しますか？", Content = "保存していない変更が失われます。", PrimaryButtonText = "破棄", CloseButtonText = "キャンセル", DefaultButton = ContentDialogButton.Close };
        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }

    Microsoft.UI.Xaml.XamlRoot AppContentRoot() => ((FrameworkElement)Content).XamlRoot;

    async Task ShowError(Exception ex)
    {
        StatusText.Text = "操作できませんでした";
        ContentDialog dialog = new() { XamlRoot = AppContentRoot(), Title = "操作できませんでした", Content = ex.Message, CloseButtonText = "閉じる" };
        await dialog.ShowAsync();
    }

    async Task<StorageFile?> PickPdf()
    {
        FileOpenPicker picker = new();
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));
        picker.FileTypeFilter.Add(".pdf");
        return await picker.PickSingleFileAsync();
    }

    async Task<List<PageItem>> ReadPages(StorageFile file)
    {
        byte[] bytes = await File.ReadAllBytesAsync(file.Path);
        using MemoryStream source = new(bytes);
        using PdfDocument pdf = PdfReader.Open(source, PdfDocumentOpenMode.Import);
        List<PageItem> result = [];
        for (int i = 0; i < pdf.PageCount; i++) result.Add(new PageItem(bytes, i));
        if (result.Count == 0) throw new InvalidOperationException("ページがありません。");
        return result;
    }

    async void Open_Click(object sender, RoutedEventArgs e) => await OpenAsync();

    async void OpenShortcut_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        await OpenAsync();
    }

    async Task OpenAsync()
    {
        try
        {
            if (dirty && !await ConfirmDiscard()) return;
            StorageFile? file = await PickPdf();
            if (file is null) return;
            List<PageItem> loaded = await ReadPages(file);
            pages.Clear();
            foreach (PageItem page in loaded) pages.Add(page);
            dirty = false;
            await RefreshPages(0);
        }
        catch (Exception ex) { await ShowError(ex); }
    }

    async void Insert_Click(object sender, RoutedEventArgs e) => await Import(false);
    async void Merge_Click(object sender, RoutedEventArgs e) => await Import(true);

    async Task Import(bool append)
    {
        try
        {
            StorageFile? file = await PickPdf();
            if (file is null) return;
            List<PageItem> imported = await ReadPages(file);
            int position = append || PagesList.SelectedItem is not PageItem selected ? pages.Count : pages.IndexOf(selected) + 1;
            foreach (PageItem page in imported) pages.Insert(position++, page);
            dirty = true;
            await RefreshPages(position - imported.Count);
        }
        catch (Exception ex) { await ShowError(ex); }
    }

    async void Save_Click(object sender, RoutedEventArgs e) => await SaveAsync();

    async void SaveShortcut_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        await SaveAsync();
    }

    async Task SaveAsync()
    {
        if (pages.Count == 0) return;
        try
        {
            FileSavePicker picker = new() { SuggestedFileName = "編集済み" };
            InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));
            picker.FileTypeChoices.Add("PDF ファイル", [".pdf"]);
            StorageFile? file = await picker.PickSaveFileAsync();
            if (file is null) return;
            using PdfDocument output = new();
            Dictionary<byte[], PdfDocument> sources = new();
            List<MemoryStream> streams = [];
            try
            {
                foreach (PageItem page in pages)
                {
                    if (!sources.TryGetValue(page.Bytes, out PdfDocument? source))
                    {
                        MemoryStream stream = new(page.Bytes); streams.Add(stream);
                        source = PdfReader.Open(stream, PdfDocumentOpenMode.Import); sources.Add(page.Bytes, source);
                    }
                    PdfSharp.Pdf.PdfPage added = output.AddPage(source.Pages[page.Index]);
                    added.Rotate = (added.Rotate + page.Rotation) % 360;
                }
                using MemoryStream result = new();
                output.Save(result, false);
                string directory = Path.GetDirectoryName(file.Path) ?? throw new InvalidOperationException("保存先が不正です。");
                string temporaryPath = Path.Combine(directory, $".hpdf-{Guid.NewGuid():N}.tmp");
                try
                {
                    await File.WriteAllBytesAsync(temporaryPath, result.ToArray());
                    File.Move(temporaryPath, file.Path, true);
                }
                finally { if (File.Exists(temporaryPath)) File.Delete(temporaryPath); }
            }
            finally { foreach (PdfDocument source in sources.Values) source.Dispose(); foreach (MemoryStream stream in streams) stream.Dispose(); }
            dirty = false; StatusText.Text = "保存しました";
        }
        catch (Exception ex) { await ShowError(ex); }
    }

    async void Rotate_Click(object sender, RoutedEventArgs e)
    {
        try { List<PageItem> selected = PagesList.SelectedItems.Cast<PageItem>().ToList(); foreach (PageItem page in selected) page.Rotation = (page.Rotation + 90) % 360; if (selected.Count > 0) { dirty = true; await RefreshPages(pages.IndexOf(selected[0])); foreach (PageItem page in selected) if (!PagesList.SelectedItems.Contains(page)) PagesList.SelectedItems.Add(page); PagePreview.Source = await Render(selected[0], 1000); } }
        catch (Exception ex) { await ShowError(ex); }
    }

    async void Delete_Click(object sender, RoutedEventArgs e)
    {
        List<PageItem> selected = PagesList.SelectedItems.Cast<PageItem>().ToList();
        if (selected.Count == 0) return;
        ContentDialog dialog = new() { XamlRoot = AppContentRoot(), Title = "選択したページを削除しますか？", Content = $"{selected.Count} ページを削除します。", PrimaryButtonText = "削除", CloseButtonText = "キャンセル", DefaultButton = ContentDialogButton.Close };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        int index = pages.IndexOf(selected[0]); foreach (PageItem page in selected) pages.Remove(page);
        dirty = true; await RefreshPages(Math.Min(index, pages.Count - 1));
    }

    async void Move_Click(object sender, RoutedEventArgs e)
    {
        List<PageItem> selected = pages.Where(p => PagesList.SelectedItems.Contains(p)).ToList();
        if (selected.Count == 0) return;
        NumberBox number = new() { Minimum = 1, Maximum = pages.Count - selected.Count + 1, Value = 1, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline, Header = "移動先のページ番号" };
        ContentDialog dialog = new() { XamlRoot = AppContentRoot(), Title = "ページを移動", Content = number, PrimaryButtonText = "移動", CloseButtonText = "キャンセル", DefaultButton = ContentDialogButton.Primary };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary || double.IsNaN(number.Value)) return;
        int index = Math.Clamp((int)number.Value - 1, 0, pages.Count - selected.Count);
        foreach (PageItem page in selected) pages.Remove(page);
        foreach (PageItem page in selected) pages.Insert(index++, page);
        dirty = true; await RefreshPages(index - selected.Count);
    }

    async Task RefreshPages(int index)
    {
        for (int i = 0; i < pages.Count; i++) pages[i].Label = (i + 1).ToString();
        EmptyText.Visibility = pages.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (index >= 0 && index < pages.Count) PagesList.SelectedItem = pages[index];
        else PagePreview.Source = null;
        StatusText.Text = $"{pages.Count} ページ{(dirty ? "  •  未保存" : "")}";
        foreach (PageItem page in pages) if (page.Thumbnail is null) page.Thumbnail = await Render(page, 150);
    }

    async void PagesList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        int request = ++previewRequest;
        if (PagesList.SelectedItem is not PageItem page) { PagePreview.Source = null; return; }
        try { BitmapImage image = await Render(page, 1000); if (request == previewRequest) PagePreview.Source = image; }
        catch (Exception ex) { await ShowError(ex); }
    }

    static async Task<BitmapImage> Render(PageItem item, uint width)
    {
        byte[] data = item.Bytes;
        uint pageIndex = (uint)item.Index;
        if (item.Rotation != 0)
        {
            using MemoryStream sourceStream = new(item.Bytes);
            using PdfDocument sourcePdf = PdfReader.Open(sourceStream, PdfDocumentOpenMode.Import);
            using PdfDocument rotated = new();
            PdfSharp.Pdf.PdfPage rotatedPage = rotated.AddPage(sourcePdf.Pages[item.Index]);
            rotatedPage.Rotate = (rotatedPage.Rotate + item.Rotation) % 360;
            using MemoryStream rotatedStream = new();
            rotated.Save(rotatedStream, false);
            data = rotatedStream.ToArray();
            pageIndex = 0;
        }
        using InMemoryRandomAccessStream input = new();
        using (DataWriter writer = new(input.GetOutputStreamAt(0))) { writer.WriteBytes(data); await writer.StoreAsync(); }
        PdfPageRenderOptions options = new() { DestinationWidth = width };
        Windows.Data.Pdf.PdfDocument pdf = await Windows.Data.Pdf.PdfDocument.LoadFromStreamAsync(input);
        using Windows.Data.Pdf.PdfPage page = pdf.GetPage(pageIndex);
        using InMemoryRandomAccessStream output = new();
        await page.RenderToStreamAsync(output, options);
        output.Seek(0);
        BitmapImage bitmap = new(); await bitmap.SetSourceAsync(output);
        return bitmap;
    }

    void SetInitialWindowSize()
    {
        IntPtr handle = WindowNative.GetWindowHandle(this); uint dpi = GetDpiForWindow(handle); double scale = dpi > 0 ? dpi / 96.0 : 1;
        int width = (int)Math.Round(960 * scale), height = (int)Math.Round(640 * scale);
        DisplayArea? display = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest);
        if (display is null) { AppWindow.Resize(new SizeInt32(width, height)); return; }
        RectInt32 area = display.WorkArea; width = Math.Min(width, area.Width); height = Math.Min(height, area.Height);
        AppWindow.MoveAndResize(new RectInt32(area.X + (area.Width - width) / 2, area.Y + (area.Height - height) / 2, width, height));
    }
    [DllImport("user32.dll")] static extern uint GetDpiForWindow(IntPtr handle);
}

public sealed class PageItem : INotifyPropertyChanged
{
    public byte[] Bytes { get; }
    public int Index { get; }
    int rotation;
    string label = "";
    BitmapImage? thumbnail;
    public int Rotation { get => rotation; set { rotation = value; Thumbnail = null; } }
    public string Label { get => label; set { label = value; Changed(); } }
    public BitmapImage? Thumbnail { get => thumbnail; set { thumbnail = value; Changed(); } }
    public PageItem(byte[] bytes, int index) { Bytes = bytes; Index = index; }
    public event PropertyChangedEventHandler? PropertyChanged;
    void Changed([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
