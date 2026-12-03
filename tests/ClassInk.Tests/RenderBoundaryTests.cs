using System.IO;
using System.Windows;
using System.Windows.Controls;
using ClassInk.App.Controls;
using ClassInk.App.ViewModels;
using ClassInk.Core;

namespace ClassInk.Tests;

internal static partial class Program
{
    private const string BoundaryText = "再描画の前に確定する日本語の文字";
    private static void RunRenderBoundaryTests()
    {
        RenderBoundaryCase("page format change preserves uncommitted text", vm =>
            vm.SetPageFormat(vm.CurrentPage!.Width, vm.CurrentPage.Height, BackgroundKind.Blank));
        RenderBoundaryCase("image insertion preserves uncommitted text", vm =>
            vm.AddImage(vm.Notebook.Assets["sample.png"],640,360));
        RenderBoundaryCase("object paste preserves uncommitted text", vm =>
            vm.PasteObjects(CanvasClipboard.FromText("貼り付ける文章")!));
        RenderBoundaryCase("new capture page preserves text on the original page", vm =>
            vm.ImportCapture(vm.Notebook.Assets["sample.png"],640,360,[],true,false));
        RenderBoundaryCase("image crop preserves uncommitted text", vm =>
            vm.CropImage(vm.CurrentPage!.Objects.OfType<ImageObject>().Single().Id,
                vm.Notebook.Assets["sample.png"],100,200,300,180));
        Run("main background picker preserves the active full screen text draft", () =>
        {
            var f = FullScreenSaveFixture(_ => RecoveryTestPath("format-boundary"));
            try
            {
                AddFullScreenText(f.Full,BoundaryText);
                ((ComboBox)f.Main.FindName("BackgroundPicker")).SelectedIndex = (int)BackgroundKind.Blank;
                Check(f.Vm.CurrentPage!.Objects.OfType<TextObject>().Any(t => t.Text == BoundaryText));
                Check(!f.Full.EditingSurface.IsEditingText); Equal(BackgroundKind.Blank,f.Vm.CurrentPage.Background);
                f.Vm.Undo(); Equal(BackgroundKind.Grid,f.Vm.CurrentPage.Background);
                Check(f.Vm.CurrentPage.Objects.OfType<TextObject>().Any(t => t.Text == BoundaryText));
                f.Vm.Undo(); Check(!f.Vm.CurrentPage.Objects.OfType<TextObject>().Any(t => t.Text == BoundaryText));
            }
            finally { CloseSaveFixture(f.Main,f.Full); }
        });
        Run("unchanged page format leaves inline input active", () =>
        {
            var vm = new NotebookViewModel(); var editor = new NoteEditor(); editor.LoadPage(vm.CurrentPage!,vm.Notebook.Assets);
            editor.ObjectsChanged += objects => vm.ReplaceObjects(objects); vm.PageChanging += editor.Flush;
            editor.InsertText(new Point(80,80)); Find<TextBox>(editor.Surface)!.Text = BoundaryText;
            var page = vm.CurrentPage!; vm.SetPageFormat(page.Width,page.Height,page.Background);
            Check(editor.IsEditingText && !vm.IsDirty); Check(!page.Objects.OfType<TextObject>().Any());
            editor.CancelTextEditing();
        });
        Run("PDF export preserves the active full screen text and does not mark the notebook saved", () =>
        {
            var f = FullScreenSaveFixture(_ => RecoveryTestPath("pdf-boundary"));
            try
            {
                AddFullScreenText(f.Full,BoundaryText);
                var path = Path.ChangeExtension(RecoveryTestPath("full-screen-pdf"),".pdf");
                Task<bool>? export = null; f.Main.Dispatcher.BeginInvoke(() => export = f.Main.ExportPdfAsync(path));
                WaitFor(() => export?.IsCompleted == true); Check(export!.GetAwaiter().GetResult()); Equal(0,f.Errors.Count);
                Check(f.Vm.CurrentPage!.Objects.OfType<TextObject>().Any(t => t.Text == BoundaryText));
                Check(f.Full.EditingSurface.GetObjects().OfType<TextObject>().Any(t => t.Text == BoundaryText));
                Check(f.Vm.IsDirty && f.Vm.FilePath is null && f.Full.IsVisible);
                Check(File.ReadAllText(path).StartsWith("%PDF-"));
            }
            finally { CloseSaveFixture(f.Main,f.Full); }
        });
    }
    private static void RenderBoundaryCase(string name, Action<NotebookViewModel> change)
    {
        Run(name, () =>
        {
            var vm = new NotebookViewModel(); vm.Reset(Sample()); var originalPage = vm.CurrentPage!;
            var editor = new NoteEditor { Tool = EditorTool.Select }; editor.LoadPage(originalPage,vm.Notebook.Assets);
            editor.ObjectsChanged += objects => vm.ReplaceObjects(objects);
            vm.PageChanging += editor.Flush;
            vm.RenderRequested += () => editor.LoadPage(vm.CurrentPage!,vm.Notebook.Assets);
            editor.InsertText(new Point(80,80)); Find<TextBox>(editor.Surface)!.Text = BoundaryText;
            change(vm);
            Check(originalPage.Objects.OfType<TextObject>().Any(t => t.Text == BoundaryText));
            var path = RecoveryTestPath("render-boundary"); Store.SaveAsync(vm.Notebook,path).GetAwaiter().GetResult();
            var restored = Store.LoadAsync(path).GetAwaiter().GetResult();
            Check(restored.Pages.Single(p => p.Id == originalPage.Id).Objects.OfType<TextObject>().Any(t => t.Text == BoundaryText));
            vm.Undo(); Check(originalPage.Objects.OfType<TextObject>().Any(t => t.Text == BoundaryText));
            vm.Undo(); Check(!originalPage.Objects.OfType<TextObject>().Any(t => t.Text == BoundaryText));
            vm.Redo(); vm.Redo(); Check(originalPage.Objects.OfType<TextObject>().Any(t => t.Text == BoundaryText));
        });
    }
}
