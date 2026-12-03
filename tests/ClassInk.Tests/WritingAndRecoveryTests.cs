using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using ClassInk.App;
using ClassInk.App.Controls;
using ClassInk.App.ViewModels;
using ClassInk.App.Views;
using ClassInk.Core;
using ClassInk.Windows;

namespace ClassInk.Tests;

internal static partial class Program
{
    private static void RunWritingAndRecoveryTests()
    {
        Run("Unicode clipboard text retains Japanese and stops before allocation padding", () =>
        {
            const string text = "集合と命題 📘\r\nA ∩ B";
            var bytes = Encoding.Unicode.GetBytes(text + "\0").Concat(new byte[] { 0, 0xD8, 255 }).ToArray();
            Equal(text, ClipboardService.DecodeText(bytes));
            Throws<InvalidDataException>(() => ClipboardService.DecodeText([65]));
            Throws<DecoderFallbackException>(() => ClipboardService.DecodeText([0, 0xD8]));
            Throws<InvalidDataException>(() => ClipboardService.DecodeText(Encoding.Unicode.GetBytes(new string('a', 100001))));
        });
        Run("pasted plain text stays editable and supports undo redo and save", () =>
        {
            var clipboard = CanvasClipboard.FromText("集合と命題\r\nA ∩ B\r次の行")!;
            var vm = new NotebookViewModel(); var ids = vm.PasteObjects(clipboard);
            var text = vm.CurrentPage!.Objects.OfType<TextObject>().Single(); Equal(1, ids.Length);
            Equal("集合と命題\nA ∩ B\n次の行", text.Text); Equal(32d, text.FontSize); Equal(0, vm.Notebook.Assets.Count);
            var editor = new NoteEditor(); editor.LoadPage(vm.CurrentPage, vm.Notebook.Assets); editor.SelectObjects(ids); editor.EditSelectedText();
            Check(editor.IsEditingText); editor.CancelTextEditing();
            vm.Undo(); Equal(0, vm.CurrentPage.Objects.Count); vm.Redo(); Equal(text.Text, vm.CurrentPage.Objects.OfType<TextObject>().Single().Text);
            var path = Path.Combine(Output, "pasted-text.classink"); Store.SaveAsync(vm.Notebook, path).GetAwaiter().GetResult();
            var restored = Store.LoadAsync(path).GetAwaiter().GetResult(); Equal(text.Text, restored.Pages[0].Objects.OfType<TextObject>().Single().Text);
        });
        Run("text paste skips whitespace, rejects oversized data and retains long text", () =>
        {
            Check(CanvasClipboard.FromText(null) is null && CanvasClipboard.FromText(" \r\n\t") is null);
            Throws<InvalidOperationException>(() => CanvasClipboard.FromText(new string('a', 100001)));
            var longText = string.Concat(Enumerable.Repeat("長い説明の行\n", 300));
            var clipboard = CanvasClipboard.FromText(longText)!;
            Equal(longText, clipboard.Pages[0].Objects.OfType<TextObject>().Single().Text);
            Check(clipboard.Pages[0].Height <= 720); Check(clipboard.Pages[0].Width <= 640);
        });
        Run("autosave includes uncommitted text without ending input or splitting undo", () =>
        {
            var window = RecoveryTestWindow(); var vm = (NotebookViewModel)window.DataContext;
            try
            {
                var editor = (NoteEditor)window.FindName("Editor"); editor.InsertText(new Point(80,80));
                var input = FindAll<TextBox>(editor).Single(); input.Text = "確定前の日本語"; input.CaretIndex = 4;
                var path = RecoveryTestPath("draft"); SaveRecovery(window, path);
                Check(editor.IsEditingText && !vm.IsDirty && !vm.History.CanUndo); Equal(4, input.CaretIndex);
                Equal("確定前の日本語", Store.LoadAsync(path).GetAwaiter().GetResult().Pages[0].Objects.OfType<TextObject>().Single().Text);
                input.AppendText("を続ける"); SaveRecovery(window, path);
                Equal("確定前の日本語を続ける", Store.LoadAsync(path).GetAwaiter().GetResult().Pages[0].Objects.OfType<TextObject>().Single().Text);
                Check(editor.IsEditingText); editor.CommitTextEditing(); vm.Undo(); Equal(0, vm.CurrentPage!.Objects.Count);
                vm.Redo(); Equal("確定前の日本語を続ける", vm.CurrentPage.Objects.OfType<TextObject>().Single().Text);
            }
            finally { window.Close(); DrainDispatcher(); }
        });
        Run("cancelling a recovered draft removes it from the next recovery snapshot", () =>
        {
            var window = RecoveryTestWindow(); var vm = (NotebookViewModel)window.DataContext;
            try
            {
                var editor = (NoteEditor)window.FindName("Editor"); editor.InsertText(new Point(80,80));
                FindAll<TextBox>(editor).Single().Text = "取り消す下書き";
                var path = RecoveryTestPath("cancelled-draft"); SaveRecovery(window, path);
                editor.CancelTextEditing(); SaveRecovery(window, path);
                Equal(0, Store.LoadAsync(path).GetAwaiter().GetResult().Pages[0].Objects.Count);
                Check(!vm.IsDirty && !vm.History.CanUndo);
            }
            finally { window.Close(); DrainDispatcher(); }
        });
        Run("deleting inline text is recovered without deleting the original until commit", () =>
        {
            var window = RecoveryTestWindow(); var vm = (NotebookViewModel)window.DataContext;
            try
            {
                vm.Reset(Sample()); var editor = (NoteEditor)window.FindName("Editor");
                var original = vm.CurrentPage!.Objects.OfType<TextObject>().Single().Text;
                editor.SelectObjects([vm.CurrentPage.Objects.OfType<TextObject>().Single().Id]); editor.EditSelectedText();
                FindAll<TextBox>(editor).Single().Text = "";
                var path = RecoveryTestPath("deleted-text"); SaveRecovery(window, path);
                Check(!Store.LoadAsync(path).GetAwaiter().GetResult().Pages[0].Objects.OfType<TextObject>().Any());
                Equal(original, vm.CurrentPage.Objects.OfType<TextObject>().Single().Text);
                editor.CancelTextEditing(); SaveRecovery(window, path);
                Equal(original, Store.LoadAsync(path).GetAwaiter().GetResult().Pages[0].Objects.OfType<TextObject>().Single().Text);
                Check(!vm.IsDirty);
            }
            finally { window.Close(); DrainDispatcher(); }
        });
        Run("draft snapshots preserve original objects and include text style changes", () =>
        {
            var n = Sample(); var vm = new NotebookViewModel(); vm.Reset(n);
            var editor = new NoteEditor(); editor.LoadPage(vm.CurrentPage!, n.Assets);
            editor.ObjectsChanged += objects => vm.ReplaceObjects(objects); vm.PageChanging += editor.Flush;
            var original = JsonSerializer.Serialize(vm.CurrentPage!.Objects, ModelJson.Options);
            var text = vm.CurrentPage.Objects.OfType<TextObject>().Single(); editor.SelectObjects([text.Id]); editor.EditSelectedText();
            Find<TextBox>(editor.Surface)!.Text = "編集中の文字"; editor.ApplyColor("#2563EB"); editor.ApplyTextFontSize(56);
            var recovered = editor.GetRecoveryObjects().OfType<TextObject>().Single();
            Equal(text.Id, recovered.Id); Equal("編集中の文字", recovered.Text); Equal("#2563EB", recovered.Color); Equal(56d, recovered.FontSize);
            Check(recovered.Height >= text.Height); Check(editor.IsEditingText && !vm.IsDirty);
            Equal(original, JsonSerializer.Serialize(vm.CurrentPage.Objects, ModelJson.Options));
            editor.CommitTextEditing(); vm.Undo(); Equal(original, JsonSerializer.Serialize(vm.CurrentPage.Objects, ModelJson.Options));
        });
        Run("unchanged text and whitespace drafts create no clean-note recovery file", () =>
        {
            var window = RecoveryTestWindow();
            try
            {
                var path = RecoveryTestPath("clean"); SaveRecovery(window, path); Check(!File.Exists(path));
                var editor = (NoteEditor)window.FindName("Editor"); editor.InsertText(new Point(80,80));
                FindAll<TextBox>(editor).Single().Text = " \n "; SaveRecovery(window, path); Check(!File.Exists(path)); editor.CancelTextEditing();
                var vm = (NotebookViewModel)window.DataContext; vm.Reset(Sample());
                editor.SelectObjects([vm.CurrentPage!.Objects.OfType<TextObject>().Single().Id]); editor.EditSelectedText();
                Check(!editor.HasUncommittedChanges); SaveRecovery(window, path); Check(!File.Exists(path));
                editor.CancelTextEditing();
            }
            finally { window.Close(); DrainDispatcher(); }
        });
        Run("failed recovery write leaves inline text editable and permits retry", () =>
        {
            var window = RecoveryTestWindow();
            try
            {
                var editor = (NoteEditor)window.FindName("Editor"); editor.InsertText(new Point(80,80));
                FindAll<TextBox>(editor).Single().Text = "書き込み失敗でも残す";
                SaveRecovery(window, Output); Check(editor.IsEditingText);
                Check(((TextBlock)window.FindName("Status")).Text.Contains("失敗"));
                var path = RecoveryTestPath("retry"); SaveRecovery(window, path);
                Equal("書き込み失敗でも残す", Store.LoadAsync(path).GetAwaiter().GetResult().Pages[0].Objects.OfType<TextObject>().Single().Text);
                Check(editor.IsEditingText);
            }
            finally { window.Close(); DrainDispatcher(); }
        });
        Run("full screen recovery snapshot contains the active text draft", () =>
        {
            var vm = new NotebookViewModel(); vm.Reset(Sample()); var window = Offscreen(new PresentationWindow(vm)); window.Show();
            try
            {
                var editor = window.EditingSurface; editor.InsertText(new Point(300,300)); FindAll<TextBox>(editor).Single().Text = "全画面で入力中";
                Check(editor.HasUncommittedChanges); Check(editor.GetRecoveryObjects().OfType<TextObject>().Any(t => t.Text == "全画面で入力中"));
                Check(!vm.CurrentPage!.Objects.OfType<TextObject>().Any(t => t.Text == "全画面で入力中")); Check(editor.IsEditingText);
                editor.CancelTextEditing();
            }
            finally { window.Close(); }
        });
    }
    private static MainWindow RecoveryTestWindow()
    {
        var window = Offscreen(new MainWindow(() => Task.FromResult(true), () => Task.CompletedTask, (_, error) => throw error));
        window.Show(); return window;
    }
    private static string RecoveryTestPath(string name) => Path.Combine(Output, name + "-" + Guid.NewGuid().ToString("N") + ".classink");
    private static void SaveRecovery(MainWindow window, string path)
    {
        Task? save = null;
        window.Dispatcher.BeginInvoke(() => save = window.AutoSaveAsync(path));
        WaitFor(() => save?.IsCompleted == true); save!.GetAwaiter().GetResult();
    }
}
