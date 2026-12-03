using System.Windows;
using System.Windows.Media.Imaging;
using System.IO;
using ClassInk.App;
using ClassInk.App.Controls;
using ClassInk.App.ViewModels;
using ClassInk.Core;
using ClassInk.Windows;

namespace ClassInk.Tests;

internal static partial class Program
{
    private static void RunModeSwitchTests()
    {
        Run("notebook hotkey exits full screen and keeps uncommitted text", () =>
        {
            var f = FullScreenSaveFixture(_ => RecoveryTestPath("return-note"));
            try
            {
                AddFullScreenText(f.Full,"ノートへ戻っても残す文字");
                f.Main.HandleHotkeyAsync(2,false).GetAwaiter().GetResult();
                Check(!f.Full.IsVisible && f.Main.IsVisible);
                Check(f.Vm.CurrentPage!.Objects.OfType<TextObject>().Any(t => t.Text == "ノートへ戻っても残す文字"));
                Check(((NoteEditor)f.Main.FindName("Editor")).GetObjects().OfType<TextObject>().Any(t => t.Text == "ノートへ戻っても残す文字"));
                Check(f.Vm.IsDirty); Equal(0,f.Errors.Count);
            }
            finally { CloseSaveFixture(f.Main,f.Full); }
        });
        Run("returning from desktop mode closes its panel and annotation layer once", () =>
        {
            var f = FullScreenSaveFixture(_ => RecoveryTestPath("return-desktop"));
            var ink = NoteEditor.RenderAnnotations(f.Vm.CurrentPage!,f.Vm.Notebook.Assets);
            using var session = f.Main.CreateDesktopInteraction(f.Full,DisplayService.GetDisplays()[0],ink,null,"戻る")!;
            var controlsClosed = 0; var inkClosed = 0; var finished = 0;
            session.Controls.Closed += (_,_) => controlsClosed++; session.InkOverlay!.Closed += (_,_) => inkClosed++;
            session.Finished += () => finished++;
            try
            {
                Offscreen(session.Controls); session.Controls.Show(); Offscreen(session.InkOverlay); session.InkOverlay.Show(); f.Full.Hide();
                f.Main.HandleHotkeyAsync(2,false).GetAwaiter().GetResult();
                Check(!session.Controls.IsVisible && !session.InkOverlay.IsVisible);
                Equal(1,controlsClosed); Equal(1,inkClosed); Equal(1,finished); Check(f.Main.IsVisible);
                Check(f.Main.ReturnToNotebook(false)); Equal(1,finished);
            }
            finally { session.Dispose(); CloseSaveFixture(f.Main,f.Full); }
        });
        Run("return to notebook waits until full screen saving is complete", () =>
        {
            var gate = new TaskCompletionSource(); var started = new TaskCompletionSource(); Task? save = null;
            var f = FullScreenSaveFixture(_ => RecoveryTestPath("return-saving"),async (notebook,path) =>
            {
                started.TrySetResult(); await gate.Task; await Store.SaveAsync(notebook,path);
            });
            try
            {
                AddFullScreenText(f.Full,"切り替え中も保存する文字"); f.Main.Hide();
                f.Full.Dispatcher.BeginInvoke(() => save = f.Full.RequestSaveAsync()); WaitFor(() => started.Task.IsCompleted);
                f.Main.HandleHotkeyAsync(2,false).GetAwaiter().GetResult();
                Check(f.Full.IsVisible && f.Full.IsSaving && !f.Main.IsVisible);
                gate.SetResult(); WaitFor(() => save!.IsCompleted); save!.GetAwaiter().GetResult();
                f.Main.HandleHotkeyAsync(2,false).GetAwaiter().GetResult();
                Check(!f.Full.IsVisible && f.Main.IsVisible); Equal(0,f.Errors.Count);
                Check(f.Vm.CurrentPage!.Objects.OfType<TextObject>().Any(t => t.Text == "切り替え中も保存する文字"));
            }
            finally
            {
                gate.TrySetResult(); if (save is not null) WaitFor(() => save.IsCompleted);
                CloseSaveFixture(f.Main,f.Full);
            }
        });
        Run("return to notebook discards a capture that finishes later", () =>
        {
            var image = CaptureTestImage(); var gate = new TaskCompletionSource<BitmapSource>(); var started = new TaskCompletionSource();
            Task? capture = null; var errors = new List<Exception>();
            var main = Offscreen(new MainWindow(() => Task.FromResult(true),() => Task.CompletedTask,(_,error) => errors.Add(error),
                captureScreen: _ => { started.TrySetResult(); return gate.Task; })); main.Show();
            try
            {
                var vm = (NotebookViewModel)main.DataContext; var pages = vm.Pages.Count;
                var editor = (NoteEditor)main.FindName("Editor"); editor.InsertText(new Point(80,80));
                Find<System.Windows.Controls.TextBox>(editor.Surface)!.Text = "取得を取り消してもノートは保持";
                main.Dispatcher.BeginInvoke(() => capture = main.BeginCaptureAsync(true,false)); WaitFor(() => started.Task.IsCompleted);
                var revision = vm.Revision;
                main.HandleHotkeyAsync(2,false).GetAwaiter().GetResult(); Check(main.IsVisible);
                gate.SetResult(image); WaitFor(() => capture!.IsCompleted); capture!.GetAwaiter().GetResult();
                Equal(pages,vm.Pages.Count); Equal(revision,vm.Revision); Check(vm.IsDirty); Equal(0,errors.Count);
                Check(vm.CurrentPage!.Objects.OfType<TextObject>().Any(t => t.Text == "取得を取り消してもノートは保持"));
            }
            finally
            {
                gate.TrySetResult(image); if (capture is not null) WaitFor(() => capture.IsCompleted);
                main.Close(); DrainDispatcher();
            }
        });
        Run("a cancelled capture cannot block or clear the next capture request", () =>
        {
            var image = CaptureTestImage(); var firstGate = new TaskCompletionSource<BitmapSource>(); var nextGate = new TaskCompletionSource<BitmapSource>();
            var started = 0; Task? first = null; Task? next = null;
            var main = Offscreen(new MainWindow(() => Task.FromResult(true),() => Task.CompletedTask,(_,error) => throw error,
                captureScreen: _ => ++started == 1 ? firstGate.Task : nextGate.Task)); main.Show();
            try
            {
                main.Dispatcher.BeginInvoke(() => first = main.BeginCaptureAsync(true,false)); WaitFor(() => started == 1);
                main.ReturnToNotebook(false);
                main.Dispatcher.BeginInvoke(() => next = main.BeginCaptureAsync(true,false)); WaitFor(() => started == 2 || next?.IsCompleted == true);
                Equal(2,started);
                firstGate.SetResult(image); WaitFor(() => first!.IsCompleted);
                Task? duplicate = null; main.Dispatcher.BeginInvoke(() => duplicate = main.BeginCaptureAsync(true,false)); WaitFor(() => duplicate?.IsCompleted == true);
                Equal(2,started);
                nextGate.SetResult(image); WaitFor(() => next!.IsCompleted);
                Equal(2,((NotebookViewModel)main.DataContext).Pages.Count);
            }
            finally
            {
                firstGate.TrySetResult(image); nextGate.TrySetResult(image);
                if (first is not null) WaitFor(() => first.IsCompleted); if (next is not null) WaitFor(() => next.IsCompleted);
                main.Close(); DrainDispatcher();
            }
        });
        Run("a late cancelled capture failure cannot disturb a new full screen session", () =>
        {
            var gate = new TaskCompletionSource<BitmapSource>(); var started = new TaskCompletionSource(); var errors = new List<Exception>();
            Task? capture = null; ClassInk.App.Views.PresentationWindow? full = null;
            var main = Offscreen(new MainWindow(() => Task.FromResult(true),() => Task.CompletedTask,(_,error) => errors.Add(error),
                captureScreen: _ => { started.TrySetResult(); return gate.Task; })); main.Show();
            try
            {
                main.Dispatcher.BeginInvoke(() => capture = main.BeginCaptureAsync(true,false)); WaitFor(() => started.Task.IsCompleted);
                main.ReturnToNotebook(false); full = Offscreen(main.CreatePresentationWindow(DisplayService.GetDisplays()[0])); full.Show(); main.Hide();
                gate.SetException(new IOException("simulated failure from an obsolete capture")); WaitFor(() => capture!.IsCompleted);
                Check(capture!.IsCompletedSuccessfully); Equal(0,errors.Count);
                Check(full.IsVisible && !main.IsVisible); Equal(1,((NotebookViewModel)main.DataContext).Pages.Count);
            }
            finally
            {
                gate.TrySetResult(CaptureTestImage()); if (capture is not null) WaitFor(() => capture.IsCompleted);
                full?.Close(); main.Close(); DrainDispatcher();
            }
        });
        Run("return to notebook while desktop refresh is pending prevents reopening full screen", () =>
        {
            var gate = new TaskCompletionSource(); var started = new TaskCompletionSource(); Task? resume = null;
            var f = FullScreenSaveFixture(_ => RecoveryTestPath("return-refresh"));
            using var session = f.Main.CreateDesktopInteraction(f.Full,DisplayService.GetDisplays()[0],null,
                _ => { started.TrySetResult(); return gate.Task; },"戻る")!;
            var finished = 0; session.Finished += () => finished++;
            try
            {
                Offscreen(session.Controls); session.Controls.Show(); f.Full.Hide();
                f.Full.Dispatcher.BeginInvoke(() => resume = session.ResumeAsync()); WaitFor(() => started.Task.IsCompleted);
                f.Main.HandleHotkeyAsync(2,false).GetAwaiter().GetResult();
                Check(!f.Full.IsVisible && !session.Controls.IsVisible && f.Main.IsVisible); Equal(1,finished);
                gate.SetResult(); WaitFor(() => resume!.IsCompleted); Check(resume!.IsCompletedSuccessfully);
                Check(!f.Full.IsVisible && f.Main.IsVisible); Equal(1,finished); Equal(0,f.Errors.Count);
            }
            finally
            {
                session.Dispose(); gate.TrySetResult(); if (resume is not null) WaitFor(() => resume.IsCompleted);
                CloseSaveFixture(f.Main,f.Full);
            }
        });
    }
    private static BitmapSource CaptureTestImage()
    {
        var notebook = Sample(); return NoteEditor.Decode(notebook.Assets["sample.png"]);
    }
}
