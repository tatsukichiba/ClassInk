namespace ClassInk.Core;

public interface IEditCommand
{
    void Redo();
    void Undo();
    long EstimatedBytes { get; }
}
public sealed class EditCommand(Action redo, Action undo, long estimatedBytes = 256) : IEditCommand
{
    public long EstimatedBytes => estimatedBytes;
    public void Redo() => redo();
    public void Undo() => undo();
}
public sealed class EditHistory
{
    private readonly LinkedList<IEditCommand> undo = new();
    private readonly Stack<IEditCommand> redo = new();
    private long bytes;
    public bool CanUndo => undo.Count > 0;
    public bool CanRedo => redo.Count > 0;
    public void Execute(IEditCommand command)
    {
        command.Redo();
        redo.Clear();
        undo.AddLast(command);
        bytes += command.EstimatedBytes;
        // Bound retained editing data. Assets are shared by ID, never copied into history.
        while (undo.Count > 100 || (bytes > 64 * 1024 * 1024 && undo.Count > 1))
        {
            bytes -= undo.First!.Value.EstimatedBytes;
            undo.RemoveFirst();
        }
    }
    public void Undo()
    {
        if (undo.Last is not { } node) return;
        undo.RemoveLast(); bytes -= node.Value.EstimatedBytes;
        node.Value.Undo(); redo.Push(node.Value);
    }
    public void Redo()
    {
        if (!redo.TryPop(out var command)) return;
        command.Redo(); undo.AddLast(command); bytes += command.EstimatedBytes;
    }
    public void Clear() { undo.Clear(); redo.Clear(); bytes = 0; }
}
public static class CoordinateTransform
{
    public static (double Scale, double X, double Y) Fit(double sourceWidth, double sourceHeight, double targetWidth, double targetHeight)
    {
        if (new[] { sourceWidth, sourceHeight, targetWidth, targetHeight }.Any(v => !double.IsFinite(v) || v <= 0))
            throw new ArgumentOutOfRangeException(nameof(sourceWidth));
        var scale = Math.Min(targetWidth / sourceWidth, targetHeight / sourceHeight);
        return (scale, (targetWidth - sourceWidth * scale) / 2, (targetHeight - sourceHeight * scale) / 2);
    }
    public static CanvasObject Transform(CanvasObject source, double scale, double x, double y)
    {
        var result = ModelJson.Clone<CanvasObject>(source);
        result.Id = Guid.NewGuid();
        result.X = source.X * scale + x; result.Y = source.Y * scale + y;
        result.Width *= scale; result.Height *= scale;
        if (result is InkStroke ink)
        {
            ink.Thickness *= scale;
            ink.Points = ink.Points.Select(p => new InkPoint(p.X * scale + x, p.Y * scale + y, p.Pressure)).ToList();
        }
        if (result is ShapeObject shape) shape.Thickness *= scale;
        if (result is TextObject text) text.FontSize *= scale;
        return result;
    }
}
