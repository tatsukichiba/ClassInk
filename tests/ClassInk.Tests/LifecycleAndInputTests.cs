using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using ClassInk.App;
using ClassInk.App.Controls;
using ClassInk.App.ViewModels;
using ClassInk.App.Views;
using ClassInk.Core;
using ClassInk.Windows;

namespace ClassInk.Tests;

internal static partial class Program
{
    private static void RunLifecycleAndInputTests()
    {
        var app = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var ns = System.Xml.Linq.XNamespace.Get("http://schemas.microsoft.com/winfx/2006/xaml/presentation");
        var source = System.Xml.Linq.XDocument.Load("src/ClassInk.App/App.xaml");
        var resources = new System.Xml.Linq.XElement(ns+"ResourceDictionary",
            new System.Xml.Linq.XAttribute(System.Xml.Linq.XNamespace.Xmlns+"x", "http://schemas.microsoft.com/winfx/2006/xaml"),
            source.Root!.Element(ns+"Application.Resources")!.Elements());
        app.Resources = (ResourceDictionary)System.Windows.Markup.XamlReader.Parse(resources.ToString());

        Run("WPF rejects reentrant Close while Closing (regression trigger)", () =>
        {
            var window = Offscreen(new Window());
            var reentrant = false;
            System.ComponentModel.CancelEventHandler handler = (_, e) =>
            {
                e.Cancel = true;
                try { window.Close(); } catch (InvalidOperationException) { reentrant = true; }
            };
            window.Closing += handler; window.Show(); window.Close();
            Check(reentrant); window.Closing -= handler; window.Close();
        });
        Run("discard unsaved notebook closes without reentrant error", () =>
        {
            var errors = new List<Exception>(); var cleared = 0; var closed = false;
            var window = Offscreen(new MainWindow(() => Task.FromResult(true), () => { cleared++; return Task.CompletedTask; }, (_, error) => errors.Add(error)));
            window.Closed += (_, _) => closed = true; window.Show();
            ((NotebookViewModel)window.DataContext).Rename("保存しない終了の確認");
            window.Close(); DrainDispatcher();
            Check(closed); Equal(1, cleared); Equal(0, errors.Count);
        });
        Run("cancel exit leaves the dirty notebook open", () =>
        {
            var allow = false; var cleared = 0; var closed = false;
            var window = Offscreen(new MainWindow(() => Task.FromResult(allow), () => { cleared++; return Task.CompletedTask; }, (_, error) => throw error));
            window.Closed += (_, _) => closed = true; window.Show();
            var vm = (NotebookViewModel)window.DataContext; vm.Rename("終了をキャンセル");
            window.Close(); DrainDispatcher(); Check(!closed && window.IsVisible && vm.IsDirty); Equal(0, cleared);
            allow = true; window.Close(); DrainDispatcher(); Check(closed); Equal(1, cleared);
        });
        Run("asynchronous exit cleanup is awaited and double close is ignored", () =>
        {
            var gate = new TaskCompletionSource(); var cleared = 0; var closed = false; var errors = new List<Exception>();
            var window = Offscreen(new MainWindow(() => Task.FromResult(true), () => { cleared++; return gate.Task; }, (_, error) => errors.Add(error)));
            window.Closed += (_, _) => closed = true; window.Show();
            window.Dispatcher.BeginInvoke(() => window.Close()); DrainDispatcher();
            window.Close(); Check(!closed); Equal(1, cleared);
            gate.SetResult(); DrainDispatcher();
            Check(closed); Equal(0, errors.Count);
        });
        Run("failed cleanup keeps notebook open and permits retry", () =>
        {
            var fail = true; var closed = false; var errors = new List<Exception>();
            var window = Offscreen(new MainWindow(() => Task.FromResult(true), () => fail ? Task.FromException(new IOException("simulated recovery cleanup failure")) : Task.CompletedTask, (_, error) => errors.Add(error)));
            window.Closed += (_, _) => closed = true; window.Show();
            window.Close(); DrainDispatcher(); Check(!closed && window.IsVisible); Equal(1, errors.Count);
            fail = false; window.Close(); DrainDispatcher(); Check(closed);
        });
        Run("save button persists the current notebook before closing", () =>
        {
            var errors = new List<Exception>(); var closed = false;
            var window = Offscreen(new MainWindow(() => Task.FromResult(true), () => Task.CompletedTask, (_, error) => errors.Add(error)));
            window.Closed += (_, _) => closed = true; window.Show();
            var vm = (NotebookViewModel)window.DataContext;
            var path = Path.Combine(Output, "save-button.classink");
            vm.Reset(Sample(), path); vm.Rename("保存ボタンで保存したノート");
            var button = FindAll<Button>(window).Single(item => item.Content is string text && text == "保存");
            window.Dispatcher.BeginInvoke(() => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)));
            WaitFor(() => !vm.IsDirty || errors.Count > 0);
            Equal(0, errors.Count); Check(!vm.IsDirty);
            var restored = Store.LoadAsync(path).GetAwaiter().GetResult();
            Equal("保存ボタンで保存したノート", restored.Title); Equal(3, restored.Pages.Count);
            Check(restored.Pages[0].Objects.OfType<TextObject>().Single().Text.Contains("ネットワーク"));
            window.Close(); DrainDispatcher(); Check(closed);
        });
        Run("right click selection finds image or text without changing notebook", () =>
        {
            var n = Sample(); var editor = new NoteEditor(); editor.LoadPage(n.Pages[0], n.Assets);
            var before = JsonSerializer.Serialize(editor.GetObjects(), ModelJson.Options);
            editor.SelectAt(new Point(120, 220)); Check(editor.GetSelectedObjects().Single() is ImageObject);
            editor.UpdateContextMenuState(); Check(Menu(editor, "画像をトリミング").IsEnabled); Check(!Menu(editor, "文字を編集").IsEnabled);
            editor.SelectAt(new Point(120, 90)); Check(editor.GetSelectedObjects().Single() is TextObject);
            editor.UpdateContextMenuState(); Check(Menu(editor, "文字を編集").IsEnabled); Check(!Menu(editor, "画像をトリミング").IsEnabled);
            Equal(before, JsonSerializer.Serialize(editor.GetObjects(), ModelJson.Options));
        });
        Run("context copy and paste route to handlers and duplicate is undoable", () =>
        {
            var vm = new NotebookViewModel(); vm.Reset(Sample()); var editor = new NoteEditor(); editor.LoadPage(vm.CurrentPage!, vm.Notebook.Assets);
            editor.ObjectsChanged += objects => vm.ReplaceObjects(objects);
            var copies = 0; var pastes = 0; editor.CopyRequested += () => copies++; editor.PasteRequested += () => pastes++;
            editor.SelectAt(new Point(120, 90)); editor.UpdateContextMenuState();
            Menu(editor, "コピー").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)); Menu(editor, "貼り付け").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Equal(1, copies); Equal(1, pastes);
            Menu(editor, "複製").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)); editor.Flush(); Equal(5, vm.CurrentPage!.Objects.Count);
            vm.Undo(); Equal(4, vm.CurrentPage.Objects.Count);
        });
        Run("keyboard moves mixed selections together and undo restores their positions", () =>
        {
            var vm = new NotebookViewModel(); vm.Reset(Sample()); var page = vm.CurrentPage!;
            var editor = new NoteEditor(); editor.LoadPage(page, vm.Notebook.Assets);
            editor.ObjectsChanged += objects => vm.ReplaceObjects(objects);
            vm.RenderRequested += () => editor.LoadPage(vm.CurrentPage!, vm.Notebook.Assets);
            var before = ModelJson.Clone(page.Objects);
            Check(editor.HandleCanvasKey(Key.A, ModifierKeys.Control)); Equal(4, editor.GetSelectedObjects().Count);
            Check(editor.HandleCanvasKey(Key.Right, ModifierKeys.None));
            Check(editor.HandleCanvasKey(Key.Down, ModifierKeys.Shift)); editor.Flush();
            foreach (var original in before.Where(o => o is not ClassInk.Core.InkStroke))
            {
                var moved = page.Objects.Single(o => o.Id == original.Id);
                Check(Math.Abs(original.X + 1 - moved.X) < .001); Check(Math.Abs(original.Y + 10 - moved.Y) < .001);
            }
            var ink = page.Objects.OfType<ClassInk.Core.InkStroke>().Single();
            var oldInk = before.OfType<ClassInk.Core.InkStroke>().Single();
            var inkBounds = NoteEditor.ToStroke(oldInk).GetBounds();
            Check(Math.Abs(inkBounds.X + 1 - ink.X) < .001); Check(Math.Abs(inkBounds.Y + 10 - ink.Y) < .001);
            Equal(oldInk.Points[1].Pressure, ink.Points[1].Pressure);
            Equal(oldInk.Points[1].X + 1, ink.Points[1].X); Equal(oldInk.Thickness, ink.Thickness);
            var movedJson = JsonSerializer.Serialize(page.Objects, ModelJson.Options);
            vm.Undo(); Equal(JsonSerializer.Serialize(before, ModelJson.Options), JsonSerializer.Serialize(page.Objects, ModelJson.Options));
            vm.Redo(); Equal(movedJson, JsonSerializer.Serialize(page.Objects, ModelJson.Options));
        });
        Run("canvas shortcuts route copy paste while inline text retains its own keys", () =>
        {
            var n = Sample(); var editor = new NoteEditor(); editor.LoadPage(n.Pages[0], n.Assets);
            var copies = 0; var pastes = 0; editor.CopyRequested += () => copies++; editor.PasteRequested += () => pastes++;
            Check(editor.HandleCanvasKey(Key.C, ModifierKeys.Control)); Check(editor.HandleCanvasKey(Key.V, ModifierKeys.Control));
            Equal(1, copies); Equal(1, pastes);
            editor.InsertText(new Point(40,40));
            Check(!editor.HandleCanvasKey(Key.A, ModifierKeys.Control)); Check(!editor.HandleCanvasKey(Key.C, ModifierKeys.Control));
            Check(!editor.HandleCanvasKey(Key.V, ModifierKeys.Control)); Check(!editor.HandleCanvasKey(Key.Right, ModifierKeys.None));
            Check(editor.IsEditingText); Equal(1, copies); Equal(1, pastes); editor.CancelTextEditing();
        });
        Run("screen select all excludes the captured background", () =>
        {
            var n = Sample(); var page = n.Pages[0]; ((ImageObject)page.Objects[0]).IsBackground = true;
            var editor = new NoteEditor { AllowBackgroundSelection = false, Tool = EditorTool.Region }; editor.LoadPage(page, n.Assets);
            editor.HandleCanvasKey(Key.A, ModifierKeys.Control); Equal(3, editor.GetSelectedObjects().Count);
            var background = ModelJson.Clone(page.Objects[0]);
            editor.HandleCanvasKey(Key.Right, ModifierKeys.Shift); editor.Flush();
            Equal(background.X, editor.GetObjects().Single(o => o.Id == background.Id).X);
        });
        Run("full screen crop Escape cancels cropping before exiting", () =>
        {
            var vm = new NotebookViewModel(); vm.Reset(Sample());
            var window = Offscreen(new PresentationWindow(vm)); window.Show();
            var editor = ((Grid)window.Content).Children.OfType<NoteEditor>().Single();
            editor.SelectAt(new Point(120,220)); Check(editor.BeginImageCrop());
            editor.SelectRegion(new Point(100,200), new Point(150,250));
            SendKey(window, Key.Escape); Check(window.IsVisible && !editor.IsCroppingImage);
            Equal(4, vm.CurrentPage!.Objects.Count);
            SendKey(window, Key.Escape); Check(!window.IsVisible);
        });
        Run("full screen selected arrows move objects and unselected arrows change pages", () =>
        {
            var vm = new NotebookViewModel(); vm.Reset(Sample());
            var window = Offscreen(new PresentationWindow(vm)); window.Show();
            var editor = ((Grid)window.Content).Children.OfType<NoteEditor>().Single();
            var first = vm.CurrentPage!; var text = first.Objects.OfType<TextObject>().Single(); var oldX = text.X;
            editor.SelectObjects([text.Id]); SendKey(window, Key.Right); editor.Flush();
            Equal(first.Id, vm.CurrentPage!.Id); Equal(oldX+1, vm.CurrentPage.Objects.OfType<TextObject>().Single().X);
            editor.SelectObjects([]); SendKey(window, Key.Right); Equal(vm.Pages[1].Id, vm.CurrentPage!.Id); window.Close();
        });
        Run("PC controls fold and temporarily hide ink without ending the session", () =>
        {
            var n = Sample(); var paused = Offscreen(new Window()); paused.Show();
            using var session = new DesktopInteractionSession(paused, DisplayService.GetDisplays()[0], NoteEditor.RenderAnnotations(n.Pages[0], n.Assets), null, "書き込みへ戻る  Ctrl+Alt+1");
            var overlay = Offscreen(session.InkOverlay!); overlay.Show(); Offscreen(session.Controls); session.Controls.Show();
            var finished = 0; session.Finished += () => finished++;
            var toggle = FindAll<Button>(session.Controls).Single(b => b.Content is string s && s == "注釈を一時非表示");
            toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Equal(0d, overlay.Opacity); Equal(0, finished);
            toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Equal(1d, overlay.Opacity);
            var fold = FindAll<Button>(session.Controls).Single(b => b.Content is string s && s == "小さく");
            fold.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Equal(300d, session.Controls.Width); Check(!toggle.IsVisible);
            Check(FindAll<Button>(session.Controls).Any(b => b.IsVisible && b.Content is string s && s == "書き込みへ戻る"));
            fold.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Equal(500d, session.Controls.Width); Check(toggle.IsVisible); Equal(0, finished);
            paused.Close(); Equal(1, finished);
        });
        Run("desktop ink contains annotations with a transparent background", () =>
        {
            var n = Sample(); var bitmap = NoteEditor.RenderAnnotations(n.Pages[0], n.Assets);
            var stride = bitmap.PixelWidth * 4; var pixels = new byte[stride * bitmap.PixelHeight]; bitmap.CopyPixels(pixels, stride, 0);
            Equal((byte)0, pixels[3]);
            Check(pixels.Where((_, index) => index % 4 == 3).Any(alpha => alpha > 0));
        });
        Run("live annotation overlay passes mouse input and cannot activate", () =>
        {
            var n = Sample(); var paused = Offscreen(new Window());
            using var session = new DesktopInteractionSession(paused, DisplayService.GetDisplays()[0], NoteEditor.RenderAnnotations(n.Pages[0], n.Assets), null, "戻る");
            var overlay = session.InkOverlay!; Offscreen(overlay); overlay.Show();
            Check(overlay.AllowsTransparency && !overlay.ShowActivated && !overlay.Focusable);
            Check(DisplayService.HasInputPassthrough(overlay)); paused.Close();
        });
        Run("closing the source disposes desktop controls exactly once", () =>
        {
            var paused = Offscreen(new Window()); paused.Show();
            using var session = new DesktopInteractionSession(paused, DisplayService.GetDisplays()[0], null, null, "戻る");
            var finished = 0; session.Finished += () => finished++;
            paused.Close(); session.Dispose(); Equal(1, finished);
        });
        Run("disposing desktop mode during refresh cannot reopen a closed window", () =>
        {
            var paused = Offscreen(new Window()); paused.Show();
            var gate = new TaskCompletionSource(); var refreshing = false;
            using var session = new DesktopInteractionSession(paused, DisplayService.GetDisplays()[0], null,
                _ => { refreshing = true; return gate.Task; }, "戻る");
            Task? resume = null;
            paused.Dispatcher.BeginInvoke(() => resume = session.ResumeAsync());
            WaitFor(() => refreshing);
            paused.Close(); gate.SetResult(); WaitFor(() => resume!.IsCompleted);
            Check(resume!.IsCompletedSuccessfully); Check(!paused.IsVisible);
        });
        Run("screen refresh keeps annotations and uses updated capture", () =>
        {
            var n = Sample(); var window = new ScreenAnnotationWindow(NoteEditor.Decode(n.Assets["sample.png"]));
            try
            {
                var editor = ((Grid)window.Content).Children.OfType<NoteEditor>().Single();
                var page = new NotebookPage { Width = 640, Height = 360, Background = BackgroundKind.Blank,
                    Objects = [new ImageObject { AssetId="screen.png", Width=640, Height=360, IsBackground=true }, new TextObject { X=100,Y=100,Width=200,Height=80,Text="残す注釈" }] };
                editor.LoadPage(page, new Dictionary<string, byte[]> { ["screen.png"] = n.Assets["sample.png"] });
                editor.Flush();
                window.UpdateCapture(NoteEditor.Render(n.Pages[1], n.Assets, 96));
                var objects = editor.GetObjects(); Check(objects.OfType<TextObject>().Any(t => t.Text=="残す注釈"));
                Equal(1280d, objects.OfType<ImageObject>().Single(o=>o.IsBackground).Width);
            }
            finally { window.Close(); }
        });
    }
    private static T Offscreen<T>(T window) where T : Window
    {
        window.WindowStartupLocation = WindowStartupLocation.Manual; window.Left = -20000; window.Top = -20000;
        window.ShowActivated = false; window.ShowInTaskbar = false; return window;
    }
    private static void DrainDispatcher()
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => frame.Continue = false));
        Dispatcher.PushFrame(frame);
    }
    private static MenuItem Menu(NoteEditor editor, string header) => editor.Ink.ContextMenu.Items.OfType<MenuItem>().Single(item => (string)item.Header == header);
    private static void SendKey(Window window, Key key, ModifierKeys modifiers = ModifierKeys.None)
    {
        using var state = new TestKeyboardState(modifiers);
        window.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,
            PresentationSource.FromVisual(window)!, 0, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
    }
    private static IEnumerable<T> FindAll<T>(DependencyObject parent) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T match) yield return match;
            foreach (var descendant in FindAll<T>(child)) yield return descendant;
        }
    }
    private static void WaitFor(Func<bool> complete)
    {
        var frame = new DispatcherFrame(); var started = DateTime.UtcNow;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(10) };
        timer.Tick += (_, _) => { if (complete() || DateTime.UtcNow - started > TimeSpan.FromSeconds(5)) frame.Continue = false; };
        timer.Start();
        try { Dispatcher.PushFrame(frame); }
        finally { timer.Stop(); }
        Check(complete());
    }
}
