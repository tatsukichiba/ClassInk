using System.Windows;
using System.Windows.Controls;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using ClassInk.Core;
using InkStrokeModel = ClassInk.Core.InkStroke;
using Path = System.Windows.Shapes.Path;

namespace ClassInk.App.Controls;

public enum EditorTool { Pen, Highlighter, Eraser, Select, Pan, Line, Arrow, Rectangle, Ellipse, Text, Region }

public sealed class NoteEditor : UserControl
{
    private static readonly Guid StrokeId = new("266f7955-f478-4c4c-8062-e04332621568");
    public ScrollViewer Scroller { get; } = new() { HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, CanContentScroll = false };
    public Grid Surface { get; } = new() { ClipToBounds = true };
    public InkCanvas Ink { get; } = new() { Background = Brushes.Transparent, EditingModeInverted = InkCanvasEditingMode.EraseByStroke };
    private readonly Canvas images = new() { IsHitTestVisible = false };
    private readonly Border paper = new() { Margin = new Thickness(28), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly ScaleTransform scale = new(1, 1);
    private readonly Canvas textLayer = new();
    private readonly Canvas regionLayer = new() { IsHitTestVisible = false };
    private readonly Rectangle regionOutline = new() { Stroke = Brushes.DodgerBlue, StrokeThickness = 2, Fill = new SolidColorBrush(Color.FromArgb(35,37,99,235)), StrokeDashArray = new DoubleCollection { 4,2 } };
    private Point? regionStart;
    private Rect? selectedRegion;
    private Guid? cropImageId;
    private Rect? cropLimit;
    private Border? textFrame;
    private TextBox? textInput;
    private FrameworkElement? textElement;
    private TextObject? textDraft;
    private bool newText;
    private bool finishingText;
    private NotebookPage? page;
    private IReadOnlyDictionary<string, byte[]> assets = new Dictionary<string, byte[]>();
    private bool loading;
    private bool pendingCommit;
    private Point? dragStart;
    private Point? panStart;
    private double panX, panY;
    private ShapeObject? drawing;
    private FrameworkElement? preview;
    private List<(FrameworkElement Element, Point Position)>? movingElements;
    private StrokeCollection? movingStrokes;
    private Point selectionDragStart;
    private Rect selectionDragBounds;
    private Vector selectionDragOffset;
    internal bool IsDraggingSelection => movingElements is not null;
    private EditorTool tool;
    public EditorTool Tool
    {
        get => tool;
        set
        {
            if (tool == value) return;
            FinishSelectionDrag(); CommitTextEditing();
            if (value != EditorTool.Region) ClearRegion();
            else Ink.Select(new StrokeCollection(), Array.Empty<UIElement>());
            tool = value; UpdateTool(); ToolChanged?.Invoke(value);
        }
    }
    public string PenColor { get; set; } = "#243246";
    public double PenWidth { get; set; } = 3;
    public bool WheelZoom { get; set; }
    public bool AllowBackgroundSelection { get; set; } = true;
    public Rect? SelectedRegion => selectedRegion;
    public bool IsSelectingRegion => regionStart.HasValue;
    public bool IsCroppingImage => cropImageId.HasValue;
    public bool EdgeToEdge
    {
        get => paper.Margin.Left == 0;
        set
        {
            paper.Margin = new Thickness(value ? 0 : 28);
            paper.HorizontalAlignment = value ? HorizontalAlignment.Left : HorizontalAlignment.Center;
            paper.VerticalAlignment = value ? VerticalAlignment.Top : VerticalAlignment.Center;
            Scroller.HorizontalScrollBarVisibility = value ? ScrollBarVisibility.Hidden : ScrollBarVisibility.Auto;
            Scroller.VerticalScrollBarVisibility = value ? ScrollBarVisibility.Hidden : ScrollBarVisibility.Auto;
        }
    }
    public bool IsEditingText => textInput is not null;
    internal bool HasUncommittedChanges
    {
        get
        {
            if (pendingCommit) return true;
            if (textInput is null || textDraft is null || textElement is null) return false;
            if (newText) return !string.IsNullOrWhiteSpace(textInput.Text);
            return textElement.Tag is TextObject original &&
                (textInput.Text != original.Text || textDraft.FontSize != original.FontSize || textDraft.Color != original.Color);
        }
    }
    public double TextFontSize { get; private set; } = 32;
    public double Zoom => scale.ScaleX;
    public event Action<List<CanvasObject>>? ObjectsChanged;
    public event Action<double>? ZoomChanged;
    public event Action<EditorTool>? ToolChanged;
    public event Action<double>? TextStyleChanged;
    public event Action<Rect?>? RegionChanged;
    public event Action<Guid, Rect>? ImageCropRequested;
    public event Action? CopyRequested;
    public event Action? PasteRequested;
    public event Action? UndoRequested;
    public event Action? RedoRequested;
    private readonly ContextMenu contextActions = new();
    private MenuItem copyAction = null!, pasteAction = null!, duplicateAction = null!, deleteAction = null!;
    private MenuItem editTextAction = null!, cropAction = null!, applyCropAction = null!, cancelCropAction = null!;
    public NoteEditor()
    {
        Focusable = true;
        Surface.Children.Add(images); Surface.Children.Add(Ink); Surface.Children.Add(textLayer); Surface.Children.Add(regionLayer);
        paper.Child = Surface; paper.LayoutTransform = scale; Scroller.Content = paper; Content = Scroller;
        Ink.StrokeCollected += (_, _) => QueueCommit();
        Ink.Strokes.StrokesChanged += (_, _) => QueueCommit();
        Ink.StrokeErased += (_, _) => QueueCommit();
        Ink.SelectionMoved += (_, _) => QueueCommit(); Ink.SelectionResized += (_, _) => QueueCommit();
        Ink.SelectionChanged += (_, _) =>
        {
            if (!IsEditingText && Ink.GetSelectedElements().OfType<FrameworkElement>().FirstOrDefault()?.Tag is TextObject text)
            {
                TextFontSize = text.FontSize; TextStyleChanged?.Invoke(TextFontSize);
            }
        };
        Ink.PreviewMouseLeftButtonDown += OnDrawStart;
        Ink.PreviewMouseMove += OnDrawMove;
        Ink.PreviewMouseLeftButtonUp += OnDrawEnd;
        Ink.LostMouseCapture += (_, _) => { if (drawing is not null) FinishShape(); FinishSelectionDrag(); if (regionStart.HasValue) FinishRegion(); };
        PreviewMouseDown += OnPanStart; PreviewMouseMove += OnPanMove; PreviewMouseUp += OnPanEnd;
        PreviewMouseWheel += OnWheel;
        PreviewKeyDown += OnEditorKeyDown;
        ConfigureContextMenu();
        Ink.PreviewMouseRightButtonDown += (_, e) =>
        {
            CommitTextEditing();
            if (Tool != EditorTool.Region) SelectAt(e.GetPosition(Ink));
            Ink.Focus();
        };
        UpdateTool();
    }
    private void ConfigureContextMenu()
    {
        MenuItem Add(string title, Action action, string shortcut = "")
        {
            var item = new MenuItem { Header = title, InputGestureText = shortcut };
            item.Click += (_, _) => action(); contextActions.Items.Add(item); return item;
        }
        Add("オブジェクトを選択", () => Tool = EditorTool.Select, "V");
        Add("範囲を選択", () => Tool = EditorTool.Region);
        Add("ペン", () => Tool = EditorTool.Pen, "P");
        Add("文字を追加", () => Tool = EditorTool.Text, "T");
        Add("すべて選択", SelectAllObjects, "Ctrl+A");
        contextActions.Items.Add(new Separator());
        copyAction = Add("コピー", () => CopyRequested?.Invoke(), "Ctrl+C");
        pasteAction = Add("貼り付け", () => PasteRequested?.Invoke(), "Ctrl+V");
        duplicateAction = Add("複製", DuplicateSelection, "Ctrl+D");
        deleteAction = Add("削除", DeleteSelection, "Delete");
        editTextAction = Add("文字を編集", EditSelectedText, "F2");
        cropAction = Add("画像をトリミング", () => BeginImageCrop());
        applyCropAction = Add("トリミングを確定", () => ApplyImageCrop(), "Enter");
        cancelCropAction = Add("トリミングを取り消す", CancelImageCrop, "Esc");
        contextActions.Items.Add(new Separator());
        Add("元に戻す", () => UndoRequested?.Invoke(), "Ctrl+Z");
        Add("やり直す", () => RedoRequested?.Invoke(), "Ctrl+Y");
        Add("全体を表示", FitPage);
        contextActions.Opened += (_, _) => UpdateContextMenuState();
        Ink.ContextMenu = contextActions;
    }
    public MenuItem AddContextAction(string title, Action action)
    {
        var item = new MenuItem { Header = title };
        item.Click += (_, _) => action(); contextActions.Items.Add(item); return item;
    }
    internal void UpdateContextMenuState()
    {
        var objects = GetSelectedObjects(); var selected = objects.Count > 0;
        copyAction.IsEnabled = CopyRequested is not null && (selected || SelectedRegion is { Width: >= 2, Height: >= 2 });
        pasteAction.IsEnabled = PasteRequested is not null;
        duplicateAction.IsEnabled = deleteAction.IsEnabled = selected;
        editTextAction.IsEnabled = objects.Count == 1 && objects[0] is TextObject;
        cropAction.IsEnabled = objects.Count == 1 && objects[0] is ImageObject;
        applyCropAction.Visibility = cancelCropAction.Visibility = IsCroppingImage ? Visibility.Visible : Visibility.Collapsed;
        applyCropAction.IsEnabled = SelectedRegion is { Width: >= 2, Height: >= 2 };
    }
    public void SelectAt(Point position)
    {
        if (IsEditingText) return;
        var stroke = Ink.Strokes.HitTest(position, 8 / Zoom).LastOrDefault();
        if (stroke is not null)
        {
            if (!Ink.GetSelectedStrokes().Contains(stroke)) Ink.Select(new StrokeCollection { stroke });
            return;
        }
        var element = Ink.Children.OfType<FrameworkElement>().LastOrDefault(el =>
            new Rect(InkCanvas.GetLeft(el), InkCanvas.GetTop(el), el.Width, el.Height).Contains(position));
        if (element is not null && !Ink.GetSelectedElements().Contains(element)) Ink.Select(new StrokeCollection(), new[] { element });
        else if (element is null) Ink.Select(new StrokeCollection(), Array.Empty<UIElement>());
    }
    public void UpdateTool()
    {
        Ink.EditingMode = IsEditingText ? InkCanvasEditingMode.None : Tool switch { EditorTool.Pen or EditorTool.Highlighter => InkCanvasEditingMode.Ink, EditorTool.Eraser => InkCanvasEditingMode.EraseByStroke, EditorTool.Select => InkCanvasEditingMode.Select, _ => InkCanvasEditingMode.None };
        Ink.DefaultDrawingAttributes = new DrawingAttributes { Color = (Color)ColorConverter.ConvertFromString(PenColor), Width = Tool == EditorTool.Highlighter ? PenWidth * 5 : PenWidth, Height = Tool == EditorTool.Highlighter ? PenWidth * 5 : PenWidth, IsHighlighter = Tool == EditorTool.Highlighter, FitToCurve = true, IgnorePressure = false };
        Cursor = Tool == EditorTool.Pan ? Cursors.Hand : Cursors.Arrow;
        Ink.UseCustomCursor = true;
        Ink.Cursor = Tool is EditorTool.Pen or EditorTool.Highlighter or EditorTool.Eraser ? Cursors.Cross : Cursor;
    }
    public void LoadPage(NotebookPage value, IReadOnlyDictionary<string, byte[]> assetData)
    {
        // A history replay replaces the model; it must not commit an obsolete editing draft.
        EndSelectionDrag(false);
        EndTextEditing(false);
        ClearRegion();
        loading = true;
        try
        {
            page = value; assets = assetData;
            Ink.Strokes.Clear(); Ink.Children.Clear(); images.Children.Clear();
            Surface.Width = value.Width; Surface.Height = value.Height;
            Ink.Width = value.Width; Ink.Height = value.Height;
            Surface.Background = BackgroundBrush(value.Background);
            foreach (var obj in value.Objects.OrderBy(o => o.ZIndex))
            {
                if (obj is InkStrokeModel ink) Ink.Strokes.Add(ToStroke(ink));
                else
                {
                    var element = CreateElement(obj, assets);
                    if (obj is ImageObject { IsBackground: true } && !AllowBackgroundSelection) images.Children.Add(element);
                    else Ink.Children.Add(element);
                }
            }
        }
        finally { loading = false; }
    }
    public List<CanvasObject> GetObjects()
    {
        var objects = images.Children.OfType<FrameworkElement>().Select(ElementModel).ToList();
        objects.AddRange(Ink.Children.OfType<FrameworkElement>().Where(e => e != preview).Select(ElementModel));
        var originals = page?.Objects.OfType<InkStrokeModel>().ToDictionary(o => o.Id) ?? [];
        foreach (var stroke in Ink.Strokes)
        {
            var model = FromStroke(stroke);
            // WPF normalizes color strings and computes bounds. Preserve unedited serialized data.
            if (originals.TryGetValue(model.Id, out var original) && original.Thickness == model.Thickness && original.IsHighlighter == model.IsHighlighter
                && (Color)ColorConverter.ConvertFromString(original.Color) == stroke.DrawingAttributes.Color && original.Points.SequenceEqual(model.Points))
                objects.Add(ModelJson.Clone(original));
            else objects.Add(model);
        }
        var order = page?.Objects.ToDictionary(o => o.Id, o => o.ZIndex) ?? [];
        var next = order.Count == 0 ? 0 : order.Values.Max()+1;
        foreach (var obj in objects) obj.ZIndex = order.TryGetValue(obj.Id, out var index) ? index : next++;
        return objects.OrderBy(o => o.ZIndex).ToList();
    }
    private void QueueCommit()
    {
        if (loading || pendingCommit) return;
        pendingCommit = true;
        Dispatcher.BeginInvoke(() => { pendingCommit = false; if (!loading && page is not null) ObjectsChanged?.Invoke(GetObjects()); });
    }
    public void Flush() { CommitTextEditing(); if (page is not null) ObjectsChanged?.Invoke(GetObjects()); }
    internal List<CanvasObject> GetRecoveryObjects()
    {
        var objects = GetObjects();
        if (textInput is null || textDraft is null) return objects;
        var index = objects.FindIndex(o => o.Id == textDraft.Id);
        if (index < 0) return objects;
        var draft = ReadTextDraft(); draft.ZIndex = objects[index].ZIndex;
        if (string.IsNullOrWhiteSpace(draft.Text)) objects.RemoveAt(index);
        else objects[index] = draft;
        return objects;
    }
    public void DeleteSelection()
    {
        if (IsEditingText) return;
        foreach (var element in Ink.GetSelectedElements().ToList()) Ink.Children.Remove(element);
        var strokes = Ink.GetSelectedStrokes(); if (strokes.Count > 0) Ink.Strokes.Remove(strokes);
        QueueCommit();
    }
    public void ClearAnnotations()
    {
        CommitTextEditing();
        Ink.Strokes.Clear(); Ink.Children.Clear(); QueueCommit();
    }
    public void SetZoom(double value)
    {
        value = Math.Clamp(value, .15, 6);
        scale.ScaleX = value; scale.ScaleY = value; ZoomChanged?.Invoke(value);
    }
    public void FitPage()
    {
        if (page is null || Scroller.ActualWidth < 100) return;
        Scroller.UpdateLayout();
        var padding = EdgeToEdge ? 0 : 64;
        SetZoom(Math.Min((Scroller.ViewportWidth - padding) / page.Width, (Scroller.ViewportHeight - padding) / page.Height));
        Scroller.ScrollToHorizontalOffset(0); Scroller.ScrollToVerticalOffset(0);
    }
    public void ZoomAt(double value, Point viewportPoint)
    {
        // Translate through the actual layout, including centering, margins and DPI scaling.
        var logicalPoint = Scroller.TranslatePoint(viewportPoint, Surface);
        SetZoom(value); Scroller.UpdateLayout();
        var projected = Surface.TranslatePoint(logicalPoint, Scroller);
        Scroller.ScrollToHorizontalOffset(Scroller.HorizontalOffset + projected.X - viewportPoint.X);
        Scroller.ScrollToVerticalOffset(Scroller.VerticalOffset + projected.Y - viewportPoint.Y);
    }
    private void OnWheel(object sender, MouseWheelEventArgs e)
    {
        if (!WheelZoom && !Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) return;
        if (IsEditingText) return;
        ZoomAt(Zoom * (e.Delta > 0 ? 1.15 : 1 / 1.15), e.GetPosition(Scroller));
        e.Handled = true;
    }
    private void OnPanStart(object sender, MouseButtonEventArgs e)
    {
        if (IsEditingText && textFrame is not null && !IsInside(e.OriginalSource as DependencyObject, textFrame)) CommitTextEditing();
        if (e.ChangedButton != MouseButton.Middle && !(Tool == EditorTool.Pan && e.ChangedButton == MouseButton.Left)) return;
        panStart = e.GetPosition(this); panX = Scroller.HorizontalOffset; panY = Scroller.VerticalOffset;
        CaptureMouse(); e.Handled = true;
    }
    private void OnPanMove(object sender, MouseEventArgs e)
    {
        if (panStart is not { } start) return;
        var point = e.GetPosition(this);
        Scroller.ScrollToHorizontalOffset(panX + start.X - point.X); Scroller.ScrollToVerticalOffset(panY + start.Y - point.Y);
        e.Handled = true;
    }
    private void OnPanEnd(object sender, MouseButtonEventArgs e)
    {
        if (panStart is null) return; panStart = null; ReleaseMouseCapture(); e.Handled = true;
    }
    private void OnDrawStart(object sender, MouseButtonEventArgs e)
    {
        var position = e.GetPosition(Ink);
        if (Tool == EditorTool.Region)
        {
            regionStart = position; SetRegion(CanvasRegions.FromDrag(position,position,RegionLimit,Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)));
            Ink.CaptureMouse(); e.Handled = true; return;
        }
        if (Tool == EditorTool.Select)
        {
            if (BeginSelectionInteraction(position,Keyboard.Modifiers,e.ClickCount))
            {
                if (!IsEditingText) Ink.Focus();
                if (IsDraggingSelection) Ink.CaptureMouse();
                e.Handled = true;
            }
            return;
        }
        var hit = Ink.Children.OfType<FrameworkElement>().Reverse().FirstOrDefault(element =>
            new Rect(InkCanvas.GetLeft(element), InkCanvas.GetTop(element), element.Width, element.Height).Contains(position));
        if (Tool == EditorTool.Text && hit?.Tag is TextObject)
        {
            BeginTextEditing(hit); e.Handled = true; return;
        }
        if (Tool == EditorTool.Text)
        {
            InsertText(position);
            e.Handled = true; return;
        }
        if (Tool is not (EditorTool.Line or EditorTool.Arrow or EditorTool.Rectangle or EditorTool.Ellipse)) return;
        dragStart = e.GetPosition(Ink); Ink.CaptureMouse();
        drawing = new ShapeObject { X = dragStart.Value.X, Y = dragStart.Value.Y, Width = 1, Height = 1, Color = PenColor, Thickness = PenWidth,
            Kind = Tool switch { EditorTool.Arrow => ShapeKind.Arrow, EditorTool.Rectangle => ShapeKind.Rectangle, EditorTool.Ellipse => ShapeKind.Ellipse, _ => ShapeKind.Line } };
        preview = CreateElement(drawing, assets); Ink.Children.Add(preview); e.Handled = true;
    }
    private void OnDrawMove(object sender, MouseEventArgs e)
    {
        if (IsDraggingSelection)
        {
            MoveSelectionDrag(e.GetPosition(Ink));
            e.Handled=true; return;
        }
        if (regionStart is { } regionOrigin)
        {
            SetRegion(CanvasRegions.FromDrag(regionOrigin,e.GetPosition(Ink),RegionLimit,Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)));
            e.Handled = true; return;
        }
        if (drawing is null || dragStart is not { } start) return;
        var point = e.GetPosition(Ink);
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) && drawing.Kind is ShapeKind.Rectangle or ShapeKind.Ellipse)
        {
            var bounds = CanvasRegions.FromDrag(start,point,new Rect(0,0,Surface.Width,Surface.Height),true);
            point = new Point(point.X < start.X ? bounds.Left : bounds.Right,point.Y < start.Y ? bounds.Top : bounds.Bottom);
        }
        drawing.X = Math.Min(start.X, point.X); drawing.Y = Math.Min(start.Y, point.Y);
        drawing.Width = Math.Max(1, Math.Abs(point.X-start.X)); drawing.Height = Math.Max(1, Math.Abs(point.Y-start.Y));
        drawing.ReverseX = point.X < start.X; drawing.ReverseY = point.Y < start.Y;
        Ink.Children.Remove(preview!); preview = CreateElement(drawing, assets); Ink.Children.Add(preview); e.Handled = true;
    }
    private void OnDrawEnd(object sender, MouseButtonEventArgs e)
    {
        if (IsDraggingSelection) { FinishSelectionDrag(); e.Handled=true; return; }
        if (regionStart is { } origin) { SetRegion(CanvasRegions.FromDrag(origin,e.GetPosition(Ink),RegionLimit,Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))); FinishRegion(); Ink.ReleaseMouseCapture(); e.Handled = true; return; }
        if (drawing is null) return; FinishShape(); Ink.ReleaseMouseCapture(); e.Handled = true;
    }
    private void FinishShape() { drawing = null; dragStart = null; preview = null; QueueCommit(); }
    internal bool BeginSelectionInteraction(Point position, ModifierKeys modifiers, int clickCount = 1)
    {
        if (IsEditingText) return false;
        FinishSelectionDrag();
        var selectionHit = Ink.HitTestSelection(position);
        if (selectionHit is not (InkCanvasSelectionHitResult.None or InkCanvasSelectionHitResult.Selection)) return false;
        var stroke = Ink.Strokes.HitTest(position,8/Zoom).LastOrDefault();
        var element = stroke is null ? Ink.Children.OfType<FrameworkElement>().LastOrDefault(el => el != preview &&
            new Rect(InkCanvas.GetLeft(el),InkCanvas.GetTop(el),el.Width,el.Height).Contains(position)) : null;
        var additive = modifiers == ModifierKeys.Control || modifiers == ModifierKeys.Shift || modifiers == (ModifierKeys.Control | ModifierKeys.Shift);
        if (stroke is null && element is null) return additive;
        var strokes = new StrokeCollection(Ink.GetSelectedStrokes()); var elements = Ink.GetSelectedElements().ToList();
        var selected = stroke is not null ? strokes.Contains(stroke) : elements.Contains(element!);
        if (additive)
        {
            if (stroke is not null) { if (selected) strokes.Remove(stroke); else strokes.Add(stroke); }
            else { if (selected) elements.Remove(element!); else elements.Add(element!); }
            Ink.Select(strokes,elements); return true;
        }
        if (clickCount == 2 && modifiers == ModifierKeys.None && element?.Tag is TextObject)
        {
            BeginTextEditing(element); return true;
        }
        if (!selected) Ink.Select(stroke is null ? new StrokeCollection() : new StrokeCollection { stroke },
            element is null ? Array.Empty<UIElement>() : new UIElement[] { element });
        movingElements = Ink.GetSelectedElements().OfType<FrameworkElement>().Select(el => (el,new Point(InkCanvas.GetLeft(el),InkCanvas.GetTop(el)))).ToList();
        movingStrokes = Ink.GetSelectedStrokes(); selectionDragStart = position; selectionDragBounds = Ink.GetSelectionBounds(); selectionDragOffset = new Vector();
        return true;
    }
    internal void MoveSelectionDrag(Point position)
    {
        if (movingElements is null || selectionDragBounds.IsEmpty) return;
        var requested = position-selectionDragStart;
        static double Clamp(double offset,double start,double size,double pageSize)
            => Math.Clamp(offset,Math.Min(-start,pageSize-start-size),Math.Max(-start,pageSize-start-size));
        var offset = new Vector(Clamp(requested.X,selectionDragBounds.X,selectionDragBounds.Width,Surface.Width),
            Clamp(requested.Y,selectionDragBounds.Y,selectionDragBounds.Height,Surface.Height));
        var delta = offset-selectionDragOffset;
        if (delta.LengthSquared == 0) return;
        // Apply one bounded translation so mixed selections cannot shear apart at the page edge.
        foreach (var (element,origin) in movingElements)
        {
            InkCanvas.SetLeft(element,origin.X+offset.X); InkCanvas.SetTop(element,origin.Y+offset.Y);
        }
        movingStrokes!.Transform(new Matrix(1,0,0,1,delta.X,delta.Y),false); selectionDragOffset = offset;
    }
    internal void FinishSelectionDrag()
        => EndSelectionDrag(true);
    private void EndSelectionDrag(bool commit)
    {
        if (!IsDraggingSelection) return;
        movingStrokes = null; movingElements = null;
        if (commit && selectionDragOffset.LengthSquared > 0) QueueCommit();
        if (Ink.IsMouseCaptured) Ink.ReleaseMouseCapture();
    }
    private Rect RegionLimit => cropLimit ?? new Rect(0,0,Surface.Width,Surface.Height);
    private void SetRegion(Rect bounds)
    {
        selectedRegion = bounds;
        if (!regionLayer.Children.Contains(regionOutline)) regionLayer.Children.Add(regionOutline);
        regionOutline.Width = bounds.Width; regionOutline.Height = bounds.Height; regionOutline.StrokeThickness = 2/Zoom;
        Canvas.SetLeft(regionOutline,bounds.Left); Canvas.SetTop(regionOutline,bounds.Top);
        RegionChanged?.Invoke(bounds);
    }
    private void FinishRegion()
    {
        regionStart = null;
        if (selectedRegion is not { Width: >= 2, Height: >= 2 }) { selectedRegion = null; regionLayer.Children.Clear(); }
        RegionChanged?.Invoke(selectedRegion);
    }
    public void SelectRegion(Point start,Point end,bool square=false) => SetRegion(CanvasRegions.FromDrag(start,end,RegionLimit,square));
    public void ClearRegion()
    {
        selectedRegion = null; cropImageId = null; cropLimit = null; regionStart = null; regionLayer.Children.Clear(); RegionChanged?.Invoke(null);
    }
    public bool BeginImageCrop()
    {
        CommitTextEditing();
        var elements = Ink.GetSelectedElements().OfType<FrameworkElement>().ToList();
        if (elements.Count != 1 || elements[0].Tag is not ImageObject) return false;
        var element = elements[0]; Tool = EditorTool.Region;
        cropImageId = ((ImageObject)element.Tag).Id;
        cropLimit = new Rect(InkCanvas.GetLeft(element),InkCanvas.GetTop(element),element.Width,element.Height);
        cropLimit = Rect.Intersect(cropLimit.Value,new Rect(0,0,Surface.Width,Surface.Height));
        if (cropLimit.Value.IsEmpty) { ClearRegion(); Tool = EditorTool.Select; return false; }
        RegionChanged?.Invoke(null); return true;
    }
    public bool ApplyImageCrop()
    {
        if (cropImageId is not { } id || selectedRegion is not { Width: >= 2, Height: >= 2 } region) return false;
        ClearRegion(); Tool = EditorTool.Select; ImageCropRequested?.Invoke(id,region); return true;
    }
    public void CancelImageCrop() { ClearRegion(); Tool = EditorTool.Select; }
    public List<CanvasObject> GetSelectedObjects()
    {
        var ids = Ink.GetSelectedElements().OfType<FrameworkElement>().Select(e => ((CanvasObject)e.Tag).Id).ToHashSet();
        foreach (var stroke in Ink.GetSelectedStrokes()) ids.Add(FromStroke(stroke).Id);
        return GetObjects().Where(o => ids.Contains(o.Id)).ToList();
    }
    public void SelectObjects(IEnumerable<Guid> ids)
    {
        var selected = ids.ToHashSet();
        Ink.Select(new StrokeCollection(Ink.Strokes.Where(s => selected.Contains(FromStroke(s).Id))),
            Ink.Children.OfType<FrameworkElement>().Where(e => e.Tag is CanvasObject o && selected.Contains(o.Id)).Cast<UIElement>().ToList());
    }
    public void InsertText(Point point)
    {
        CommitTextEditing();
        var x = Math.Clamp(point.X, 0, Math.Max(0, Surface.Width - 120));
        var y = Math.Clamp(point.Y, 0, Math.Max(0, Surface.Height - TextFontSize*1.6));
        var model = new TextObject { X = x, Y = y, Width = Math.Min(480, Surface.Width-x), Height = TextFontSize*1.6, Color = PenColor, FontSize = TextFontSize };
        var element = CreateElement(model, assets); Ink.Children.Add(element);
        BeginTextEditing(element, true);
    }
    public void EditSelectedText()
    {
        if (Ink.GetSelectedElements().FirstOrDefault(e => e is FrameworkElement { Tag: TextObject }) is FrameworkElement element) BeginTextEditing(element);
    }
    private void BeginTextEditing(FrameworkElement element, bool isNew = false)
    {
        CommitTextEditing();
        textElement = element; textDraft = (TextObject)ElementModel(element); newText = isNew;
        tool = EditorTool.Select; Ink.Select(new StrokeCollection(), Array.Empty<UIElement>());
        element.Visibility = Visibility.Hidden;
        textInput = new TextBox { Text = textDraft.Text, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
            FontFamily = new FontFamily("Yu Gothic UI"), FontSize = textDraft.FontSize, Foreground = Brush(textDraft.Color),
            Background = Brushes.Transparent, BorderThickness = new Thickness(0), Padding = new Thickness(0),
            MinHeight = textDraft.Height, MaxHeight = Math.Max(textDraft.Height, Surface.Height-textDraft.Y),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxLength = 100000 };
        textFrame = new Border { Child = textInput, Width = textDraft.Width, BorderBrush = Brushes.DodgerBlue, BorderThickness = new Thickness(1),
            Background = new SolidColorBrush(Color.FromArgb(240,255,255,255)), Padding = new Thickness(0) };
        Canvas.SetLeft(textFrame,textDraft.X); Canvas.SetTop(textFrame,textDraft.Y); textLayer.Children.Add(textFrame);
        textInput.LostKeyboardFocus += (_, _) => Dispatcher.BeginInvoke(() =>
        {
            if (IsEditingText && !textLayer.IsKeyboardFocusWithin) CommitTextEditing();
        });
        TextFontSize = textDraft.FontSize; UpdateTool(); ToolChanged?.Invoke(tool); TextStyleChanged?.Invoke(TextFontSize);
        textInput.Focus(); textInput.CaretIndex = textInput.Text.Length;
    }
    public void CommitTextEditing() => EndTextEditing(true);
    public void CancelTextEditing() => EndTextEditing(false);
    private void EndTextEditing(bool commit)
    {
        if (textInput is null || textDraft is null || textElement is null || finishingText) return;
        finishingText = true;
        try
        {
            var element = textElement;
            if (commit)
            {
                var draft = ReadTextDraft();
                var index = Ink.Children.IndexOf(element);
                Ink.Children.Remove(element);
                if (!string.IsNullOrWhiteSpace(draft.Text))
                {
                    // Replacing the view must preserve the saved overlap order.
                    element = CreateElement(draft, assets); Ink.Children.Insert(index,element);
                }
            }
            else if (newText) Ink.Children.Remove(element);
            else element.Visibility = Visibility.Visible;
            textLayer.Children.Clear(); textFrame = null; textInput = null; textDraft = null; textElement = null;
            UpdateTool();
            if (commit)
            {
                if (Ink.Children.Contains(element)) Ink.Select(new StrokeCollection(), new[] { element });
                if (!loading && page is not null) ObjectsChanged?.Invoke(GetObjects());
            }
        }
        finally { finishingText = false; }
    }
    private TextObject ReadTextDraft()
    {
        var draft = ModelJson.Clone(textDraft!); draft.Text = textInput!.Text;
        draft.Height = Math.Max(draft.Height, Math.Max(draft.FontSize*1.6, Math.Max(textInput.ActualHeight, textInput.DesiredSize.Height)));
        return draft;
    }
    public void ApplyTextFontSize(double size)
    {
        if (!double.IsFinite(size) || size is < 12 or > 144) return;
        TextFontSize = size;
        if (textInput is not null && textDraft is not null) { textDraft.FontSize = size; textInput.FontSize = size; textInput.MinHeight = size*1.6; }
        else
        {
            foreach (var element in Ink.GetSelectedElements().OfType<TextBlock>())
            {
                var model = (TextObject)ElementModel(element); model.FontSize = size;
                element.FontSize = size; element.Height = Math.Max(element.Height, size*1.6); element.Tag = model;
            }
            QueueCommit();
        }
        TextStyleChanged?.Invoke(size);
    }
    public void ApplyColor(string color)
    {
        var brush = Brush(color); PenColor = color; UpdateTool();
        if (textInput is not null && textDraft is not null) { textDraft.Color = color; textInput.Foreground = brush; }
        else
        {
            foreach (var element in Ink.GetSelectedElements().OfType<FrameworkElement>())
            {
                var model = ElementModel(element);
                if (model is TextObject text && element is TextBlock label) { text.Color = color; label.Foreground = brush; element.Tag = text; }
                else if (model is ShapeObject shape && element is Shape drawingShape) { shape.Color = color; drawingShape.Stroke = brush; element.Tag = shape; }
            }
            foreach (var stroke in Ink.GetSelectedStrokes()) stroke.DrawingAttributes.Color = ((SolidColorBrush)brush).Color;
            QueueCommit();
        }
    }
    public void DuplicateSelection()
    {
        if (IsEditingText) return;
        var selected = Ink.GetSelectedElements().OfType<FrameworkElement>().Select(ElementModel).ToList();
        selected.AddRange(Ink.GetSelectedStrokes().Select(FromStroke));
        var elements = new List<UIElement>(); var strokes = new StrokeCollection();
        foreach (var source in selected)
        {
            var copy = CoordinateTransform.Transform(source, 1, 24, 24);
            if (copy is InkStrokeModel ink) { var stroke = ToStroke(ink); Ink.Strokes.Add(stroke); strokes.Add(stroke); }
            else { var element = CreateElement(copy, assets); Ink.Children.Add(element); elements.Add(element); }
        }
        Ink.Select(strokes, elements); QueueCommit();
    }
    private void OnEditorKeyDown(object sender, KeyEventArgs e)
    {
        if (IsEditingText)
        {
            if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.Z) { textInput!.Undo(); e.Handled = true; return; }
            if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.Y) { textInput!.Redo(); e.Handled = true; return; }
            if (e.Key == Key.Escape || (e.Key == Key.Enter && Keyboard.Modifiers.HasFlag(ModifierKeys.Control))) { CommitTextEditing(); Ink.Focus(); e.Handled = true; }
            return;
        }
        if (HandleCanvasKey(e.Key, Keyboard.Modifiers)) e.Handled = true;
        else if (e.Key == Key.Escape) { ClearRegion(); Ink.Select(new StrokeCollection(), Array.Empty<UIElement>()); Tool = EditorTool.Select; e.Handled = true; }
    }
    internal bool HandleCanvasKey(Key key, ModifierKeys modifiers)
    {
        if (IsEditingText) return false;
        if (modifiers == ModifierKeys.Control)
        {
            if (key == Key.C) CopyRequested?.Invoke();
            else if (key == Key.V) PasteRequested?.Invoke();
            else if (key == Key.A) SelectAllObjects();
            else if (key == Key.D) DuplicateSelection();
            else return false;
            return true;
        }
        if (modifiers == ModifierKeys.None)
        {
            if (key == Key.Escape && IsCroppingImage) { CancelImageCrop(); return true; }
            if (key == Key.Enter && IsCroppingImage) { ApplyImageCrop(); return true; }
            if (key == Key.Delete) { DeleteSelection(); return true; }
            if (key == Key.F2) { EditSelectedText(); return true; }
        }
        if (IsCroppingImage || modifiers is not (ModifierKeys.None or ModifierKeys.Shift)) return false;
        var step = modifiers == ModifierKeys.Shift ? 10 : 1;
        var offset = key switch { Key.Left => new Vector(-step,0), Key.Right => new Vector(step,0),
            Key.Up => new Vector(0,-step), Key.Down => new Vector(0,step), _ => new Vector() };
        if (offset.LengthSquared == 0 || GetSelectedObjects().Count == 0) return false;
        foreach (var element in Ink.GetSelectedElements().OfType<FrameworkElement>())
        {
            InkCanvas.SetLeft(element, InkCanvas.GetLeft(element) + offset.X);
            InkCanvas.SetTop(element, InkCanvas.GetTop(element) + offset.Y);
        }
        Ink.GetSelectedStrokes().Transform(new Matrix(1,0,0,1,offset.X,offset.Y), false);
        QueueCommit(); return true;
    }
    private void SelectAllObjects()
    {
        Tool = EditorTool.Select;
        Ink.Select(new StrokeCollection(Ink.Strokes), Ink.Children.OfType<FrameworkElement>()
            .Where(element => element.Tag is CanvasObject).Cast<UIElement>().ToList());
    }
    private static bool IsInside(DependencyObject? source, DependencyObject ancestor)
    {
        while (source is not null) { if (source == ancestor) return true; source = source is Visual ? VisualTreeHelper.GetParent(source) : LogicalTreeHelper.GetParent(source); }
        return false;
    }
    public static Stroke ToStroke(InkStrokeModel model)
    {
        var points = new StylusPointCollection(model.Points.Select(p => new StylusPoint(p.X, p.Y, p.Pressure)));
        var stroke = new Stroke(points, new DrawingAttributes { Color = (Color)ColorConverter.ConvertFromString(model.Color), Width = model.Thickness, Height = model.Thickness, IsHighlighter = model.IsHighlighter, FitToCurve = true });
        stroke.AddPropertyData(StrokeId, model.Id.ToString()); return stroke;
    }
    public static InkStrokeModel FromStroke(Stroke stroke)
    {
        if (!stroke.ContainsPropertyData(StrokeId)) stroke.AddPropertyData(StrokeId, Guid.NewGuid().ToString());
        var bounds = stroke.GetBounds();
        return new InkStrokeModel { Id = Guid.Parse((string)stroke.GetPropertyData(StrokeId)), X = bounds.X, Y = bounds.Y, Width = bounds.Width, Height = bounds.Height,
            Color = stroke.DrawingAttributes.Color.ToString(), Thickness = stroke.DrawingAttributes.Width, IsHighlighter = stroke.DrawingAttributes.IsHighlighter,
            Points = stroke.StylusPoints.Select(p => new InkPoint(p.X, p.Y, p.PressureFactor)).ToList() };
    }
    private static CanvasObject ElementModel(FrameworkElement element)
    {
        var obj = ModelJson.Clone((CanvasObject)element.Tag);
        obj.X = InkCanvas.GetLeft(element); obj.Y = InkCanvas.GetTop(element);
        if (double.IsNaN(obj.X)) obj.X = Canvas.GetLeft(element);
        if (double.IsNaN(obj.Y)) obj.Y = Canvas.GetTop(element);
        obj.Width = element.Width; obj.Height = element.Height;
        return obj;
    }
    public static BitmapImage Decode(byte[] bytes)
    {
        using var stream = new System.IO.MemoryStream(bytes);
        var image = new BitmapImage(); image.BeginInit(); image.CacheOption = BitmapCacheOption.OnLoad; image.StreamSource = stream;
        image.EndInit(); image.Freeze();
        if ((long)image.PixelWidth * image.PixelHeight > 64000000) throw new InvalidOperationException("画像が大きすぎます（上限6400万画素）。");
        return image;
    }
    private static FrameworkElement CreateElement(CanvasObject obj, IReadOnlyDictionary<string, byte[]> assets)
    {
        FrameworkElement element = obj switch
        {
            ImageObject image => new Image { Source = Decode(assets[image.AssetId]), Stretch = Stretch.Fill },
            TextObject text => new TextBlock { Text = text.Text, Foreground = Brush(text.Color), FontSize = text.FontSize, FontFamily = new FontFamily("Yu Gothic UI"), TextWrapping = TextWrapping.Wrap },
            ShapeObject shape => MakeShape(shape),
            _ => throw new NotSupportedException()
        };
        element.Width = Math.Max(1, obj.Width); element.Height = Math.Max(1, obj.Height); element.Tag = obj;
        InkCanvas.SetLeft(element, obj.X); InkCanvas.SetTop(element, obj.Y); Canvas.SetLeft(element, obj.X); Canvas.SetTop(element, obj.Y);
        return element;
    }
    private static Shape MakeShape(ShapeObject shape)
    {
        Shape result;
        if (shape.Kind == ShapeKind.Rectangle) result = new Rectangle();
        else if (shape.Kind == ShapeKind.Ellipse) result = new Ellipse();
        else
        {
            var start = new Point(shape.ReverseX ? shape.Width : 0, shape.ReverseY ? shape.Height : 0);
            var end = new Point(shape.ReverseX ? 0 : shape.Width, shape.ReverseY ? 0 : shape.Height);
            var geometry = new StreamGeometry();
            using (var ctx = geometry.Open())
            {
                ctx.BeginFigure(start, false, false); ctx.LineTo(end, true, false);
                if (shape.Kind == ShapeKind.Arrow)
                {
                    var vector = start-end; vector.Normalize(); var normal = new Vector(-vector.Y, vector.X); var length = Math.Min(22, (start-end).Length*.4);
                    ctx.BeginFigure(end + vector*length + normal*length*.5, false, false); ctx.LineTo(end, true, false); ctx.LineTo(end + vector*length - normal*length*.5, true, false);
                }
            }
            result = new Path { Data = geometry, Stretch = Stretch.Fill };
        }
        result.Stroke = Brush(shape.Color); result.StrokeThickness = shape.Thickness; result.Fill = Brushes.Transparent;
        return result;
    }
    private static Brush Brush(string color) => new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
    private static Brush BackgroundBrush(BackgroundKind kind)
    {
        if (kind == BackgroundKind.Blank) return Brushes.White;
        var group = new DrawingGroup(); var line = new Pen(new SolidColorBrush(Color.FromRgb(224, 232, 239)), .7);
        group.Children.Add(new GeometryDrawing(Brushes.White, null, new RectangleGeometry(new Rect(0, 0, 28, 28))));
        if (kind == BackgroundKind.Dots) group.Children.Add(new GeometryDrawing(new SolidColorBrush(Color.FromRgb(195, 209, 220)), null, new EllipseGeometry(new Point(14, 14), 1, 1)));
        else
        {
            group.Children.Add(new GeometryDrawing(null, line, new LineGeometry(new Point(0, 28), new Point(28, 28))));
            if (kind == BackgroundKind.Grid) group.Children.Add(new GeometryDrawing(null, line, new LineGeometry(new Point(28, 0), new Point(28, 28))));
        }
        return new DrawingBrush(group) { TileMode = TileMode.Tile, Viewport = new Rect(0,0,28,28), ViewportUnits = BrushMappingMode.Absolute };
    }
    public static BitmapSource Render(NotebookPage page, IReadOnlyDictionary<string, byte[]> assets, double dpi = 144)
    {
        var editor = new NoteEditor(); editor.LoadPage(page, assets);
        editor.Surface.Measure(new Size(page.Width, page.Height)); editor.Surface.Arrange(new Rect(0, 0, page.Width, page.Height)); editor.Surface.UpdateLayout();
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(page.Width*dpi/96), (int)Math.Ceiling(page.Height*dpi/96), dpi, dpi, PixelFormats.Pbgra32);
        bitmap.Render(editor.Surface); bitmap.Freeze(); return bitmap;
    }
    public static byte[] EncodePng(BitmapSource image)
    {
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(image)); using var stream = new System.IO.MemoryStream(); encoder.Save(stream); return stream.ToArray();
    }
    public static BitmapSource RenderAnnotations(NotebookPage page, IReadOnlyDictionary<string, byte[]> assets)
    {
        var annotations = ModelJson.Clone(page);
        annotations.Objects.RemoveAll(o => o is ImageObject { IsBackground: true });
        var editor = new NoteEditor(); editor.LoadPage(annotations, assets); editor.Surface.Background = Brushes.Transparent;
        editor.Surface.Measure(new Size(page.Width, page.Height));
        editor.Surface.Arrange(new Rect(0, 0, page.Width, page.Height)); editor.Surface.UpdateLayout();
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(page.Width), (int)Math.Ceiling(page.Height), 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(editor.Surface); bitmap.Freeze(); return bitmap;
    }
}
