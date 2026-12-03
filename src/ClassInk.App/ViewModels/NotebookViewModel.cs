using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Windows.Input;
using ClassInk.Core;
using ClassInk.Infrastructure;

namespace ClassInk.App.ViewModels;

public sealed class RelayCommand(Action execute) : ICommand
{
    public event EventHandler? CanExecuteChanged { add { } remove { } }
    public bool CanExecute(object? parameter) => true;
    public void Execute(object? parameter) => execute();
}
public sealed class NotebookViewModel : INotifyPropertyChanged
{
    public Notebook Notebook { get; private set; } = new();
    public EditHistory History { get; } = new();
    public ObservableCollection<NotebookPage> Pages { get; } = [];
    private NotebookPage? currentPage;
    public NotebookPage? CurrentPage
    {
        get => currentPage;
        set { if (value is null || currentPage == value) return; PageChanging?.Invoke(); currentPage = value; Notify(); Notify(nameof(PageLabel)); RenderRequested?.Invoke(); }
    }
    public string PageLabel => $"{Pages.IndexOf(CurrentPage!)+1} / {Pages.Count} ページ";
    public string WindowTitle => $"{Notebook.Title}{(IsDirty ? " *" : "")} — ClassInk";
    public bool IsDirty { get; private set; }
    public long Revision { get; private set; }
    public string? FilePath { get; set; }
    public ICommand AddPageCommand { get; }
    public ICommand DuplicatePageCommand { get; }
    public ICommand DeletePageCommand { get; }
    public ICommand UndoCommand { get; }
    public ICommand RedoCommand { get; }
    public event PropertyChangedEventHandler? PropertyChanged;
    public event Action? RenderRequested;
    public event Action? Edited;
    public event Action? PageChanging;
    public NotebookViewModel()
    {
        AddPageCommand = new RelayCommand(AddPage); DuplicatePageCommand = new RelayCommand(DuplicatePage);
        DeletePageCommand = new RelayCommand(DeletePage); UndoCommand = new RelayCommand(Undo); RedoCommand = new RelayCommand(Redo);
        Reset(new());
    }
    public void Reset(Notebook notebook, string? path = null, bool recovered = false)
    {
        Notebook = notebook; FilePath = path; History.Clear(); IsDirty = recovered; Revision++;
        RefreshPages(notebook.Pages[0].Id); Notify(nameof(WindowTitle));
    }
    public void MarkSaved(long revision)
    {
        if (Revision == revision) IsDirty = false;
        Notify(nameof(WindowTitle));
    }
    private void Changed(bool render = true)
    {
        IsDirty = true; Revision++; Notebook.ModifiedAt = DateTimeOffset.Now;
        Notify(nameof(WindowTitle)); Notify(nameof(PageLabel));
        if (render) RenderRequested?.Invoke();
        Edited?.Invoke();
    }
    private void Execute(IEditCommand command, bool render = true) { History.Execute(command); Changed(render); }
    public void Undo() { PageChanging?.Invoke(); if (!History.CanUndo) return; History.Undo(); RefreshPages(CurrentPage?.Id); Changed(); }
    public void Redo() { PageChanging?.Invoke(); if (!History.CanRedo) return; History.Redo(); RefreshPages(CurrentPage?.Id); Changed(); }
    private void RefreshPages(Guid? selected)
    {
        Pages.Clear(); foreach (var page in Notebook.Pages) Pages.Add(page);
        currentPage = Pages.FirstOrDefault(p => p.Id == selected) ?? Pages[0];
        Notify(nameof(CurrentPage)); Notify(nameof(PageLabel)); RenderRequested?.Invoke();
    }
    public void AddPage()
    {
        PageChanging?.Invoke();
        var source = CurrentPage!;
        InsertPage(new NotebookPage { Width = source.Width, Height = source.Height, Background = source.Background, Title = $"ページ {Pages.Count+1}" });
    }
    private void InsertPage(NotebookPage page)
    {
        var index = CurrentPage is null ? Notebook.Pages.Count : Notebook.Pages.IndexOf(CurrentPage)+1;
        Execute(new EditCommand(() => Notebook.Pages.Insert(index, page), () => Notebook.Pages.Remove(page)));
        RefreshPages(page.Id);
    }
    public void DuplicatePage()
    {
        PageChanging?.Invoke();
        var page = ModelJson.Clone(CurrentPage!); page.Id = Guid.NewGuid(); page.Title += " のコピー";
        foreach (var obj in page.Objects) obj.Id = Guid.NewGuid();
        InsertPage(page);
    }
    public void DeletePage()
    {
        PageChanging?.Invoke();
        if (Pages.Count <= 1) return;
        var page = CurrentPage!; var index = Notebook.Pages.IndexOf(page);
        Execute(new EditCommand(() => Notebook.Pages.Remove(page), () => Notebook.Pages.Insert(index, page)));
        RefreshPages(null);
    }
    public void MovePage(int direction)
    {
        PageChanging?.Invoke();
        var page = CurrentPage!; var from = Notebook.Pages.IndexOf(page); var to = from + direction;
        if (to < 0 || to >= Pages.Count) return;
        void Move(int target) { Notebook.Pages.Remove(page); Notebook.Pages.Insert(target, page); }
        Execute(new EditCommand(() => Move(to), () => Move(from))); RefreshPages(page.Id);
    }
    public void SetPageFormat(double width, double height, BackgroundKind background)
    {
        var page = CurrentPage!; var old = (page.Width, page.Height, page.Background);
        if (old == (width, height, background)) return;
        // Reloading the editor would discard an inline draft unless it is committed first.
        PageChanging?.Invoke();
        Execute(new EditCommand(() => { page.Width = width; page.Height = height; page.Background = background; },
            () => { page.Width = old.Width; page.Height = old.Height; page.Background = old.Background; }));
    }
    public void Rename(string title)
    {
        title = title.Trim(); if (title.Length == 0 || title == Notebook.Title) return;
        var old = Notebook.Title; Execute(new EditCommand(() => Notebook.Title = title, () => Notebook.Title = old), false);
    }
    public void ReplaceObjects(List<CanvasObject> objects, bool render = false)
    {
        var page = CurrentPage!;
        string Json(CanvasObject o) => JsonSerializer.Serialize(o, ModelJson.Options);
        var previous = page.Objects.ToDictionary(o => o.Id);
        var next = objects.ToDictionary(o => o.Id);
        var removed = previous.Values.Where(o => !next.TryGetValue(o.Id, out var n) || Json(o) != Json(n)).ToList();
        var added = next.Values.Where(o => !previous.TryGetValue(o.Id, out var p) || Json(o) != Json(p)).ToList();
        if (removed.Count == 0 && added.Count == 0) return;
        void Apply(List<CanvasObject> delete, List<CanvasObject> insert)
        {
            var ids = delete.Select(o => o.Id).ToHashSet(); page.Objects.RemoveAll(o => ids.Contains(o.Id));
            page.Objects.AddRange(insert); page.Objects.Sort((a,b) => a.ZIndex.CompareTo(b.ZIndex));
        }
        Execute(new EditCommand(() => Apply(removed, added), () => Apply(added, removed),
            removed.Concat(added).Sum(o => o is InkStroke ink ? 160L + ink.Points.Count * 24L : 256L)), render);
    }
    public void AddImage(byte[] bytes, double pixelWidth, double pixelHeight)
    {
        EnsureAssetCapacity(bytes.Length); PageChanging?.Invoke();
        var page = CurrentPage!; var id = Guid.NewGuid().ToString("N") + ".png";
        Notebook.Assets.Add(id, bytes);
        var fit = CoordinateTransform.Fit(pixelWidth, pixelHeight, page.Width * .8, page.Height * .8);
        ReplaceObjects([..page.Objects, new ImageObject { AssetId = id, X = fit.X + page.Width*.1, Y = fit.Y + page.Height*.1, Width = pixelWidth*fit.Scale, Height = pixelHeight*fit.Scale, ZIndex = page.Objects.Count }], true);
    }
    public void ImportCapture(byte[] background, double width, double height, List<CanvasObject> annotations, bool newPage, bool flattened)
    {
        EnsureAssetCapacity(background.Length);
        PageChanging?.Invoke();
        var id = Guid.NewGuid().ToString("N") + ".png"; Notebook.Assets.Add(id, background);
        var target = newPage ? new NotebookPage { Title = "画面キャプチャ", Background = BackgroundKind.Blank } : CurrentPage!;
        var fit = CoordinateTransform.Fit(width, height, target.Width, target.Height);
        var imported = new List<CanvasObject> { new ImageObject { AssetId = id, X = fit.X, Y = fit.Y, Width = width*fit.Scale, Height = height*fit.Scale, ZIndex = target.Objects.Count } };
        if (!flattened) imported.AddRange(annotations.Select(o => CoordinateTransform.Transform(o, fit.Scale, fit.X, fit.Y)));
        for (var i=0; i<imported.Count; i++) imported[i].ZIndex = target.Objects.Count + i;
        if (newPage) { target.Objects = imported; InsertPage(target); }
        else ReplaceObjects([..target.Objects, ..imported], true);
    }
    public Guid[] PasteObjects(Notebook clipboard)
    {
        NotebookStore.Validate(clipboard);
        if (clipboard.Pages.Count != 1) throw new InvalidOperationException("貼り付け内容が不正です。");
        EnsureAssetCapacity(clipboard.Assets.Values.Sum(bytes => (long)bytes.Length));
        PageChanging?.Invoke();
        var source = clipboard.Pages[0]; var page = CurrentPage!;
        var scale = Math.Min(1,Math.Min(page.Width*.8/source.Width,page.Height*.8/source.Height));
        var x = (page.Width-source.Width*scale)/2; var y = (page.Height-source.Height*scale)/2;
        var mapping = clipboard.Assets.Keys.ToDictionary(id=>id,_=>Guid.NewGuid().ToString("N")+".png");
        var objects = source.Objects.Select(o=>CoordinateTransform.Transform(o,scale,x,y)).ToList();
        var order = page.Objects.Count == 0 ? 0 : page.Objects.Max(o=>o.ZIndex)+1;
        for (var i=0;i<objects.Count;i++)
        {
            objects[i].ZIndex = order+i;
            if (objects[i] is ImageObject image) { image.AssetId=mapping[image.AssetId]; image.IsBackground=false; }
        }
        foreach (var (id,bytes) in clipboard.Assets) Notebook.Assets.Add(mapping[id],bytes);
        ReplaceObjects([..page.Objects,..objects],true); return objects.Select(o=>o.Id).ToArray();
    }
    public void CropImage(Guid id, byte[] cropped, double x, double y, double width, double height)
    {
        var page=CurrentPage!; var source=page.Objects.OfType<ImageObject>().SingleOrDefault(o=>o.Id==id)
            ?? throw new InvalidOperationException("トリミングする画像を選択してください。");
        if (!new[] {x,y,width,height}.All(double.IsFinite) || width<=0 || height<=0) throw new ArgumentException("切り取り範囲が不正です。");
        EnsureAssetCapacity(cropped.Length);
        PageChanging?.Invoke();
        // The flush can replace model instances, including this image.
        source = page.Objects.OfType<ImageObject>().Single(o => o.Id == id);
        var image=ModelJson.Clone(source); image.AssetId=Guid.NewGuid().ToString("N")+".png"; image.IsBackground=false;
        image.X=x; image.Y=y; image.Width=width; image.Height=height;
        Notebook.Assets.Add(image.AssetId,cropped);
        ReplaceObjects(page.Objects.Select(o=>o.Id==id?image:o).ToList(),true);
    }
    private void EnsureAssetCapacity(long additional)
    {
        if (Notebook.Assets.Values.Sum(b => (long)b.Length) + additional > 256L*1024*1024)
            throw new InvalidOperationException("画像容量が256 MiBの上限に達します。保存後に開き直すと未使用画像を解放できます。");
    }
    private void Notify([CallerMemberName] string? property = null) => PropertyChanged?.Invoke(this, new(property));
}
