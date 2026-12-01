using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ClassInk.App.Controls;
using ClassInk.App.ViewModels;
using ClassInk.Core;

namespace ClassInk.App.Views;

public sealed record CaptureTransfer(byte[] Background, double Width, double Height, List<CanvasObject> Annotations, bool NewPage, bool Flattened);

public sealed class ScreenAnnotationWindow : Window
{
    private readonly NoteEditor editor = new() { WheelZoom = true, EdgeToEdge = true };
    private readonly NotebookViewModel vm = new();
    private readonly byte[] background;
    private readonly TextBlock status = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12,0,0,0) };
    public event Action<CaptureTransfer>? SendRequested;
    public bool StartZoomed { get; set; } = true;
    public ScreenAnnotationWindow(BitmapSource capture)
    {
        Title = "ClassInk — 画面注釈"; WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.NoResize; Topmost = true; Background = new SolidColorBrush(Color.FromRgb(31,41,55));
        background = NoteEditor.EncodePng(capture);
        var notebook = new Notebook { Pages = [new NotebookPage { Width = capture.PixelWidth, Height = capture.PixelHeight, Background = BackgroundKind.Blank,
            Objects = [new ImageObject { AssetId = "screen.png", Width = capture.PixelWidth, Height = capture.PixelHeight, IsBackground = true }] }], Assets = new() { ["screen.png"] = background } };
        vm.Reset(notebook);
        var root = new Grid(); Content = root; root.Children.Add(editor);
        var tools = new TeachingToolbar(editor); root.Children.Add(tools);
        tools.Add("↶", vm.Undo); tools.Add("↷", vm.Redo); tools.Add("全体", editor.FitPage);
        tools.Add("ノートへ", () => Safe(() => Send(false, false)), "背景と注釈を分離して新規ページへ取り込み");
        var more = tools.Add("その他", () => { });
        var menu = new ContextMenu(); more.ContextMenu = menu;
        void More(string label, Action action)
        {
            var item = new MenuItem { Header = label }; item.Click += (_, _) => Safe(action); menu.Items.Add(item);
        }
        More("現在のページへ（編集可能）", () => Send(false, true));
        More("画像として現在のページへ", () => Send(true, true));
        More("選択範囲を画像として取り込み", SendSelection);
        More("クリップボードへコピー", () => { editor.Flush(); Clipboard.SetImage(NoteEditor.Render(vm.CurrentPage!, vm.Notebook.Assets, 96)); status.Text = "コピーしました"; });
        More("注釈を全消去", editor.ClearAnnotations);
        more.Click += (_, _) => { menu.PlacementTarget = more; menu.IsOpen = true; };
        tools.Add("隠す Tab", () => tools.Visibility = Visibility.Collapsed); tools.Add("戻る Esc", Close);
        status.Text = "ホイールで拡大 · 中ボタンで移動 · Tで文字 · Tabでツールを表示/非表示 · Escで元の画面へ";
        status.Foreground = Brushes.White; status.TextWrapping = TextWrapping.Wrap;
        var hint = new Border { Child = status, Background = new SolidColorBrush(Color.FromArgb(210,25,35,50)), CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12), Margin = new Thickness(16), VerticalAlignment = VerticalAlignment.Top, HorizontalAlignment = HorizontalAlignment.Center, IsHitTestVisible = false };
        root.Children.Add(hint);
        editor.PenColor = "#E5484D"; editor.PenWidth = 3; editor.UpdateTool();
        editor.ObjectsChanged += objects => vm.ReplaceObjects(objects);
        vm.PageChanging += editor.Flush;
        vm.RenderRequested += Render;
        ContentRendered += (_, _) =>
        {
            Render(); editor.FitPage();
            if (StartZoomed)
            {
                var point = Mouse.GetPosition(editor.Scroller);
                point.X = Math.Clamp(point.X,0,editor.Scroller.ActualWidth); point.Y = Math.Clamp(point.Y,0,editor.Scroller.ActualHeight);
                editor.ZoomAt(editor.Zoom*2,point);
            }
            editor.Focus();
        };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { Close(); e.Handled = true; }
            else if (editor.IsEditingText) return;
            else if (e.Key == Key.Tab) { tools.Visibility = tools.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible; hint.Visibility = tools.Visibility; e.Handled = true; }
            else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.Z) { vm.Undo(); e.Handled = true; }
            else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.Y) { vm.Redo(); e.Handled = true; }
            else if (Keyboard.Modifiers == ModifierKeys.None)
            {
                var tool = e.Key switch { Key.T => EditorTool.Text, Key.P => EditorTool.Pen, Key.H => EditorTool.Highlighter, Key.E => EditorTool.Eraser, Key.V => EditorTool.Select, _ => (EditorTool?)null };
                if (tool.HasValue) { editor.Tool = tool.Value; e.Handled = true; }
                else if (e.Key == Key.Home) { editor.FitPage(); e.Handled = true; }
            }
        };
    }
    private void Render() => editor.LoadPage(vm.CurrentPage!, vm.Notebook.Assets);
    private void Send(bool flatten, bool current)
    {
        editor.Flush(); var page = vm.CurrentPage!;
        var image = flatten ? NoteEditor.EncodePng(NoteEditor.Render(page, vm.Notebook.Assets, 96)) : background;
        SendRequested?.Invoke(new(image, page.Width, page.Height, page.Objects.Where(o => o is not ImageObject { IsBackground: true }).ToList(), !current, flatten));
    }
    private void SendSelection()
    {
        var bounds = editor.Ink.GetSelectionBounds();
        if (bounds.IsEmpty || bounds.Width < 1 || bounds.Height < 1) { status.Text = "選択ツールで注釈を囲んでから実行してください"; return; }
        editor.Flush(); var image = NoteEditor.Render(vm.CurrentPage!, vm.Notebook.Assets, 96);
        bounds.Intersect(new Rect(0,0,image.PixelWidth,image.PixelHeight));
        if (bounds.IsEmpty || bounds.Width < 1 || bounds.Height < 1) return;
        var x = Math.Max(0,(int)Math.Floor(bounds.X)); var y = Math.Max(0,(int)Math.Floor(bounds.Y));
        var rect = new Int32Rect(x,y,Math.Min(image.PixelWidth-x,(int)Math.Ceiling(bounds.Right)-x),Math.Min(image.PixelHeight-y,(int)Math.Ceiling(bounds.Bottom)-y));
        var cropped = new CroppedBitmap(image,rect);
        SendRequested?.Invoke(new(NoteEditor.EncodePng(cropped), rect.Width, rect.Height, [], true, true));
    }
    private void Safe(Action action)
    {
        try { action(); }
        catch (Exception error) { status.Text = "操作に失敗: " + error.Message; MessageBox.Show(this, error.Message, "画面注釈", MessageBoxButton.OK, MessageBoxImage.Warning); }
    }
}
