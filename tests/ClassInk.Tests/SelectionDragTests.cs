using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using ClassInk.App.Controls;
using ClassInk.App.ViewModels;
using ClassInk.Core;

namespace ClassInk.Tests;

internal static partial class Program
{
    private static void RunSelectionDragTests()
    {
        Run("dragging a selected image preserves and moves the mixed selection", () =>
        {
            var (vm,editor) = SelectionDragFixture(); var original = ModelJson.Clone(vm.CurrentPage!.Objects);
            var selected = original.Take(3).Select(o => o.Id).ToArray(); editor.SelectObjects(selected);
            Check(editor.BeginSelectionInteraction(new Point(300,260),ModifierKeys.None)); Equal(3,editor.GetSelectedObjects().Count);
            editor.MoveSelectionDrag(new Point(330,285)); editor.FinishSelectionDrag(); editor.Flush();
            CheckSelectionOffset(original,vm.CurrentPage.Objects,selected,30,25);
            var moved = JsonSerializer.Serialize(vm.CurrentPage.Objects,ModelJson.Options);
            vm.Undo(); Equal(JsonSerializer.Serialize(original,ModelJson.Options),JsonSerializer.Serialize(vm.CurrentPage.Objects,ModelJson.Options));
            vm.Redo(); Equal(moved,JsonSerializer.Serialize(vm.CurrentPage.Objects,ModelJson.Options));
            var path = RecoveryTestPath("mixed-drag"); Store.SaveAsync(vm.Notebook,path).GetAwaiter().GetResult();
            Equal(moved,JsonSerializer.Serialize(Store.LoadAsync(path).GetAwaiter().GetResult().Pages[0].Objects,ModelJson.Options));
        });
        Run("dragging selected handwriting also moves the selected image and text", () =>
        {
            var (vm,editor) = SelectionDragFixture(); var original = ModelJson.Clone(vm.CurrentPage!.Objects);
            var selected = original.Take(3).Select(o => o.Id).ToArray(); editor.SelectObjects(selected);
            Check(editor.BeginSelectionInteraction(new Point(440,470),ModifierKeys.None)); Equal(3,editor.GetSelectedObjects().Count);
            editor.MoveSelectionDrag(new Point(455,475)); editor.FinishSelectionDrag(); editor.Flush();
            CheckSelectionOffset(original,vm.CurrentPage.Objects,selected,15,5);
        });
        Run("Ctrl click adds or removes an object without moving or editing the note", () =>
        {
            var (vm,editor) = SelectionDragFixture(); var before = JsonSerializer.Serialize(editor.GetObjects(),ModelJson.Options);
            var text = vm.CurrentPage!.Objects.OfType<TextObject>().Single(); editor.SelectObjects([text.Id]);
            Check(editor.BeginSelectionInteraction(new Point(300,260),ModifierKeys.Control)); Equal(2,editor.GetSelectedObjects().Count);
            editor.MoveSelectionDrag(new Point(350,300)); editor.FinishSelectionDrag();
            Check(editor.BeginSelectionInteraction(new Point(200,110),ModifierKeys.Control));
            Check(editor.GetSelectedObjects().Single() is ImageObject); editor.FinishSelectionDrag(); editor.Flush();
            Equal(before,JsonSerializer.Serialize(editor.GetObjects(),ModelJson.Options)); Check(!vm.IsDirty && !vm.History.CanUndo);
        });
        Run("Shift click extends a selection and toggles an item off", () =>
        {
            var (vm,editor) = SelectionDragFixture(); var text = vm.CurrentPage!.Objects.OfType<TextObject>().Single(); editor.SelectObjects([text.Id]);
            Check(editor.BeginSelectionInteraction(new Point(440,470),ModifierKeys.Shift)); Equal(2,editor.GetSelectedObjects().Count);
            Check(editor.BeginSelectionInteraction(new Point(440,470),ModifierKeys.Shift));
            Equal(text.Id,editor.GetSelectedObjects().Single().Id); editor.FinishSelectionDrag(); editor.Flush(); Check(!vm.IsDirty);
        });
        Run("mixed drag keeps spacing at page edges and supports oversized selections", () =>
        {
            var (vm,editor) = SelectionDragFixture(); var original = ModelJson.Clone(vm.CurrentPage!.Objects);
            var ids = original.Take(3).Select(o => o.Id).ToArray(); editor.SelectObjects(ids);
            var bounds = editor.Ink.GetSelectionBounds(); Check(editor.BeginSelectionInteraction(new Point(300,260),ModifierKeys.None));
            editor.MoveSelectionDrag(new Point(5000,5000));
            CheckSelectionOffset(original,editor.GetObjects(),ids,vm.CurrentPage.Width-bounds.Right,vm.CurrentPage.Height-bounds.Bottom);
            editor.MoveSelectionDrag(new Point(-5000,-5000));
            CheckSelectionOffset(original,editor.GetObjects(),ids,-bounds.Left,-bounds.Top); editor.FinishSelectionDrag(); editor.Flush();
            vm.CurrentPage.Objects.OfType<TextObject>().Single().Width = vm.CurrentPage.Width+400;
            editor.LoadPage(vm.CurrentPage,vm.Notebook.Assets); editor.Surface.UpdateLayout(); editor.SelectObjects(ids);
            Check(editor.BeginSelectionInteraction(new Point(200,250),ModifierKeys.None));
            editor.MoveSelectionDrag(new Point(8000,8000)); editor.FinishSelectionDrag();
            Check(editor.GetObjects().All(o => double.IsFinite(o.X) && double.IsFinite(o.Y)));
        });
        Run("page switching ends a selection drag and cannot move objects on the next page", () =>
        {
            var (vm,editor) = SelectionDragFixture(); var first = vm.CurrentPage!; var image = first.Objects.OfType<ImageObject>().Single();
            editor.SelectObjects([image.Id]); Check(editor.BeginSelectionInteraction(new Point(300,260),ModifierKeys.None));
            editor.MoveSelectionDrag(new Point(325,275)); vm.CurrentPage = vm.Pages[1];
            Check(!editor.IsDraggingSelection); var before = JsonSerializer.Serialize(vm.CurrentPage.Objects,ModelJson.Options); var revision = vm.Revision;
            editor.MoveSelectionDrag(new Point(900,900)); editor.FinishSelectionDrag(); editor.Flush();
            Equal(before,JsonSerializer.Serialize(vm.CurrentPage.Objects,ModelJson.Options)); Equal(revision,vm.Revision);
            Equal(image.X+25,first.Objects.OfType<ImageObject>().Single().X);
        });
        Run("modified double click changes selection while ordinary double click edits text", () =>
        {
            var (vm,editor) = SelectionDragFixture(); var text = vm.CurrentPage!.Objects.OfType<TextObject>().Single();
            editor.SelectObjects([text.Id,vm.CurrentPage.Objects.OfType<ImageObject>().Single().Id]);
            Check(editor.BeginSelectionInteraction(new Point(200,110),ModifierKeys.Control,2));
            Check(!editor.IsEditingText && !editor.IsDraggingSelection); Check(editor.GetSelectedObjects().Single() is ImageObject);
            Check(editor.BeginSelectionInteraction(new Point(200,110),ModifierKeys.None,2)); Check(editor.IsEditingText);
            editor.CancelTextEditing(); Check(!vm.IsDirty);
        });
        Run("double clicking an image does not edit text hidden behind it", () =>
        {
            var (vm,editor) = SelectionDragFixture();
            var image = new ImageObject { AssetId = "sample.png", X = 150, Y = 80, Width = 400, Height = 160, ZIndex = 10 };
            vm.CurrentPage!.Objects.Add(image); editor.LoadPage(vm.CurrentPage,vm.Notebook.Assets); editor.Surface.UpdateLayout();
            Check(editor.BeginSelectionInteraction(new Point(200,110),ModifierKeys.None,2));
            Check(!editor.IsEditingText); Equal(image.Id,editor.GetSelectedObjects().Single().Id); editor.FinishSelectionDrag();
        });
        Run("modified clicks on resize handles stay with the native resize behavior", () =>
        {
            var (vm,editor) = SelectionDragFixture(); var id = vm.CurrentPage!.Objects.OfType<ImageObject>().Single().Id;
            editor.SelectObjects([id]); editor.Ink.UpdateLayout(); var bounds = editor.Ink.GetSelectionBounds(); Point? handle = null;
            for (var x = bounds.Left-16; x <= bounds.Left+4 && handle is null; x++)
                for (var y = bounds.Top-16; y <= bounds.Top+4; y++)
                    if (editor.Ink.HitTestSelection(new Point(x,y)) == InkCanvasSelectionHitResult.TopLeft) { handle = new Point(x,y); break; }
            var point = handle ?? throw new InvalidOperationException("native resize handle was not found");
            Check(!editor.BeginSelectionInteraction(point,ModifierKeys.Shift));
            Check(!editor.IsDraggingSelection); Equal(id,editor.GetSelectedObjects().Single().Id); Check(!vm.IsDirty);
        });
    }
    private static (NotebookViewModel Vm,NoteEditor Editor) SelectionDragFixture()
    {
        var vm = new NotebookViewModel(); vm.Reset(Sample()); var editor = new NoteEditor { Tool = EditorTool.Select };
        editor.LoadPage(vm.CurrentPage!,vm.Notebook.Assets); editor.Surface.Measure(new Size(vm.CurrentPage!.Width,vm.CurrentPage.Height));
        editor.Surface.Arrange(new Rect(0,0,vm.CurrentPage.Width,vm.CurrentPage.Height)); editor.Surface.UpdateLayout();
        editor.ObjectsChanged += objects => vm.ReplaceObjects(objects); vm.PageChanging += editor.Flush;
        vm.RenderRequested += () => editor.LoadPage(vm.CurrentPage!,vm.Notebook.Assets);
        return (vm,editor);
    }
    private static void CheckSelectionOffset(List<CanvasObject> original,List<CanvasObject> moved,IEnumerable<Guid> selectedIds,double dx,double dy)
    {
        var selected = selectedIds.ToHashSet();
        foreach (var source in original)
        {
            var result = moved.Single(o => o.Id == source.Id);
            if (!selected.Contains(source.Id)) { Equal(JsonSerializer.Serialize(source,ModelJson.Options),JsonSerializer.Serialize(result,ModelJson.Options)); continue; }
            if (source is ClassInk.Core.InkStroke ink && result is ClassInk.Core.InkStroke movedInk)
            {
                Equal(ink.Thickness,movedInk.Thickness); Equal(ink.Points.Count,movedInk.Points.Count);
                for (var i = 0; i < ink.Points.Count; i++)
                {
                    Check(Math.Abs(ink.Points[i].X+dx-movedInk.Points[i].X) < .001); Check(Math.Abs(ink.Points[i].Y+dy-movedInk.Points[i].Y) < .001);
                    Equal(ink.Points[i].Pressure,movedInk.Points[i].Pressure);
                }
            }
            else
            {
                Equal(source.X+dx,result.X); Equal(source.Y+dy,result.Y); Equal(source.Width,result.Width); Equal(source.Height,result.Height);
                if (source is TextObject text) Equal(text.FontSize,((TextObject)result).FontSize);
            }
        }
    }
}
