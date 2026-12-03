using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ClassInk.Windows;
using ClassInk.Core;
using ClassInk.Infrastructure;

namespace ClassInk.App.Controls;

public static class CanvasClipboard
{
    public const string Format = "ClassInk.CanvasObjects.v1";
    private sealed record Payload(NotebookPage Page, Dictionary<string,byte[]> Assets);
    public static Notebook Image(byte[] png, double width, double height) => new()
    {
        Pages=[new NotebookPage { Width=width,Height=height,Background=BackgroundKind.Blank,
            Objects=[new ImageObject { AssetId="clipboard.png",Width=width,Height=height }] }],
        Assets=new() { ["clipboard.png"]=png }
    };
    public static Notebook Selection(Notebook notebook, List<CanvasObject> objects)
    {
        if (objects.Count == 0) throw new InvalidOperationException("コピーするオブジェクトを選択してください。");
        var bounds = Rect.Empty;
        foreach (var obj in objects)
            bounds.Union(obj is InkStroke stroke ? NoteEditor.ToStroke(stroke).GetBounds() : new Rect(obj.X,obj.Y,obj.Width,obj.Height));
        if (bounds.IsEmpty || bounds.Width <= 0 || bounds.Height <= 0) throw new InvalidOperationException("コピーできる範囲がありません。");
        var page = new NotebookPage { Title = "コピー", Width = bounds.Width, Height = bounds.Height, Background = BackgroundKind.Blank,
            Objects = objects.Select(o => CoordinateTransform.Transform(o,1,-bounds.X,-bounds.Y)).ToList() };
        foreach (var image in page.Objects.OfType<ImageObject>()) image.IsBackground=false;
        var ids = page.Objects.OfType<ImageObject>().Select(o=>o.AssetId).Distinct();
        return new Notebook { Pages=[page], Assets=ids.ToDictionary(id=>id,id=>notebook.Assets[id]) };
    }
    public static string Serialize(Notebook notebook) => JsonSerializer.Serialize(new Payload(notebook.Pages[0],notebook.Assets),ModelJson.Options);
    public static Notebook Deserialize(string json)
    {
        if (json.Length > 128*1024*1024) throw new InvalidOperationException("クリップボードの内容が大きすぎます。");
        var data=JsonSerializer.Deserialize<Payload>(json,ModelJson.Options) ?? throw new InvalidOperationException("クリップボードが空です。");
        if (data.Page is null || data.Assets is null) throw new InvalidOperationException("クリップボードの形式が不正です。");
        var notebook = new Notebook { Pages=[data.Page],Assets=data.Assets };
        NotebookStore.Validate(notebook); return notebook;
    }
    public static void Copy(Notebook notebook)
    {
        var png=NoteEditor.EncodePng(NoteEditor.Render(notebook.Pages[0],notebook.Assets,96));
        var objects = notebook.Pages[0].Objects;
        var text = objects.Count > 0 && objects.All(o => o is TextObject)
            ? string.Join("\r\n", objects.OrderBy(o => o.Y).ThenBy(o => o.X).Cast<TextObject>().Select(o => o.Text)) : null;
        ClipboardService.WriteContent(png,Format,Serialize(notebook),text is { Length: <= 100000 } ? text : null);
    }
    public static void CopyFromEditor(NoteEditor editor, Notebook notebook, NotebookPage page)
    {
        editor.Flush();
        if (editor.SelectedRegion is { Width: >= 2, Height: >= 2 } region)
        {
            var bitmap = CanvasRegions.Crop(NoteEditor.Render(page, notebook.Assets, 96), region, new Rect(0, 0, page.Width, page.Height));
            Copy(Image(NoteEditor.EncodePng(bitmap), bitmap.PixelWidth, bitmap.PixelHeight));
        }
        else Copy(Selection(notebook, editor.GetSelectedObjects()));
    }
    public static Notebook? Read()
    {
        var content=ClipboardService.ReadContent(Format);
        if (content.Metadata is string json) return Deserialize(json);
        if (content.Png is not { } bytes) return FromText(content.Text);
        var bitmap=NoteEditor.Decode(bytes);
        var notebook=Image(bytes,bitmap.PixelWidth,bitmap.PixelHeight);
        NotebookStore.Validate(notebook); return notebook;
    }
    internal static Notebook? FromText(string? text)
    {
        if (text is { Length: > 100000 }) throw new InvalidOperationException("貼り付ける文章は10万文字以内にしてください。");
        if (string.IsNullOrWhiteSpace(text)) return null;
        text = text.ReplaceLineEndings("\n");
        const double fontSize = 32, maxWidth = 640, maxHeight = 720;
        var label = new TextBlock { Text = text, FontSize = fontSize, FontFamily = new FontFamily("Yu Gothic UI"), TextWrapping = TextWrapping.Wrap };
        label.Measure(new Size(maxWidth, maxHeight));
        var width = Math.Clamp(label.DesiredSize.Width, 120, maxWidth);
        var height = Math.Clamp(label.DesiredSize.Height, fontSize * 1.6, maxHeight);
        return new Notebook { Pages = [new NotebookPage { Width = width, Height = height, Background = BackgroundKind.Blank,
            Objects = [new TextObject { Text = text, Width = width, Height = height, FontSize = fontSize }] }] };
    }
}
