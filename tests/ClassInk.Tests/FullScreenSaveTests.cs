using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using ClassInk.App;
using ClassInk.App.ViewModels;
using ClassInk.App.Views;
using ClassInk.Core;
using ClassInk.Windows;

namespace ClassInk.Tests;

internal static partial class Program
{
    private static void RunFullScreenSaveTests()
    {
        Run("full screen save button writes active text with the correct dialog owner", () =>
        {
            var path = RecoveryTestPath("full-screen-save"); Window? owner = null;
            var f = FullScreenSaveFixture(window => { owner = window; return path; });
            try
            {
                AddFullScreenText(f.Full, "全画面の保存ボタンで保存");
                var button = FindAll<Button>(f.Full).Single(b => b.Content is string s && s == "保存 Ctrl+S");
                Check(button.IsEnabled);
                f.Full.Dispatcher.BeginInvoke(() => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)));
                WaitFor(() => File.Exists(path) && !f.Full.IsSaving || f.Errors.Count > 0);
                Equal(0, f.Errors.Count); Check(owner == f.Full && f.Full.IsVisible && !f.Vm.IsDirty);
                Equal(path, f.Vm.FilePath); Check(!f.Full.EditingSurface.IsEditingText);
                var restored = Store.LoadAsync(path).GetAwaiter().GetResult(); Equal(3, restored.Pages.Count); Equal(1, restored.Assets.Count);
                Check(restored.Pages[0].Objects.OfType<TextObject>().Any(t => t.Text == "全画面の保存ボタンで保存"));
                Check(FullScreenMessage(f.Full).StartsWith("保存しました"));
            }
            finally { CloseSaveFixture(f.Main, f.Full); }
        });
        Run("full screen Ctrl S saves while text is still being edited", () =>
        {
            var path = RecoveryTestPath("full-screen-shortcut"); var f = FullScreenSaveFixture(_ => path);
            try
            {
                AddFullScreenText(f.Full, "Ctrl+Sで未確定の文字を保存"); Check(f.Full.EditingSurface.IsEditingText);
                f.Full.Dispatcher.BeginInvoke(() => Check(f.Full.HandleSaveShortcut(Key.S, ModifierKeys.Control)));
                WaitFor(() => File.Exists(path) && !f.Full.IsSaving || f.Errors.Count > 0);
                Equal(0, f.Errors.Count);
                Check(Store.LoadAsync(path).GetAwaiter().GetResult().Pages[0].Objects.OfType<TextObject>().Any(t => t.Text == "Ctrl+Sで未確定の文字を保存"));
                Check(f.Full.IsVisible && !f.Vm.IsDirty);
            }
            finally { CloseSaveFixture(f.Main, f.Full); }
        });
        Run("cancelling full screen save keeps edited content and allows retry", () =>
        {
            var path = RecoveryTestPath("full-screen-cancel"); var cancel = true;
            var f = FullScreenSaveFixture(_ => cancel ? null : path);
            try
            {
                AddFullScreenText(f.Full, "保存先選択を取り消しても残る文字"); RequestFullScreenSave(f.Full);
                Check(!File.Exists(path)); Check(f.Vm.IsDirty && f.Vm.FilePath is null && f.Full.IsVisible);
                Check(f.Vm.CurrentPage!.Objects.OfType<TextObject>().Any(t => t.Text == "保存先選択を取り消しても残る文字"));
                Check(FullScreenMessage(f.Full).Contains("取り消しました")); Equal(0, f.Errors.Count);
                cancel = false; RequestFullScreenSave(f.Full); Check(File.Exists(path) && !f.Vm.IsDirty);
            }
            finally { CloseSaveFixture(f.Main, f.Full); }
        });
        Run("failed full screen save retains edits and permits another save", () =>
        {
            var path = RecoveryTestPath("full-screen-retry"); var fail = true;
            var f = FullScreenSaveFixture(_ => path, (snapshot, target) => fail
                ? Task.FromException(new IOException("simulated full screen save failure")) : Store.SaveAsync(snapshot, target));
            try
            {
                AddFullScreenText(f.Full, "失敗しても消えない文字"); RequestFullScreenSave(f.Full);
                Equal(1, f.Errors.Count); Check(f.Vm.IsDirty && f.Full.IsVisible && !File.Exists(path));
                Check(FullScreenMessage(f.Full).Contains("保存できませんでした"));
                fail = false; RequestFullScreenSave(f.Full); Check(File.Exists(path) && !f.Vm.IsDirty);
                Check(Store.LoadAsync(path).GetAwaiter().GetResult().Pages[0].Objects.OfType<TextObject>().Any(t => t.Text == "失敗しても消えない文字"));
            }
            finally { CloseSaveFixture(f.Main, f.Full); }
        });
        Run("saving prevents duplicate requests, closing and desktop switching until completion", () =>
        {
            var gate = new TaskCompletionSource(); var started = new TaskCompletionSource(); var writes = 0; Task? save = null;
            var f = FullScreenSaveFixture(_ => RecoveryTestPath("full-screen-pending"), async (snapshot, path) =>
            {
                Interlocked.Increment(ref writes); started.TrySetResult(); await gate.Task; await Store.SaveAsync(snapshot,path);
            });
            try
            {
                f.Full.Dispatcher.BeginInvoke(() => save = f.Full.RequestSaveAsync()); WaitFor(() => started.Task.IsCompleted);
                Check(f.Full.IsSaving); Check(!FindAll<Button>(f.Full).Single(b => b.Content is string s && s == "保存 Ctrl+S").IsEnabled);
                RequestFullScreenSave(f.Full); Equal(1, writes);
                f.Full.Close(); Check(f.Full.IsVisible && f.Full.IsSaving);
                var pcButton = FindAll<Button>(f.Full).Single(b => b.Content is string s && s == "PCを操作 F4");
                pcButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Check(f.Full.IsVisible && f.Full.IsSaving);
                Check(FullScreenMessage(f.Full).Contains("完了してからPC操作"));
                gate.SetResult(); WaitFor(() => save!.IsCompleted); save!.GetAwaiter().GetResult();
                Equal(1, writes); Equal(0, f.Errors.Count); Check(!f.Full.IsSaving && f.Full.IsVisible);
            }
            finally
            {
                gate.TrySetResult(); if (save is not null) WaitFor(() => save.IsCompleted);
                CloseSaveFixture(f.Main, f.Full);
            }
        });
        Run("uncommitted edits made during saving are reported and saved on the next request", () =>
        {
            var gate = new TaskCompletionSource(); var started = new TaskCompletionSource(); Task? save = null;
            var path = RecoveryTestPath("full-screen-late-draft");
            var f = FullScreenSaveFixture(_ => path, async (snapshot, target) =>
            {
                started.TrySetResult(); await gate.Task; await Store.SaveAsync(snapshot,target);
            });
            try
            {
                AddFullScreenText(f.Full, "最初に保存する文字");
                f.Full.Dispatcher.BeginInvoke(() => save = f.Full.RequestSaveAsync()); WaitFor(() => started.Task.IsCompleted);
                AddFullScreenText(f.Full, "保存中に入力した追加の文字"); gate.SetResult();
                WaitFor(() => save!.IsCompleted); save!.GetAwaiter().GetResult();
                var restored = Store.LoadAsync(path).GetAwaiter().GetResult();
                Check(restored.Pages[0].Objects.OfType<TextObject>().Any(t => t.Text == "最初に保存する文字"));
                Check(!restored.Pages[0].Objects.OfType<TextObject>().Any(t => t.Text == "保存中に入力した追加の文字"));
                Check(f.Full.EditingSurface.IsEditingText && FullScreenMessage(f.Full).Contains("追加編集は未保存"));
                RequestFullScreenSave(f.Full); Equal(0, f.Errors.Count);
                Check(Store.LoadAsync(path).GetAwaiter().GetResult().Pages[0].Objects.OfType<TextObject>().Any(t => t.Text == "保存中に入力した追加の文字"));
                Check(!f.Vm.IsDirty && !f.Full.EditingSurface.IsEditingText);
            }
            finally
            {
                gate.TrySetResult(); if (save is not null) WaitFor(() => save.IsCompleted);
                CloseSaveFixture(f.Main, f.Full);
            }
        });
        Run("context save reuses the existing path and keeps saving the active notebook", () =>
        {
            var path = RecoveryTestPath("full-screen-context"); var choices = 0;
            var f = FullScreenSaveFixture(_ => { choices++; return path; });
            try
            {
                var item = f.Full.EditingSurface.Ink.ContextMenu.Items.OfType<MenuItem>().Single(i => i.Header is string s && s == "保存 Ctrl+S");
                AddFullScreenText(f.Full, "右クリックから保存");
                f.Full.Dispatcher.BeginInvoke(() => item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)));
                WaitFor(() => File.Exists(path) && !f.Full.IsSaving || f.Errors.Count > 0);
                Equal(0, f.Errors.Count); Equal(1, choices);
                AddFullScreenText(f.Full, "保存先を再利用した文字"); RequestFullScreenSave(f.Full);
                Equal(1, choices); Check(!f.Vm.IsDirty);
                Check(Store.LoadAsync(path).GetAwaiter().GetResult().Pages[0].Objects.OfType<TextObject>().Any(t => t.Text == "保存先を再利用した文字"));
            }
            finally { CloseSaveFixture(f.Main, f.Full); }
        });
        Run("main window save also uses the active full screen editor", () =>
        {
            var path = RecoveryTestPath("main-with-full-screen"); Window? owner = null;
            var f = FullScreenSaveFixture(window => { owner = window; return path; });
            try
            {
                AddFullScreenText(f.Full, "通常画面から保存しても全画面の内容を保持");
                var button = FindAll<Button>(f.Main).Single(b => b.Content is string s && s == "保存");
                f.Main.Dispatcher.BeginInvoke(() => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)));
                WaitFor(() => File.Exists(path) && !f.Vm.IsDirty || f.Errors.Count > 0);
                Equal(0, f.Errors.Count); Check(owner == f.Full);
                Check(Store.LoadAsync(path).GetAwaiter().GetResult().Pages[0].Objects.OfType<TextObject>().Any(t => t.Text == "通常画面から保存しても全画面の内容を保持"));
                Check(FullScreenMessage(f.Full).StartsWith("保存しました"));
            }
            finally { CloseSaveFixture(f.Main, f.Full); }
        });
    }
    private static (MainWindow Main, PresentationWindow Full, NotebookViewModel Vm, List<Exception> Errors) FullScreenSaveFixture(
        Func<Window,string?> choosePath, Func<Notebook,string,Task>? writer = null)
    {
        var errors = new List<Exception>();
        var main = Offscreen(new MainWindow(() => Task.FromResult(true), () => Task.CompletedTask,
            (_,error) => errors.Add(error), chooseSavePath: choosePath, saveNotebook: writer));
        main.Show(); var vm = (NotebookViewModel)main.DataContext; vm.Reset(Sample());
        var full = Offscreen(main.CreatePresentationWindow(DisplayService.GetDisplays()[0])); full.Show();
        return (main,full,vm,errors);
    }
    private static void AddFullScreenText(PresentationWindow window, string text)
    {
        window.EditingSurface.InsertText(new Point(160,160)); Find<TextBox>(window.EditingSurface.Surface)!.Text = text;
    }
    private static void RequestFullScreenSave(PresentationWindow window)
    {
        Task? save = null; window.Dispatcher.BeginInvoke(() => save = window.RequestSaveAsync());
        WaitFor(() => save?.IsCompleted == true); save!.GetAwaiter().GetResult();
    }
    private static string FullScreenMessage(PresentationWindow window)
    {
        var notice = ((Grid)window.Content).Children.OfType<Border>().Single(b => b.Child is TextBlock);
        return ((TextBlock)notice.Child).Text;
    }
    private static void CloseSaveFixture(MainWindow main, PresentationWindow full)
    {
        full.Close(); main.Close(); DrainDispatcher();
    }
}
