using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ClassInk.App.Controls;
using ClassInk.App.ViewModels;
using ClassInk.Core;

namespace ClassInk.Tests;

internal static partial class Program
{
    private static void RunTextLayerTests()
    {
        Run("unchanged text editing preserves overlap and leaves the note clean", () =>
        {
            var (vm,editor,text) = TextLayerFixture(); var before = TextLayerPixels(editor);
            var order = TextLayerIds(editor); editor.SelectObjects([text.Id]); editor.EditSelectedText(); editor.CommitTextEditing();
            editor.SelectObjects([]); Check(order.SequenceEqual(TextLayerIds(editor)));
            Check(before.SequenceEqual(TextLayerPixels(editor))); Check(!vm.IsDirty && !vm.History.CanUndo);
        });
        Run("edited text keeps its layer through hit testing undo redo and save reload", () =>
        {
            var (vm,editor,text) = TextLayerFixture(); var order = TextLayerIds(editor);
            editor.SelectObjects([text.Id]); editor.EditSelectedText(); Find<TextBox>(editor.Surface)!.Text = "変更した文字も画像の後ろ";
            editor.CommitTextEditing(); editor.SelectObjects([]); Check(order.SequenceEqual(TextLayerIds(editor)));
            CheckTextLayerMatchesReload(vm,editor);
            Check(editor.BeginSelectionInteraction(new Point(200,110),ModifierKeys.None));
            Check(editor.GetSelectedObjects().Single() is ImageObject); editor.FinishSelectionDrag(); editor.SelectObjects([]);
            vm.Undo(); Equal(text.Text,vm.CurrentPage!.Objects.OfType<TextObject>().Single().Text); CheckTextLayerMatchesReload(vm,editor);
            vm.Redo(); Equal("変更した文字も画像の後ろ",vm.CurrentPage.Objects.OfType<TextObject>().Single().Text); CheckTextLayerMatchesReload(vm,editor);
            var path = RecoveryTestPath("text-overlap"); Store.SaveAsync(vm.Notebook,path).GetAwaiter().GetResult();
            var restored = Store.LoadAsync(path).GetAwaiter().GetResult(); var reloaded = new NoteEditor(); reloaded.LoadPage(restored.Pages[0],restored.Assets);
            Check(TextLayerPixels(editor).SequenceEqual(TextLayerPixels(reloaded)));
        });
        Run("cancelling text edits preserves layers and discards the draft", () =>
        {
            var (vm,editor,text) = TextLayerFixture(); var before = TextLayerPixels(editor);
            var json = JsonSerializer.Serialize(editor.GetObjects(),ModelJson.Options); var order = TextLayerIds(editor);
            editor.SelectObjects([text.Id]); editor.EditSelectedText(); Find<TextBox>(editor.Surface)!.Text = "取り消す下書き"; editor.CancelTextEditing();
            editor.InsertText(new Point(60,280)); Find<TextBox>(editor.Surface)!.Text = "追加も取り消す"; editor.CancelTextEditing();
            editor.SelectObjects([]); Check(order.SequenceEqual(TextLayerIds(editor))); Check(before.SequenceEqual(TextLayerPixels(editor)));
            Equal(json,JsonSerializer.Serialize(editor.GetObjects(),ModelJson.Options)); Check(!vm.IsDirty && !vm.History.CanUndo);
        });
        Run("new text appears above existing elements and undo removes only that text", () =>
        {
            var (vm,editor,_) = TextLayerFixture(); var before = TextLayerIds(editor);
            editor.InsertText(new Point(160,100)); Find<TextBox>(editor.Surface)!.Text = "新しい文字"; editor.CommitTextEditing(); editor.SelectObjects([]);
            Equal(before.Length+1,TextLayerIds(editor).Length); Check(before.SequenceEqual(TextLayerIds(editor).Take(before.Length)));
            CheckTextLayerMatchesReload(vm,editor); vm.Undo(); Check(before.SequenceEqual(TextLayerIds(editor))); CheckTextLayerMatchesReload(vm,editor);
        });
    }
    private static (NotebookViewModel Vm,NoteEditor Editor,TextObject Text) TextLayerFixture()
    {
        var notebook = Sample(); var text = new TextObject { X=80,Y=80,Width=420,Height=120,Text="画像の後ろの文字",FontSize=32,ZIndex=0 };
        notebook.Pages[0] = new NotebookPage { Width=640,Height=400,Background=BackgroundKind.Blank,Objects=[text,
            new ImageObject { AssetId="sample.png",X=140,Y=70,Width=360,Height=200,ZIndex=1 },
            new ShapeObject { X=100,Y=250,Width=400,Height=100,Kind=ShapeKind.Rectangle,ZIndex=2 }] };
        var vm = new NotebookViewModel(); vm.Reset(notebook); var editor = new NoteEditor { Tool=EditorTool.Select };
        editor.LoadPage(vm.CurrentPage!,vm.Notebook.Assets); editor.ObjectsChanged += objects => vm.ReplaceObjects(objects);
        vm.PageChanging += editor.Flush; vm.RenderRequested += () => editor.LoadPage(vm.CurrentPage!,vm.Notebook.Assets);
        return (vm,editor,text);
    }
    private static Guid[] TextLayerIds(NoteEditor editor)
        => editor.Ink.Children.OfType<FrameworkElement>().Select(el => ((CanvasObject)el.Tag).Id).ToArray();
    private static byte[] TextLayerPixels(NoteEditor editor)
    {
        var size = new Size(editor.Surface.Width,editor.Surface.Height); editor.Surface.Measure(size);
        editor.Surface.Arrange(new Rect(size)); editor.Surface.UpdateLayout();
        var bitmap = new RenderTargetBitmap((int)size.Width,(int)size.Height,96,96,PixelFormats.Pbgra32); bitmap.Render(editor.Surface);
        var pixels = new byte[bitmap.PixelWidth*bitmap.PixelHeight*4]; bitmap.CopyPixels(pixels,bitmap.PixelWidth*4,0); return pixels;
    }
    private static void CheckTextLayerMatchesReload(NotebookViewModel vm,NoteEditor editor)
    {
        var reloaded = new NoteEditor(); reloaded.LoadPage(vm.CurrentPage!,vm.Notebook.Assets);
        Check(TextLayerIds(editor).SequenceEqual(TextLayerIds(reloaded)));
        Check(TextLayerPixels(editor).SequenceEqual(TextLayerPixels(reloaded)));
    }
}
