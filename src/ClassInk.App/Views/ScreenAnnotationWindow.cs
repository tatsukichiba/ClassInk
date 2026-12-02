using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ClassInk.App.Controls;
using ClassInk.App.ViewModels;
using ClassInk.Core;

namespace ClassInk.App.Views;

public sealed record CaptureTransfer(byte[] Background, double Width, double Height, List<CanvasObject> Annotations, bool NewPage, bool Flattened);

public sealed class ScreenAnnotationWindow : Window
{
    private readonly NoteEditor editor = new() { WheelZoom=true, EdgeToEdge=true, Tool=EditorTool.Region, AllowBackgroundSelection=false };
    private readonly NotebookViewModel vm = new();
    private byte[] background;
    private readonly TextBlock status = new() { Foreground=Brushes.White, TextWrapping=TextWrapping.Wrap };
    private readonly DispatcherTimer hideTools = new() { Interval=TimeSpan.FromSeconds(4) };
    public event Action<CaptureTransfer>? SendRequested;
    public event Action? DesktopOperationRequested;
    public bool StartZoomed { get; set; }
    public ScreenAnnotationWindow(BitmapSource capture)
    {
        Title="ClassInk — 画面拡大"; WindowStyle=WindowStyle.None; ResizeMode=ResizeMode.NoResize; Topmost=true; Background=Brushes.Black;
        background=NoteEditor.EncodePng(capture);
        vm.Reset(new Notebook { Pages=[new NotebookPage { Width=capture.PixelWidth,Height=capture.PixelHeight,Background=BackgroundKind.Blank,
            Objects=[new ImageObject { AssetId="screen.png",Width=capture.PixelWidth,Height=capture.PixelHeight,IsBackground=true }] }],Assets=new() { ["screen.png"]=background } });
        var root=new Grid(); Content=root; root.Children.Add(editor);
        editor.PenColor="#E5484D"; editor.PenWidth=5; editor.UpdateTool();
        var tools=new TeachingToolbar(editor,true); root.Children.Add(tools);
        tools.Add("↶",vm.Undo); tools.Add("↷",vm.Redo); tools.Add("全体",editor.FitPage);
        tools.Add("PCを操作 F4", () => DesktopOperationRequested?.Invoke(), "注釈を残して下のアプリを操作。Ctrl+Alt+1で書き込みへ戻る");
        var copy=tools.Add("コピー Ctrl+C",()=>Safe(CopySelection),"選択範囲をコピー。ノート画面でCtrl+Vして貼り付け");
        tools.Add("ノートへ",()=>Safe(()=> { if(editor.SelectedRegion.HasValue) SendSelection(); else Send(false,false); }),"選択範囲を現在ページへ。未選択なら画面全体を新規ページへ");
        var more=tools.Add("その他",()=> { }); var menu=new ContextMenu(); more.ContextMenu=menu;
        void More(string label,Action action) { var item=new MenuItem { Header=label }; item.Click+=(_,_)=>Safe(action); menu.Items.Add(item); }
        More("画面全体を現在ページへ（編集可能）",()=>Send(false,true));
        More("画面全体を画像として現在ページへ",()=>Send(true,true));
        More("選択範囲を現在のノートへ",SendSelection);
        More("画面全体をクリップボードへ",()=> { editor.Flush(); var page=vm.CurrentPage!; CanvasClipboard.Copy(CanvasClipboard.Image(NoteEditor.EncodePng(NoteEditor.Render(page,vm.Notebook.Assets,96)),page.Width,page.Height)); });
        More("注釈を全消去",editor.ClearAnnotations);
        more.Click+=(_,_)=> { menu.PlacementTarget=more; menu.IsOpen=true; };
        var reveal=new Button { Content="操作メニューを表示  Tab",HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Bottom,
            Margin=new Thickness(16),Visibility=Visibility.Collapsed,Opacity=.85,Focusable=false };
        root.Children.Add(reveal);
        status.Text="画面拡大 · ドラッグで範囲選択 / Shiftで正方形 / ホイールで拡大\nTab：メニューだけ隠す・表示する　　Esc：画面拡大を終了して元のアプリへ戻る";
        var hint=new Border { Child=status,Background=new SolidColorBrush(Color.FromArgb(210,25,35,50)),CornerRadius=new CornerRadius(8),
            Padding=new Thickness(12),Margin=new Thickness(16),VerticalAlignment=VerticalAlignment.Top,HorizontalAlignment=HorizontalAlignment.Center,IsHitTestVisible=false };
        root.Children.Add(hint);
        void ShowTools() { tools.Visibility=Visibility.Visible; reveal.Visibility=Visibility.Collapsed; hideTools.Stop(); hideTools.Start(); }
        void HideTools() { tools.Visibility=Visibility.Collapsed; hint.Visibility=Visibility.Collapsed; reveal.Visibility=Visibility.Visible; }
        reveal.Click+=(_,_)=>ShowTools();
        tools.Add("メニューを隠す Tab",HideTools); tools.Add("画面拡大を終了 Esc",Close);
        hideTools.Tick+=(_,_)=>
        {
            hint.Visibility=Visibility.Collapsed;
            if(!tools.IsMouseOver && !menu.IsOpen && !editor.IsEditingText && !editor.IsSelectingRegion) HideTools();
        };
        editor.RegionChanged+=region=> { copy.IsEnabled=region is { Width:>=2,Height:>=2 }; if(copy.IsEnabled) ShowTools(); };
        editor.ToolChanged+=_=> { copy.IsEnabled=editor.SelectedRegion.HasValue || editor.GetSelectedObjects().Count>0; ShowTools(); };
        editor.Ink.SelectionChanged+=(_,_)=>copy.IsEnabled=editor.SelectedRegion.HasValue || editor.GetSelectedObjects().Count>0;
        copy.IsEnabled=false;
        editor.ObjectsChanged+=objects=>vm.ReplaceObjects(objects); vm.PageChanging+=editor.Flush; vm.RenderRequested+=Render;
        editor.CopyRequested += () => Safe(CopySelection);
        editor.UndoRequested += vm.Undo; editor.RedoRequested += vm.Redo;
        editor.AddContextAction("選択範囲をノートへ", () => Safe(SendSelection));
        editor.AddContextAction("注釈を残してPCを操作", () => DesktopOperationRequested?.Invoke());
        editor.AddContextAction("画面拡大を終了", Close);
        ContentRendered+=(_,_)=>
        {
            Render(); editor.FitPage();
            if(StartZoomed)
            {
                var point=Mouse.GetPosition(editor.Scroller); point.X=Math.Clamp(point.X,0,editor.Scroller.ActualWidth); point.Y=Math.Clamp(point.Y,0,editor.Scroller.ActualHeight);
                editor.ZoomAt(editor.Zoom*2,point);
            }
            editor.Focus(); hideTools.Start();
        };
        Closed+=(_,_)=>hideTools.Stop();
        PreviewKeyDown+=(_,e)=>
        {
            if(tools.IsKeyboardFocusWithin) return;
            if(editor.HandleCanvasKey(e.Key,Keyboard.Modifiers)) { e.Handled=true; return; }
            if(e.Key==Key.Escape) { Close(); e.Handled=true; }
            else if(editor.IsEditingText) return;
            else if(e.Key==Key.F4 && Keyboard.Modifiers==ModifierKeys.None) { DesktopOperationRequested?.Invoke(); e.Handled=true; }
            else if(e.Key==Key.Tab) { if(tools.Visibility==Visibility.Visible) HideTools(); else ShowTools(); e.Handled=true; }
            else if(Keyboard.Modifiers==ModifierKeys.Control && e.Key==Key.C) { Safe(CopySelection); e.Handled=true; }
            else if(Keyboard.Modifiers==ModifierKeys.Control && e.Key==Key.Z) { vm.Undo(); e.Handled=true; }
            else if(Keyboard.Modifiers==ModifierKeys.Control && e.Key==Key.Y) { vm.Redo(); e.Handled=true; }
            else if(Keyboard.Modifiers==ModifierKeys.None)
            {
                var tool=e.Key switch { Key.T=>EditorTool.Text,Key.P=>EditorTool.Pen,Key.H=>EditorTool.Highlighter,Key.E=>EditorTool.Eraser,Key.V=>EditorTool.Region,_=>(EditorTool?)null };
                if(tool.HasValue) { editor.Tool=tool.Value; e.Handled=true; }
                else if(e.Key==Key.Home) { editor.FitPage(); e.Handled=true; }
            }
        };
    }
    private void Render()=>editor.LoadPage(vm.CurrentPage!,vm.Notebook.Assets);
    internal BitmapSource CreateDesktopInk()
    {
        editor.Flush(); return NoteEditor.RenderAnnotations(vm.CurrentPage!, vm.Notebook.Assets);
    }
    internal void UpdateCapture(BitmapSource capture)
    {
        var page=vm.CurrentPage!;
        if(page.Width!=capture.PixelWidth || page.Height!=capture.PixelHeight)
        {
            var fit=CoordinateTransform.Fit(page.Width,page.Height,capture.PixelWidth,capture.PixelHeight);
            var objects=page.Objects.Where(o=>o is not ImageObject { IsBackground:true }).Select(o=>
            {
                var transformed=CoordinateTransform.Transform(o,fit.Scale,fit.X,fit.Y); transformed.Id=o.Id; return transformed;
            }).ToList();
            var image=page.Objects.OfType<ImageObject>().Single(o=>o.IsBackground);
            image.Width=capture.PixelWidth; image.Height=capture.PixelHeight;
            page.Objects=[image,..objects]; page.Width=capture.PixelWidth; page.Height=capture.PixelHeight;
            vm.History.Clear();
        }
        background=NoteEditor.EncodePng(capture); vm.Notebook.Assets["screen.png"]=background;
        Render(); editor.FitPage();
        status.Text="画面を更新しました。F4でPC操作 / Ctrl+Alt+1で書き込みへ戻る。注釈は保持しています。";
    }
    private void Send(bool flatten,bool current)
    {
        editor.Flush(); var page=vm.CurrentPage!;
        var image=flatten?NoteEditor.EncodePng(NoteEditor.Render(page,vm.Notebook.Assets,96)):background;
        SendRequested?.Invoke(new(image,page.Width,page.Height,page.Objects.Where(o=>o is not ImageObject { IsBackground:true }).ToList(),!current,flatten));
    }
    private BitmapSource SelectedBitmap()
    {
        var bounds=editor.SelectedRegion ?? editor.Ink.GetSelectionBounds();
        if(bounds.IsEmpty || bounds.Width<2 || bounds.Height<2) throw new InvalidOperationException("「範囲選択」でコピーする場所をドラッグしてください。Shiftで正方形になります。");
        editor.Flush(); var page=vm.CurrentPage!;
        return CanvasRegions.Crop(NoteEditor.Render(page,vm.Notebook.Assets,96),bounds,new Rect(0,0,page.Width,page.Height));
    }
    private void SendSelection()
    {
        var bitmap=SelectedBitmap(); SendRequested?.Invoke(new(NoteEditor.EncodePng(bitmap),bitmap.PixelWidth,bitmap.PixelHeight,[],false,true));
    }
    private void CopySelection()
    {
        if(!editor.SelectedRegion.HasValue && editor.GetSelectedObjects() is { Count:>0 } objects) CanvasClipboard.Copy(CanvasClipboard.Selection(vm.Notebook,objects));
        else { var bitmap=SelectedBitmap(); CanvasClipboard.Copy(CanvasClipboard.Image(NoteEditor.EncodePng(bitmap),bitmap.PixelWidth,bitmap.PixelHeight)); }
        status.Text="コピーしました。Ctrl+Alt+3でノートを表示し、Ctrl+Vで貼り付けできます。";
    }
    private void Safe(Action action)
    {
        try { action(); }
        catch(Exception error) { status.Text="操作に失敗: "+error.Message; MessageBox.Show(this,error.Message,"画面拡大",MessageBoxButton.OK,MessageBoxImage.Warning); }
    }
}
