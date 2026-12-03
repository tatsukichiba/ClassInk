using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ClassInk.App.Controls;
using ClassInk.App.ViewModels;
using ClassInk.App.Views;
using ClassInk.Core;
using ClassInk.Infrastructure;
using ClassInk.Windows;
using Microsoft.Win32;

namespace ClassInk.App;

internal enum NotebookSaveResult { Saved, AdditionalChanges, Cancelled, Failed, Busy }

public partial class MainWindow : Window
{
    private readonly NotebookViewModel vm = new();
    private readonly NotebookStore store = new();
    private readonly SemaphoreSlim ioGate = new(1,1);
    private readonly DispatcherTimer autosave = new() { Interval = TimeSpan.FromSeconds(30) };
    private readonly DispatcherTimer thumbnails = new() { Interval = TimeSpan.FromMilliseconds(600) };
    private ApplicationSettings settings = new();
    private HotkeyService? hotkeys;
    private ScreenAnnotationWindow? annotation;
    private PresentationWindow? presentation;
    private DesktopInteractionSession? desktopSession;
    private bool synchronizing;
    private bool documentBusy;
    private bool closeApproved;
    private bool isShuttingDown;
    private bool isClosed;
    private readonly Func<Task<bool>> confirmExit;
    private readonly Func<Task> discardRecovery;
    private readonly Action<string, Exception>? errorReporter;
    private readonly Func<Window, string?> chooseSavePath;
    private readonly Func<Notebook, string, Task> saveNotebook;
    private readonly Func<DisplayInfo, Task<BitmapSource>> captureScreen;
    private bool capturing;
    private long captureVersion;
    private long recoveryRevision = -1;
    private bool recoveryContainsDraft;
    public MainWindow() : this(null, null, null, true) { }
    internal MainWindow(Func<Task<bool>>? confirmExit, Func<Task>? discardRecovery,
        Action<string, Exception>? errorReporter = null, bool initializeServices = false,
        Func<Window, string?>? chooseSavePath = null, Func<Notebook, string, Task>? saveNotebook = null,
        Func<DisplayInfo, Task<BitmapSource>>? captureScreen = null)
    {
        this.confirmExit = confirmExit ?? ConfirmSaveAsync;
        this.discardRecovery = discardRecovery ?? ClearRecoveryAsync;
        this.errorReporter = errorReporter;
        this.chooseSavePath = chooseSavePath ?? ChooseSavePath;
        this.saveNotebook = saveNotebook ?? store.SaveAsync;
        this.captureScreen = captureScreen ?? (display => Task.Run(() => DisplayService.Capture(display)));
        InitializeComponent(); DataContext = vm;
        vm.RenderRequested += RenderCurrentPage;
        vm.PageChanging += () => { if (presentation is null) Editor.Flush(); };
        vm.Edited += () => { thumbnails.Stop(); thumbnails.Start(); };
        Editor.ObjectsChanged += objects => vm.ReplaceObjects(objects);
        Editor.CopyRequested += () => Copy_Click(this, new());
        Editor.PasteRequested += () => Paste_Click(this, new());
        Editor.UndoRequested += vm.Undo;
        Editor.RedoRequested += vm.Redo;
        Editor.ImageCropRequested += CropImage;
        Editor.RegionChanged += _=>CropActions.Visibility=Editor.IsCroppingImage?Visibility.Visible:Visibility.Collapsed;
        Editor.ToolChanged += tool =>
        {
            foreach (var button in Descendants<RadioButton>(this))
                if (button.Tag is string name && Enum.TryParse<EditorTool>(name, out var value)) button.IsChecked = value == tool;
        };
        Editor.TextStyleChanged += size =>
        {
            synchronizing = true;
            var label = size.ToString(CultureInfo.InvariantCulture);
            var selected = TextSizePicker.Items.OfType<ComboBoxItem>().FirstOrDefault(item => (string)item.Content == label);
            if (selected is null) { selected = new ComboBoxItem { Content = label }; TextSizePicker.Items.Add(selected); }
            TextSizePicker.SelectedItem = selected;
            synchronizing = false;
        };
        Editor.Tool = EditorTool.Select;
        Editor.ZoomChanged += zoom => { synchronizing = true; ZoomSlider.Value = zoom; ZoomLabel.Text = $"{zoom:P0}"; synchronizing = false; };
        thumbnails.Tick += (_, _) => { thumbnails.Stop(); RefreshThumbnails(); };
        autosave.Tick += async (_, _) => await AutoSaveAsync();
        if (initializeServices)
        {
            SourceInitialized += (_, _) => { hotkeys = new HotkeyService(new WindowInteropHelper(this).Handle); hotkeys.Pressed += HotkeyPressed; };
            Loaded += async (_, _) => await InitializeAsync();
        }
        else Loaded += (_, _) => { RenderCurrentPage(); Editor.FitPage(); };
        Closing += OnClosing;
        Closed += (_, _) => { isClosed = true; isShuttingDown = true; CloseAuxiliaryWindows(); };
        PreviewKeyDown += OnKeyDown;
    }
    private async Task InitializeAsync()
    {
        try { settings = await SettingsStore.LoadAsync(); }
        catch (Exception error) { Report("設定の読み込みに失敗したため初期値で起動します", error); }
        if (isShuttingDown || isClosed) return;
        ApplyTheme();
        try
        {
            var errors = hotkeys!.Configure(settings.Hotkeys);
            if (errors.Count > 0) MessageBox.Show(this, string.Join("\n", errors) + "\n設定画面で変更できます。", "ショートカットの競合", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch (Exception error) { Report("ショートカットを登録できません", error); }
        if (File.Exists(SettingsStore.RecoveryPath))
        {
            var answer = MessageBox.Show(this, "前回の自動保存データが見つかりました。復元しますか？\n「いいえ」を選ぶと自動保存データを破棄します。", "ノートの復旧", MessageBoxButton.YesNo, MessageBoxImage.Question);
            try
            {
                if (answer == MessageBoxResult.Yes) { vm.Reset(await Task.Run(() => store.LoadAsync(SettingsStore.RecoveryPath)), recovered: true); Status.Text = "自動保存から復元しました。名前を付けて保存してください。"; }
                else File.Delete(SettingsStore.RecoveryPath);
            }
            catch (Exception error) { Report("自動保存データを復旧できません。元ファイルは保持しています", error); }
        }
        RenderCurrentPage(); Editor.FitPage(); autosave.Start();
    }
    private void RenderCurrentPage()
    {
        if (vm.CurrentPage is not { } page) return;
        Editor.LoadPage(page, vm.Notebook.Assets);
        synchronizing = true;
        BackgroundPicker.SelectedIndex = (int)page.Background;
        var widths = new[] { 364/25.4*96, 297/25.4*96, 257/25.4*96, 1280 };
        SizePicker.SelectedIndex = Array.FindIndex(widths, w => Math.Abs(page.Width-w)<1);
        synchronizing = false;
    }
    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (Keyboard.Modifiers == ModifierKeys.Control)
        {
            if (e.Key == Key.S) { e.Handled = true; Save_Click(this, new()); }
            else if (e.Key == Key.O) { e.Handled = true; Open_Click(this, new()); }
            else if (!Editor.IsEditingText && Keyboard.FocusedElement is not System.Windows.Controls.Primitives.TextBoxBase)
            {
                if (e.Key==Key.C) { Copy_Click(this,new()); e.Handled=true; }
                else if (e.Key==Key.V) { Paste_Click(this,new()); e.Handled=true; }
            }
        }
        else if (!Editor.IsEditingText && Keyboard.Modifiers == ModifierKeys.None && Keyboard.FocusedElement is not System.Windows.Controls.Primitives.TextBoxBase && Keyboard.FocusedElement is not ComboBox)
        {
            if (e.Key == Key.T) { Editor.Tool = EditorTool.Text; Editor.Focus(); e.Handled = true; }
            else if (e.Key == Key.V) { Editor.Tool = EditorTool.Select; Editor.Focus(); e.Handled = true; }
            else if (e.Key == Key.P) { Editor.Tool = EditorTool.Pen; Editor.Focus(); e.Handled = true; }
        }
    }
    private async void New_Click(object sender, RoutedEventArgs e)
    {
        if (documentBusy) return; documentBusy = true;
        try
        {
            if (!await ConfirmSaveAsync()) return;
            await ClearRecoveryAsync(); vm.Reset(new()); recoveryRevision = -1; Editor.FitPage(); Status.Text = "B4横向きの新しいノートを作成しました。";
        }
        catch (Exception error) { Report("新規ノートを作成できません", error); }
        finally { documentBusy = false; }
    }
    private async void Open_Click(object sender, RoutedEventArgs e)
    {
        if (documentBusy) return;
        var dialog = new OpenFileDialog { Filter = "ClassInk ノート|*.classink", CheckFileExists = true };
        if (dialog.ShowDialog(this) != true) return;
        documentBusy = true;
        try
        {
            if (!await ConfirmSaveAsync()) return;
            var notebook = await Task.Run(() => store.LoadAsync(dialog.FileName));
            // Decode before replacing the current notebook so damaged image data cannot strand the editor.
            foreach (var asset in notebook.Assets.Values) NoteEditor.Decode(asset);
            await ClearRecoveryAsync(); vm.Reset(notebook, dialog.FileName); recoveryRevision = -1; Editor.FitPage(); Status.Text = "ノートを開きました。";
        }
        catch (Exception error) { Report("ノートを開けません", error); }
        finally { documentBusy = false; }
    }
    private async void Save_Click(object sender, RoutedEventArgs e)
    {
        if (documentBusy) return;
        if (presentation is { IsVisible: true } fullScreen) { await fullScreen.RequestSaveAsync(); return; }
        documentBusy = true;
        try { await SaveAsync(); } finally { documentBusy = false; }
    }
    private async Task<bool> SaveAsync()
        => await SaveNotebookAsync(presentation is { IsVisible: true } ? presentation : this,
            presentation?.EditingSurface ?? Editor) == NotebookSaveResult.Saved;

    private string? ChooseSavePath(Window owner)
    {
        var dialog = new SaveFileDialog { Filter = "ClassInk ノート|*.classink", DefaultExt = ".classink", FileName = "講義ノート.classink" };
        return dialog.ShowDialog(owner) == true ? dialog.FileName : null;
    }
    private async Task<NotebookSaveResult> SaveFromPresentationAsync(PresentationWindow source)
    {
        if (isShuttingDown || isClosed || documentBusy) return NotebookSaveResult.Busy;
        documentBusy = true;
        try { return await SaveNotebookAsync(source, source.EditingSurface); }
        finally { documentBusy = false; }
    }
    private async Task<NotebookSaveResult> SaveNotebookAsync(Window owner, NoteEditor editor)
    {
        try
        {
            editor.Flush();
            var path = vm.FilePath ?? chooseSavePath(owner);
            if (path is null) { Status.Text = "保存を取り消しました。編集内容は残っています。"; return NotebookSaveResult.Cancelled; }
            await ioGate.WaitAsync();
            try
            {
                var revision = vm.Revision; var snapshot = ModelJson.Snapshot(vm.Notebook);
                await Task.Run(() => saveNotebook(snapshot, path));
                vm.FilePath = path; vm.MarkSaved(revision);
                if (vm.IsDirty || editor.HasUncommittedChanges)
                {
                    Status.Text = "保存しました。保存中の追加編集は未保存です · " + Path.GetFileName(path);
                    return NotebookSaveResult.AdditionalChanges;
                }
                Status.Text = "保存しました · " + Path.GetFileName(path);
                return NotebookSaveResult.Saved;
            }
            finally { ioGate.Release(); }
        }
        catch (Exception error) { Report("保存に失敗しました。編集内容は画面に残っています", error, owner); return NotebookSaveResult.Failed; }
    }
    internal async Task AutoSaveAsync(string? recoveryPath = null)
    {
        if (isShuttingDown || isClosed || documentBusy || ioGate.CurrentCount == 0) return;
        var editor = presentation?.EditingSurface ?? Editor;
        var hasDraft = editor.HasUncommittedChanges;
        if ((!vm.IsDirty || vm.Revision == recoveryRevision) && !hasDraft && !recoveryContainsDraft) return;
        await ioGate.WaitAsync();
        try
        {
            var revision = vm.Revision; var snapshot = ModelJson.Snapshot(vm.Notebook);
            // Recovery must include inline text without ending input or splitting the editor's Undo history.
            snapshot.Pages.Single(p => p.Id == vm.CurrentPage!.Id).Objects = editor.GetRecoveryObjects();
            if (hasDraft) snapshot.ModifiedAt = DateTimeOffset.Now;
            await Task.Run(() => store.SaveAsync(snapshot, recoveryPath ?? SettingsStore.RecoveryPath));
            recoveryRevision = revision; recoveryContainsDraft = hasDraft;
            Status.Text = $"復旧用データを自動保存しました · {DateTime.Now:HH:mm:ss}";
        }
        catch (Exception error) { Status.Text = "自動保存に失敗: " + error.Message; }
        finally { ioGate.Release(); }
    }
    private async Task ClearRecoveryAsync()
    {
        await ioGate.WaitAsync();
        try
        {
            if (File.Exists(SettingsStore.RecoveryPath)) File.Delete(SettingsStore.RecoveryPath);
            recoveryRevision = -1; recoveryContainsDraft = false;
        }
        finally { ioGate.Release(); }
    }
    private async Task<bool> ConfirmSaveAsync()
    {
        FlushActiveEditor(); if (!vm.IsDirty) return true;
        var result = MessageBox.Show(this, "変更したノートを保存しますか？", "ClassInk", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
        return result == MessageBoxResult.No || (result == MessageBoxResult.Yes && await SaveAsync());
    }
    private async void OnClosing(object? sender, CancelEventArgs e)
    {
        if (closeApproved) return;
        e.Cancel = true; if (documentBusy) { Status.Text = "処理完了後に終了してください。"; return; }
        documentBusy = true;
        try
        {
            if (!await confirmExit()) return;
            await discardRecovery();
            isShuttingDown = true;
            CloseAuxiliaryWindows();
            closeApproved = true;
            // An unsaved-discard decision can finish synchronously, while WPF is still in Closing.
            _ = Dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(() => { if (!isClosed) Close(); }));
        }
        catch (Exception error) { Report("終了処理に失敗しました", error); }
        finally { documentBusy = false; }
    }
    private void FlushActiveEditor()
    {
        if (presentation is not null) presentation.FlushEditor();
        else Editor.Flush();
    }
    private void CloseAuxiliaryWindows()
    {
        autosave.Stop(); thumbnails.Stop();
        hotkeys?.Dispose(); hotkeys = null;
        desktopSession?.Dispose(); desktopSession = null;
        presentation?.Close(); annotation?.Close();
    }
    private async void Export_Click(object sender, RoutedEventArgs e)
    {
        if (documentBusy) return;
        var dialog = new SaveFileDialog { Filter = "PDF|*.pdf", DefaultExt = ".pdf", FileName = "講義ノート.pdf" };
        if (dialog.ShowDialog(presentation is { IsVisible: true } ? presentation : this) != true) return;
        await ExportPdfAsync(dialog.FileName);
    }
    internal async Task<bool> ExportPdfAsync(string path)
    {
        if (isShuttingDown || isClosed || documentBusy) return false;
        documentBusy = true;
        try
        {
            FlushActiveEditor(); var snapshot = ModelJson.Snapshot(vm.Notebook);
            await AtomicFile.WriteAsync(path, async stream =>
            {
                using var pdf = new PdfWriter(stream);
                for (var i=0; i<snapshot.Pages.Count; i++)
                {
                    Status.Text = $"PDFを書き出しています · {i+1} / {snapshot.Pages.Count}";
                    await Dispatcher.Yield(DispatcherPriority.Background);
                    var image = NoteEditor.Render(snapshot.Pages[i], snapshot.Assets, 144);
                    var encoder = new JpegBitmapEncoder { QualityLevel = 92 };
                    encoder.Frames.Add(BitmapFrame.Create(image)); using var buffer = new MemoryStream(); encoder.Save(buffer);
                    var bytes = buffer.ToArray(); var page = snapshot.Pages[i];
                    await Task.Run(() => pdf.AddPage(bytes, image.PixelWidth, image.PixelHeight, page.Width, page.Height));
                }
                pdf.Complete();
            });
            Status.Text = "全ページをPDF出力しました（144 dpi・画像形式）。";
            return true;
        }
        catch (Exception error) { Report("PDFを書き出せません", error, presentation); return false; }
        finally { documentBusy = false; }
    }
    private async void Image_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = "画像|*.png;*.jpg;*.jpeg;*.bmp", CheckFileExists = true };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            if (new FileInfo(dialog.FileName).Length > 64*1024*1024) throw new InvalidOperationException("画像ファイルは64 MiB以内にしてください。");
            var bytes = await File.ReadAllBytesAsync(dialog.FileName); var bitmap = NoteEditor.Decode(bytes);
            vm.AddImage(NoteEditor.EncodePng(bitmap), bitmap.PixelWidth, bitmap.PixelHeight);
        }
        catch (Exception error) { Report("画像を追加できません", error); }
    }
    private async void Capture_Click(object sender, RoutedEventArgs e) => await BeginCaptureAsync(false);
    private async void HotkeyPressed(int index) => await HandleHotkeyAsync(index);
    internal async Task HandleHotkeyAsync(int index, bool activateNotebook = true)
    {
        if (isShuttingDown || isClosed) return;
        if (desktopSession is not null && index is 0 or 3) { await desktopSession.ResumeAsync(); return; }
        if (index == 0 || index == 1) await BeginCaptureAsync(index == 1, activateNotebook);
        else if (index == 2) ReturnToNotebook(activateNotebook);
        else if (index == 3) Present_Click(this, new());
    }
    internal async Task BeginCaptureAsync(bool immediate, bool activateNotebook = true)
    {
        if (isShuttingDown || isClosed || capturing || documentBusy || presentation is not null) return;
        if (annotation is not null) { annotation.Activate(); return; }
        capturing = true; var version = ++captureVersion;
        var wasVisible = IsVisible; var previousState = WindowState;
        var returnWindow = IntPtr.Zero;
        var sentToNotebook = false;
        var display = DisplayService.GetDisplays().FirstOrDefault(d => d.DeviceName == settings.CaptureDisplay) ?? DisplayService.AtCursor();
        try
        {
            Editor.Flush(); Hide(); await Task.Delay(180);
            if (isShuttingDown || isClosed || version != captureVersion) return;
            returnWindow = DisplayService.GetForegroundWindow();
            var bitmap = await captureScreen(display);
            if (isShuttingDown || isClosed || version != captureVersion) return;
            if (immediate)
            {
                vm.ImportCapture(NoteEditor.EncodePng(bitmap), bitmap.PixelWidth, bitmap.PixelHeight, [], true, false);
                ShowNotebook(activateNotebook); Status.Text = "画面キャプチャを新規ページに取り込みました。";
            }
            else
            {
                annotation = new ScreenAnnotationWindow(bitmap);
                var captureWindow = annotation;
                captureWindow.DesktopOperationRequested += () => BeginDesktopInteraction(captureWindow, display,
                    captureWindow.CreateDesktopInk(), async target =>
                    {
                        returnWindow = DisplayService.GetForegroundWindow();
                        var updated = await captureScreen(target);
                        if (!isShuttingDown && !isClosed && annotation == captureWindow) captureWindow.UpdateCapture(updated);
                    }, "書き込みへ戻る  Ctrl+Alt+1", returnWindow);
                annotation.SendRequested += transfer =>
                {
                    var previous=vm.CurrentPage!.Objects.Select(o=>o.Id).ToHashSet();
                    var ids=transfer.Flattened && !transfer.NewPage
                        ? vm.PasteObjects(CanvasClipboard.Image(transfer.Background,transfer.Width,transfer.Height))
                        : ImportScreen(transfer,previous);
                    Editor.Tool=EditorTool.Select; Editor.SelectObjects(ids);
                    sentToNotebook = true;
                    annotation?.Close(); ShowNotebook(); Editor.Focus();
                    Status.Text = transfer.Flattened
                        ? "画像を貼り付けました。ドラッグで移動、枠でサイズ変更、「トリミング」で切り取れます。"
                        : "背景画像と注釈を取り込みました。それぞれ選択して編集できます。";
                };
                annotation.Closed += (_, _) =>
                {
                    annotation = null;
                    desktopSession?.Dispose(); desktopSession = null;
                    if (isShuttingDown || isClosed) return;
                    if (wasVisible)
                    {
                        // Esc should resume the teaching application rather than activate the notebook.
                        var activated = ShowActivated; ShowActivated = false; Show(); WindowState = previousState; ShowActivated = activated;
                    }
                    if (!sentToNotebook) DisplayService.RestoreForegroundWindow(returnWindow);
                };
                annotation.Show(); DisplayService.PlaceWindow(annotation, display); annotation.Activate();
            }
        }
        catch (Exception error)
        {
            if (isShuttingDown || isClosed || version != captureVersion) return;
            annotation?.Close(); ShowNotebook(activateNotebook); Report("画面キャプチャに失敗しました", error);
        }
        finally { if (version == captureVersion) capturing = false; }
    }
    internal bool ReturnToNotebook(bool activate = true)
    {
        if (isShuttingDown || isClosed) return false;
        if (documentBusy || presentation is { IsSaving: true })
        {
            Status.Text = "処理中です。完了してからノートへ戻ってください。";
            presentation?.ShowSaveMessage(Status.Text); return false;
        }
        var leavingTeaching = capturing || annotation is not null || presentation is not null || desktopSession is not null;
        // Old capture completions must not import a page or reopen teaching windows after returning.
        captureVersion++; capturing = false;
        annotation?.Close(); presentation?.Close();
        if (annotation is not null || presentation is not null) return false;
        desktopSession?.Dispose(); desktopSession = null;
        ShowNotebook(activate);
        if (activate && leavingTeaching) Editor.Focus();
        return true;
    }
    private void ShowNotebook(bool activate = true) { Show(); if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal; if (activate) Activate(); }
    private Guid[] ImportScreen(CaptureTransfer transfer, HashSet<Guid> previous)
    {
        vm.ImportCapture(transfer.Background,transfer.Width,transfer.Height,transfer.Annotations,transfer.NewPage,transfer.Flattened);
        return vm.CurrentPage!.Objects.Where(o=>transfer.NewPage || !previous.Contains(o.Id)).Select(o=>o.Id).ToArray();
    }
    private void Copy_Click(object sender,RoutedEventArgs e)
    {
        try { CanvasClipboard.CopyFromEditor(Editor,vm.Notebook,vm.CurrentPage!); Status.Text="選択内容をコピーしました。Ctrl+Vで貼り付けできます。"; }
        catch(Exception error) { Report("コピーできません",error); }
    }
    private void Paste_Click(object sender,RoutedEventArgs e)
    {
        if(documentBusy) return;
        try
        {
            Editor.Flush(); var content=CanvasClipboard.Read();
            if(content is null) { Status.Text="クリップボードに文字・画像・ClassInkのアイテムがありません。"; return; }
            foreach(var bytes in content.Assets.Values) NoteEditor.Decode(bytes);
            var ids=vm.PasteObjects(content); Editor.Tool=EditorTool.Select; Editor.SelectObjects(ids); Editor.Focus();
            Status.Text="貼り付けました。ドラッグで移動、文字はダブルクリック/F2で編集、画像はトリミングできます。";
        }
        catch(Exception error) { Report("貼り付けできません",error); }
    }
    private void Crop_Click(object sender,RoutedEventArgs e)
    {
        if(!Editor.BeginImageCrop()) { Status.Text="選択ツールで画像を1つ選択してから「トリミング」を押してください。"; return; }
        Status.Text="画像に残す範囲をドラッグ（Shiftで正方形）→ Enterで確定 / Escで取消。Undoで元に戻せます。";
    }
    private void ApplyCrop_Click(object sender,RoutedEventArgs e) { if(!Editor.ApplyImageCrop()) Status.Text="画像に残す範囲をドラッグしてください。"; }
    private void CancelCrop_Click(object sender,RoutedEventArgs e) { Editor.CancelImageCrop(); Status.Text="トリミングを取り消しました。"; }
    private void CropImage(Guid id,Rect region)
    {
        try
        {
            Editor.Flush(); var image=vm.CurrentPage!.Objects.OfType<ImageObject>().Single(o=>o.Id==id);
            var crop=CanvasRegions.CropImage(image,vm.Notebook.Assets[image.AssetId],region);
            vm.CropImage(id,crop.Bytes,crop.Bounds.X,crop.Bounds.Y,crop.Bounds.Width,crop.Bounds.Height);
            Editor.SelectObjects([id]); Status.Text="画像をトリミングしました。Ctrl+Zで元に戻せます。";
        }
        catch(Exception error) { Report("画像を切り取れません",error); }
    }
    private void Present_Click(object sender, RoutedEventArgs e)
    {
        if (annotation is not null || documentBusy) return;
        if (presentation is not null) { presentation.Close(); return; }
        try
        {
            var display = DisplayService.GetDisplays().FirstOrDefault(d => d.DeviceName == settings.PresentationDisplay) ?? DisplayService.AtCursor();
            var fullScreen = CreatePresentationWindow(display);
            fullScreen.Show(); DisplayService.PlaceWindow(fullScreen, display); fullScreen.Activate();
        }
        catch (Exception error) { presentation?.Close(); Report("投影を開始できません", error); }
    }
    internal PresentationWindow CreatePresentationWindow(DisplayInfo display)
    {
        Editor.Flush(); var fullScreen = new PresentationWindow(vm); presentation = fullScreen;
        fullScreen.SetSaveHandler(() => SaveFromPresentationAsync(fullScreen));
        fullScreen.DesktopOperationRequested += () => BeginDesktopInteraction(fullScreen,display,null,null,"ノート全画面へ戻る  Ctrl+Alt+4",IntPtr.Zero);
        fullScreen.Closed += (_, _) =>
        {
            presentation = null; desktopSession?.Dispose(); desktopSession = null;
            if (!isShuttingDown && !isClosed) RenderCurrentPage();
        };
        return fullScreen;
    }
    private void BeginDesktopInteraction(Window window, DisplayInfo display, BitmapSource? ink,
        Func<DisplayInfo, Task>? refresh, string resumeLabel, IntPtr previousApplication)
    {
        var session = CreateDesktopInteraction(window,display,ink,refresh,resumeLabel);
        if (session is null) return;
        try { session.Start(previousApplication); }
        catch(Exception error)
        {
            session.Dispose();
            if (!isShuttingDown && !isClosed) { window.Show(); window.Activate(); Report("PC操作へ切り替えられません",error); }
        }
    }
    internal DesktopInteractionSession? CreateDesktopInteraction(Window window, DisplayInfo display, BitmapSource? ink,
        Func<DisplayInfo, Task>? refresh, string resumeLabel)
    {
        if (isShuttingDown || isClosed || desktopSession is not null) return null;
        var session = new DesktopInteractionSession(window,display,ink,refresh,resumeLabel);
        desktopSession = session;
        session.Finished += () => { if (desktopSession == session) desktopSession = null; };
        return session;
    }
    private async void Settings_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SettingsWindow(settings) { Owner = this };
        if (dialog.ShowDialog() != true) return;
        try
        {
            var errors = hotkeys!.Configure(dialog.Settings.Hotkeys);
            if (errors.Count > 0) { hotkeys.Configure(settings.Hotkeys); throw new InvalidOperationException(string.Join("\n", errors)); }
            try { await SettingsStore.SaveAsync(dialog.Settings); }
            catch { hotkeys.Configure(settings.Hotkeys); throw; }
            settings = dialog.Settings; ApplyTheme(); Status.Text = "設定を保存しました。";
        }
        catch (Exception error) { Report("設定を保存できません", error); }
    }
    private void ApplyTheme()
    {
        var dark = settings.DarkTheme;
        void Set(string key, string color) => Application.Current.Resources[key] = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
        Set("ShellBrush", dark ? "#151D2B" : "#F2F5F9"); Set("PanelBrush", dark ? "#202B3D" : "#FFFFFF");
        Set("TextBrush", dark ? "#E3EBF7" : "#243246"); Set("MutedBrush", dark ? "#A6B5CA" : "#65748B"); Set("LineBrush", dark ? "#35445D" : "#DEE5EF");
    }
    private void Tool_Checked(object sender, RoutedEventArgs e) { if (Editor is null) return; Editor.Tool = Enum.Parse<EditorTool>((string)((RadioButton)sender).Tag); }
    private void Shape_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (Editor is not null && ShapePicker.SelectedItem is ComboBoxItem { Tag: string value }) Editor.Tool = Enum.Parse<EditorTool>(value);
    }
    private void Color_Click(object sender, RoutedEventArgs e) { Editor.ApplyColor((string)((Button)sender).Tag); Status.Text = "色を変更しました（選択中の文字・図形・線にも適用）。"; }
    private void TextSize_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (Editor is not null && !synchronizing && TextSizePicker.SelectedItem is ComboBoxItem item)
            Editor.ApplyTextFontSize(double.Parse((string)item.Content, CultureInfo.InvariantCulture));
    }
    private void Width_Changed(object sender, SelectionChangedEventArgs e) { if (Editor is null) return; Editor.PenWidth = double.Parse((string)((ComboBoxItem)WidthPicker.SelectedItem).Tag, CultureInfo.InvariantCulture); Editor.UpdateTool(); }
    private void Fit_Click(object sender, RoutedEventArgs e) => Editor.FitPage();
    private void Zoom_Changed(object sender, RoutedPropertyChangedEventArgs<double> e) { if (Editor is not null && !synchronizing) Editor.SetZoom(e.NewValue); }
    private void Format_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (Editor is null || synchronizing || vm.CurrentPage is null || SizePicker.SelectedIndex < 0 || BackgroundPicker.SelectedIndex < 0) return;
        var sizes = new[] { (364/25.4*96,257/25.4*96), (297/25.4*96,210/25.4*96), (257/25.4*96,182/25.4*96), (1280d,720d) };
        var size = sizes[SizePicker.SelectedIndex]; vm.SetPageFormat(size.Item1, size.Item2, (BackgroundKind)BackgroundPicker.SelectedIndex);
    }
    private void DeletePage_Click(object sender, RoutedEventArgs e)
    {
        if (vm.Pages.Count > 1 && MessageBox.Show(this, "このページを削除しますか？（Undoで復元できます）", "ページ削除", MessageBoxButton.YesNo) == MessageBoxResult.Yes) vm.DeletePage();
    }
    private void MoveUp_Click(object sender, RoutedEventArgs e) => vm.MovePage(-1);
    private void MoveDown_Click(object sender, RoutedEventArgs e) => vm.MovePage(1);
    private void Rename_Click(object sender, RoutedEventArgs e) { var title = InputDialog.Ask(this, "ノートの名前", "ノート名", vm.Notebook.Title); if (title is not null) vm.Rename(title); }
    private void Thumbnail_Loaded(object sender, RoutedEventArgs e)
    {
        if (sender is Image image && image.DataContext is NotebookPage page) image.Source = NoteEditor.Render(page, vm.Notebook.Assets, 14);
    }
    private void RefreshThumbnails()
    {
        foreach (var image in Descendants<Image>(PageList)) if (image.DataContext is NotebookPage page) image.Source = NoteEditor.Render(page, vm.Notebook.Assets, 14);
    }
    private static IEnumerable<T> Descendants<T>(DependencyObject parent) where T : DependencyObject
    {
        for (var i=0; i<VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent,i); if (child is T match) yield return match;
            foreach (var descendant in Descendants<T>(child)) yield return descendant;
        }
    }
    private void Report(string operation, Exception error, Window? owner = null)
    {
        if (errorReporter is not null) { errorReporter(operation, error); return; }
        if (isClosed) return;
        Status.Text = operation + ": " + error.Message;
        MessageBox.Show(owner is { IsVisible: true } ? owner : this, operation + "\n\n" + error.Message, "ClassInk", MessageBoxButton.OK, MessageBoxImage.Warning);
    }
}
