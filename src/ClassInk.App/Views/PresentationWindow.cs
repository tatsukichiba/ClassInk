using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using ClassInk.App.Controls;
using ClassInk.App.ViewModels;

namespace ClassInk.App.Views;

public sealed class PresentationWindow : Window
{
    private readonly NotebookViewModel vm;
    private readonly NoteEditor editor = new() { WheelZoom = true, EdgeToEdge = true, Tool = EditorTool.Select };
    private readonly Grid root = new();
    private readonly Grid shade = new() { Background = Brushes.Black, Visibility = Visibility.Collapsed };
    private readonly Ellipse laser = new() { Width = 16, Height = 16, Fill = Brushes.Red, IsHitTestVisible = false, Visibility = Visibility.Collapsed };
    private readonly Canvas effects = new() { IsHitTestVisible = false };
    private readonly Path spotlight = new() { Fill = new SolidColorBrush(Color.FromArgb(195,0,0,0)), Visibility = Visibility.Collapsed };
    private bool laserOn;
    private bool spotOn;
    private readonly Button saveButton;
    private readonly MenuItem saveMenuItem;
    private readonly TextBlock saveMessage = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Border saveNotice;
    private readonly DispatcherTimer hideSaveNotice = new() { Interval = TimeSpan.FromSeconds(5) };
    private Func<Task<NotebookSaveResult>>? save;
    private bool saving;
    private bool closed;
    public event Action? DesktopOperationRequested;
    public PresentationWindow(NotebookViewModel viewModel)
    {
        vm = viewModel; Title = "ClassInk — ノート全画面"; WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.NoResize; Topmost = true;
        Content = root;
        root.Children.Add(editor); root.Children.Add(shade); root.Children.Add(effects);
        effects.Children.Add(spotlight); effects.Children.Add(laser);
        var tools = new TeachingToolbar(editor); root.Children.Add(tools);
        saveNotice = new Border { Child = saveMessage, Padding = new Thickness(12), Margin = new Thickness(16),
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, MaxWidth = 440,
            CornerRadius = new CornerRadius(8), BorderBrush = Brushes.SlateGray, BorderThickness = new Thickness(1),
            Visibility = Visibility.Collapsed, IsHitTestVisible = false };
        saveNotice.SetResourceReference(BackgroundProperty, "PanelBrush"); root.Children.Add(saveNotice);
        hideSaveNotice.Tick += (_, _) => { if (!saving) { saveNotice.Visibility = Visibility.Collapsed; hideSaveNotice.Stop(); } };
        void Button(string label, Action action) => tools.Add(label, action);
        saveButton = tools.Add("保存 Ctrl+S", async () => await RequestSaveAsync(), "表示中のノートを保存"); saveButton.IsEnabled = false;
        saveMenuItem = editor.AddContextAction("保存 Ctrl+S", async () => await RequestSaveAsync()); saveMenuItem.IsEnabled = false;
        Button("← 前", () => Move(-1)); Button("次 →", () => Move(1));
        Button("↶", vm.Undo); Button("↷", vm.Redo); Button("全体", editor.FitPage);
        Button("レーザー L", () => { laserOn = !laserOn; laser.Visibility = laserOn ? Visibility.Visible : Visibility.Collapsed; });
        Button("スポット S", () => { spotOn = !spotOn; spotlight.Visibility = spotOn ? Visibility.Visible : Visibility.Collapsed; });
        Button("暗転 B", ToggleBlackout); Button("終了 Esc", Close);
        Button("PCを操作 F4", RequestDesktopOperation);
        Button("隠す Tab", () => tools.Visibility = Visibility.Collapsed);
        editor.ObjectsChanged += objects => vm.ReplaceObjects(objects);
        editor.CopyRequested += () => Safe(() => CanvasClipboard.CopyFromEditor(editor, vm.Notebook, vm.CurrentPage!));
        editor.PasteRequested += () => Safe(() =>
        {
            editor.Flush();
            if (CanvasClipboard.Read() is { } content)
            {
                foreach (var bytes in content.Assets.Values) NoteEditor.Decode(bytes);
                var ids = vm.PasteObjects(content); editor.Tool = EditorTool.Select; editor.SelectObjects(ids); editor.Focus();
            }
        });
        editor.AddContextAction("PCを操作", RequestDesktopOperation);
        editor.UndoRequested += vm.Undo; editor.RedoRequested += vm.Redo;
        editor.ImageCropRequested += (id,region) => Safe(() =>
        {
            editor.Flush();
            var image=vm.CurrentPage!.Objects.OfType<ClassInk.Core.ImageObject>().Single(o=>o.Id==id);
            var crop=CanvasRegions.CropImage(image,vm.Notebook.Assets[image.AssetId],region);
            vm.CropImage(id,crop.Bytes,crop.Bounds.X,crop.Bounds.Y,crop.Bounds.Width,crop.Bounds.Height);
            editor.SelectObjects([id]);
        });
        vm.PageChanging += editor.Flush;
        vm.RenderRequested += Render;
        Loaded += (_, _) => Render(); SizeChanged += (_, _) => editor.FitPage();
        Closing += (_, e) => { if (saving) { e.Cancel = true; ShowSaveMessage("保存中です。完了してから終了してください。"); } };
        Closed += (_, _) => { closed = true; hideSaveNotice.Stop(); editor.Flush(); vm.RenderRequested -= Render; vm.PageChanging -= editor.Flush; };
        PreviewMouseMove += (_, e) =>
        {
            var p = e.GetPosition(effects); Canvas.SetLeft(laser,p.X-8); Canvas.SetTop(laser,p.Y-8);
            if (spotOn) spotlight.Data = new CombinedGeometry(GeometryCombineMode.Exclude, new RectangleGeometry(new Rect(0,0,ActualWidth,ActualHeight)), new EllipseGeometry(p,110,110));
        };
        shade.MouseDown += (_, _) => ToggleBlackout();
        PreviewKeyDown += (_, e) =>
        {
            if (HandleSaveShortcut(e.Key, Keyboard.Modifiers)) { e.Handled = true; return; }
            if (tools.IsKeyboardFocusWithin) return;
            if (editor.HandleCanvasKey(e.Key, Keyboard.Modifiers)) { e.Handled = true; return; }
            if (e.Key == Key.Escape) Close();
            else if (editor.IsEditingText) return;
            else if (e.Key==Key.F4 && Keyboard.Modifiers==ModifierKeys.None) RequestDesktopOperation();
            else if (e.Key == Key.Tab) tools.Visibility = tools.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
            else if (e.Key == Key.T && Keyboard.Modifiers == ModifierKeys.None) editor.Tool = EditorTool.Text;
            else if (e.Key == Key.P && Keyboard.Modifiers == ModifierKeys.None) editor.Tool = EditorTool.Pen;
            else if (e.Key == Key.V && Keyboard.Modifiers == ModifierKeys.None) editor.Tool = EditorTool.Select;
            else if (Keyboard.Modifiers == ModifierKeys.None && e.Key is (Key.Right or Key.PageDown)) Move(1);
            else if (Keyboard.Modifiers == ModifierKeys.None && e.Key is (Key.Left or Key.PageUp)) Move(-1);
            else if (e.Key == Key.B && Keyboard.Modifiers == ModifierKeys.None) ToggleBlackout();
            else if (e.Key == Key.L && Keyboard.Modifiers == ModifierKeys.None) { laserOn = !laserOn; laser.Visibility = laserOn ? Visibility.Visible : Visibility.Collapsed; }
            else if (e.Key == Key.S && Keyboard.Modifiers == ModifierKeys.None) { spotOn = !spotOn; spotlight.Visibility = spotOn ? Visibility.Visible : Visibility.Collapsed; }
            else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.Z) vm.Undo();
            else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.Y) vm.Redo();
            else return;
            e.Handled = true;
        };
    }
    private void ToggleBlackout() => shade.Visibility = shade.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
    public void FlushEditor() => editor.Flush();
    internal NoteEditor EditingSurface => editor;
    internal bool IsSaving => saving;
    internal void SetSaveHandler(Func<Task<NotebookSaveResult>> handler)
    {
        save = handler; saveButton.IsEnabled = saveMenuItem.IsEnabled = true;
    }
    internal bool HandleSaveShortcut(Key key, ModifierKeys modifiers)
    {
        if (key != Key.S || modifiers != ModifierKeys.Control) return false;
        _ = RequestSaveAsync(); return true;
    }
    internal async Task RequestSaveAsync()
    {
        if (closed || save is null || saving) return;
        saving = true; saveButton.IsEnabled = saveMenuItem.IsEnabled = false;
        ShowSaveMessage("保存中…");
        try
        {
            var result = await save();
            ShowSaveMessage(result switch
            {
                NotebookSaveResult.Saved => $"保存しました · {DateTime.Now:HH:mm}",
                NotebookSaveResult.AdditionalChanges => "保存中の追加編集は未保存です。もう一度Ctrl+Sで保存してください。",
                NotebookSaveResult.Cancelled => "保存を取り消しました。編集内容は残っています。",
                NotebookSaveResult.Busy => "別の処理が進行中です。完了後に保存してください。",
                _ => "保存できませんでした。編集内容は残っています。"
            });
        }
        catch (Exception error)
        {
            ShowSaveMessage("保存できませんでした。編集内容は残っています。");
            if (!closed) MessageBox.Show(this, error.Message, "ClassInk", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            saving = false;
            if (!closed) saveButton.IsEnabled = saveMenuItem.IsEnabled = true;
        }
    }
    internal void ShowSaveMessage(string message)
    {
        if (closed) return;
        saveMessage.Text = message; saveNotice.Visibility = Visibility.Visible;
        hideSaveNotice.Stop(); hideSaveNotice.Start();
    }
    private void RequestDesktopOperation()
    {
        if (saving) ShowSaveMessage("保存中です。完了してからPC操作へ切り替えてください。");
        else DesktopOperationRequested?.Invoke();
    }
    private void Move(int delta)
    {
        editor.Flush(); var index = vm.Pages.IndexOf(vm.CurrentPage!) + delta;
        if (index >= 0 && index < vm.Pages.Count) vm.CurrentPage = vm.Pages[index];
    }
    private void Render() { editor.LoadPage(vm.CurrentPage!,vm.Notebook.Assets); editor.FitPage(); }
    private void Safe(Action action)
    {
        try { action(); }
        catch(Exception error) { MessageBox.Show(this,error.Message,"ClassInk",MessageBoxButton.OK,MessageBoxImage.Warning); }
    }
}
