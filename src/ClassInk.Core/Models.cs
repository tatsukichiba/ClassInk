using System.Text.Json;
using System.Text.Json.Serialization;

namespace ClassInk.Core;

public enum BackgroundKind { Blank, Ruled, Grid, Dots }
public enum ShapeKind { Line, Arrow, Rectangle, Ellipse }
public sealed record InkPoint(double X, double Y, float Pressure = 0.5f);

[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(InkStroke), "ink")]
[JsonDerivedType(typeof(ImageObject), "image")]
[JsonDerivedType(typeof(TextObject), "text")]
[JsonDerivedType(typeof(ShapeObject), "shape")]
public abstract class CanvasObject
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public double X { get; set; }
    public double Y { get; set; }
    public double Width { get; set; }
    public double Height { get; set; }
    public int ZIndex { get; set; }
}
public sealed class InkStroke : CanvasObject
{
    public string Color { get; set; } = "#243246";
    public double Thickness { get; set; } = 3;
    public bool IsHighlighter { get; set; }
    public List<InkPoint> Points { get; set; } = [];
}
public sealed class ImageObject : CanvasObject
{
    public string AssetId { get; set; } = "";
    public bool IsBackground { get; set; }
}
public sealed class TextObject : CanvasObject
{
    public string Text { get; set; } = "";
    public string Color { get; set; } = "#243246";
    public double FontSize { get; set; } = 26;
}
public sealed class ShapeObject : CanvasObject
{
    public ShapeKind Kind { get; set; }
    public string Color { get; set; } = "#243246";
    public double Thickness { get; set; } = 3;
    public bool ReverseX { get; set; }
    public bool ReverseY { get; set; }
}
public sealed class NotebookPage
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Title { get; set; } = "ページ";
    // WPF DIP (96 units/inch); default is JIS B4 landscape, 364 × 257 mm.
    public double Width { get; set; } = 364 / 25.4 * 96;
    public double Height { get; set; } = 257 / 25.4 * 96;
    public BackgroundKind Background { get; set; } = BackgroundKind.Grid;
    public List<CanvasObject> Objects { get; set; } = [];
    [JsonIgnore] public string Summary => $"{Objects.Count} オブジェクト";
}
public sealed class Notebook
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Title { get; set; } = "無題のノート";
    public DateTimeOffset ModifiedAt { get; set; } = DateTimeOffset.Now;
    public List<NotebookPage> Pages { get; set; } = [new()];
    [JsonIgnore] public Dictionary<string, byte[]> Assets { get; set; } = [];
}
public sealed class ApplicationSettings
{
    public bool DarkTheme { get; set; }
    public string CaptureDisplay { get; set; } = "";
    public string PresentationDisplay { get; set; } = "";
    public string[] Hotkeys { get; set; } = ["Ctrl+Alt+D1", "Ctrl+Alt+D2", "Ctrl+Alt+D3", "Ctrl+Alt+D4"];
}
public static class ModelJson
{
    public static JsonSerializerOptions Options { get; } = new() { WriteIndented = false, PropertyNameCaseInsensitive = true };
    public static T Clone<T>(T value) => JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(value, Options), Options)!;
    public static Notebook Snapshot(Notebook value)
    {
        var result = Clone(value);
        // Asset bytes are immutable after insertion, so autosave snapshots can share them.
        result.Assets = new(value.Assets);
        return result;
    }
}
