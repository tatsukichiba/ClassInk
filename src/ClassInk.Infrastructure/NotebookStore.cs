using System.IO.Compression;
using System.Text.Json;
using ClassInk.Core;

namespace ClassInk.Infrastructure;

public sealed class NotebookStore
{
    public const int FormatVersion = 1;
    public const long MaxAssetBytes = 256L * 1024 * 1024;
    private sealed record Manifest(int Version, string Application);
    private sealed record Index(Guid Id, string Title, DateTimeOffset ModifiedAt, List<Guid> Pages);

    public async Task SaveAsync(Notebook notebook, string path)
    {
        Validate(notebook);
        await AtomicFile.WriteAsync(path, async stream =>
        {
            using var zip = new ZipArchive(stream, ZipArchiveMode.Create, true);
            await WriteJson(zip, "manifest.json", new Manifest(FormatVersion, "ClassInk"));
            await WriteJson(zip, "notebook.json", new Index(notebook.Id, notebook.Title, notebook.ModifiedAt, notebook.Pages.Select(p => p.Id).ToList()));
            foreach (var page in notebook.Pages) await WriteJson(zip, $"pages/{page.Id:N}.json", page);
            // Do not persist orphaned image data retained by undo history.
            foreach (var id in notebook.Pages.SelectMany(p => p.Objects).OfType<ImageObject>().Select(i => i.AssetId).Distinct())
            {
                await using var entry = zip.CreateEntry($"assets/{id}", CompressionLevel.Fastest).Open();
                await entry.WriteAsync(notebook.Assets[id]);
            }
        });
    }
    public async Task<Notebook> LoadAsync(string path)
    {
        await using var file = File.OpenRead(path);
        using var zip = new ZipArchive(file, ZipArchiveMode.Read);
        if (zip.Entries.Count > 20000 || zip.Entries.Sum(e => (double)e.Length) > 512 * 1024 * 1024)
            throw new InvalidDataException("ノートの展開サイズが上限を超えています。");
        var manifest = await ReadJson<Manifest>(zip, "manifest.json");
        if (manifest.Version != FormatVersion) throw new InvalidDataException($"未対応の保存形式です（version {manifest.Version}）。");
        var index = await ReadJson<Index>(zip, "notebook.json");
        if (index.Pages is null || index.Pages.Count is < 1 or > 1000 || index.Pages.Distinct().Count() != index.Pages.Count)
            throw new InvalidDataException("ページ一覧が不正です。");
        var notebook = new Notebook { Id = index.Id, Title = index.Title, ModifiedAt = index.ModifiedAt, Pages = [] };
        foreach (var id in index.Pages)
        {
            var page = await ReadJson<NotebookPage>(zip, $"pages/{id:N}.json");
            if (page.Id != id) throw new InvalidDataException("ページIDが一致しません。");
            notebook.Pages.Add(page);
        }
        long bytes = 0;
        foreach (var id in notebook.Pages.SelectMany(p => p.Objects).OfType<ImageObject>().Select(i => i.AssetId).Distinct())
        {
            if (!ValidAssetId(id)) throw new InvalidDataException("画像IDが不正です。");
            var entry = zip.GetEntry($"assets/{id}") ?? throw new InvalidDataException("ノート内の画像が見つかりません。");
            bytes += entry.Length;
            if (bytes > MaxAssetBytes) throw new InvalidDataException("画像容量が256 MiBを超えています。");
            using var memory = new MemoryStream();
            await using var input = entry.Open();
            await input.CopyToAsync(memory);
            notebook.Assets.Add(id, memory.ToArray());
        }
        Validate(notebook);
        return notebook;
    }
    private static async Task WriteJson<T>(ZipArchive zip, string name, T value)
    {
        await using var stream = zip.CreateEntry(name, CompressionLevel.Fastest).Open();
        await JsonSerializer.SerializeAsync(stream, value, ModelJson.Options);
    }
    private static async Task<T> ReadJson<T>(ZipArchive zip, string name)
    {
        var entry = zip.GetEntry(name) ?? throw new InvalidDataException($"{name} がありません。");
        if (entry.Length > 64 * 1024 * 1024) throw new InvalidDataException("ページデータが大きすぎます。");
        await using var stream = entry.Open();
        return await JsonSerializer.DeserializeAsync<T>(stream, ModelJson.Options) ?? throw new InvalidDataException("空のデータです。");
    }
    private static bool ValidAssetId(string id) => id.Length is > 0 and <= 80 && id.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_');
    public static void Validate(Notebook notebook)
    {
        if (notebook.Id == Guid.Empty || string.IsNullOrWhiteSpace(notebook.Title) || notebook.Title.Length > 1000 || notebook.Pages.Count is < 1 or > 1000)
            throw new InvalidDataException("ノート情報が不正です。");
        if (notebook.Pages.Select(p => p.Id).Distinct().Count() != notebook.Pages.Count) throw new InvalidDataException("ページIDが重複しています。");
        if (notebook.Assets.Values.Sum(b => (long)b.Length) > MaxAssetBytes) throw new InvalidDataException("画像容量が256 MiBを超えています。");
        foreach (var page in notebook.Pages)
        {
            if (page.Id == Guid.Empty || !Size(page.Width) || !Size(page.Height) || !Enum.IsDefined(page.Background) || page.Objects.Count > 100000)
                throw new InvalidDataException("ページ情報が不正です。");
            if (page.Objects.Select(o => o.Id).Distinct().Count() != page.Objects.Count) throw new InvalidDataException("オブジェクトIDが重複しています。");
            foreach (var obj in page.Objects)
            {
                if (obj.Id == Guid.Empty || !Position(obj.X) || !Position(obj.Y) || !Position(obj.Width) || !Position(obj.Height) || obj.Width < 0 || obj.Height < 0)
                    throw new InvalidDataException("オブジェクト座標が不正です。");
                switch (obj)
                {
                    case InkStroke ink when !Size(ink.Thickness) || !Color(ink.Color) || ink.Points.Count is < 1 or > 1000000 || ink.Points.Any(p => !Position(p.X) || !Position(p.Y) || !float.IsFinite(p.Pressure) || p.Pressure is < 0 or > 1):
                        throw new InvalidDataException("ペンデータが不正です。");
                    case ImageObject image when !ValidAssetId(image.AssetId) || !notebook.Assets.ContainsKey(image.AssetId):
                        throw new InvalidDataException("画像データがありません。");
                    case TextObject text when !Size(text.FontSize) || !Color(text.Color) || text.Text is null || text.Text.Length > 100000:
                        throw new InvalidDataException("テキストが不正です。");
                    case ShapeObject shape when !Enum.IsDefined(shape.Kind) || !Size(shape.Thickness) || !Color(shape.Color):
                        throw new InvalidDataException("図形が不正です。");
                }
            }
        }
    }
    private static bool Position(double n) => double.IsFinite(n) && Math.Abs(n) <= 1000000;
    private static bool Size(double n) => double.IsFinite(n) && n is > 0 and <= 10000;
    private static bool Color(string color) => color is { Length: 7 or 9 } && color[0] == '#' && color.Skip(1).All(Uri.IsHexDigit);
}

public static class AtomicFile
{
    public static async Task WriteAsync(string path, Func<Stream, Task> write)
    {
        var fullPath = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        var temporary = fullPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, FileOptions.Asynchronous))
            {
                await write(stream);
                await stream.FlushAsync();
                stream.Flush(true);
            }
            // Same-volume replace keeps the previous valid document on interrupted writes.
            if (File.Exists(fullPath)) File.Replace(temporary, fullPath, null);
            else File.Move(temporary, fullPath);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
