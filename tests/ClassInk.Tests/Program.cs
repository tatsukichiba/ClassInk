using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ClassInk.App.Controls;
using ClassInk.App.ViewModels;
using ClassInk.Core;
using ClassInk.Infrastructure;
using ClassInk.Windows;

namespace ClassInk.Tests;

internal static partial class Program
{
    private static int failed;
    private static int passed;
    private static readonly string Output = Path.GetFullPath("artifacts/tests");
    private static readonly NotebookStore Store = new();
    [STAThread]
    private static int Main(string[] args)
    {
        if(args.Contains("--text-clipboard-probe") || args.Contains("--text-clipboard-read-probe"))
        {
            Run("Unicode text clipboard between applications and processes", () =>
            {
                const string text = "集合と命題 📘\r\nA ∩ B";
                if(args.Contains("--text-clipboard-probe"))
                {
                    ExternalTextClipboard.SetText(text);
                    var imported = CanvasClipboard.Read()!;
                    Equal(text.ReplaceLineEndings("\n"), imported.Pages[0].Objects.OfType<TextObject>().Single().Text);
                    var vm = new NotebookViewModel(); var ids = vm.PasteObjects(imported); Equal(1,ids.Length);
                    CanvasClipboard.Copy(CanvasClipboard.Selection(vm.Notebook,vm.CurrentPage!.Objects));
                }
                Equal(text.ReplaceLineEndings("\n"), Clipboard.GetText(TextDataFormat.UnicodeText).ReplaceLineEndings("\n"));
                var restored = CanvasClipboard.Read()!;
                Equal(text.ReplaceLineEndings("\n"), restored.Pages[0].Objects.OfType<TextObject>().Single().Text);
                Equal(32d,restored.Pages[0].Objects.OfType<TextObject>().Single().FontSize);
                Check(Clipboard.GetImage() is not null);
            });
            return failed==0?0:1;
        }
        if(args.Contains("--clipboard-probe") || args.Contains("--clipboard-read-probe"))
        {
            Run("native clipboard round trip",()=>
            {
                if(args.Contains("--clipboard-probe")) { var n=Sample(); CanvasClipboard.Copy(CanvasClipboard.Selection(n,n.Pages[0].Objects)); }
                var restored=CanvasClipboard.Read(); Check(restored is not null); Equal(4,restored!.Pages[0].Objects.Count);
                Check(Clipboard.GetImage() is not null);
                var standard=ClipboardService.Read("ClassInk.Test.UnknownFormat"); Check(standard.Png is not null); Check(NoteEditor.Decode(standard.Png!).PixelWidth>0);
            });
            return failed==0?0:1;
        }
        if (args.Contains("--preview"))
        {
            var application = new Application();
            var ns = System.Xml.Linq.XNamespace.Get("http://schemas.microsoft.com/winfx/2006/xaml/presentation");
            var source = System.Xml.Linq.XDocument.Load("src/ClassInk.App/App.xaml");
            var resources = new System.Xml.Linq.XElement(ns+"ResourceDictionary",
                new System.Xml.Linq.XAttribute(System.Xml.Linq.XNamespace.Xmlns+"x", "http://schemas.microsoft.com/winfx/2006/xaml"),
                source.Root!.Element(ns+"Application.Resources")!.Elements());
            application.Resources = (ResourceDictionary)System.Windows.Markup.XamlReader.Parse(resources.ToString());
            return application.Run(new InteractionPreviewWindow(Sample()));
        }
        if (!args.Contains("--isolated-test")) return TestDesktop.RunIsolated();
        TestDesktop.Enter(args);
        Directory.CreateDirectory(Output);
        Run("polymorphic object round trip and pressure", () =>
        {
            var page = ModelJson.Clone(Sample().Pages[0]);
            Equal(4,page.Objects.Count); Equal(.8f,((ClassInk.Core.InkStroke)page.Objects[1]).Points[1].Pressure);
            Check(page.Objects[0] is ImageObject && page.Objects[2] is TextObject && page.Objects[3] is ShapeObject);
        });
        Run("save/open ZIP with independent ink and assets", () =>
        {
            var notebook = Sample(); var path = Path.Combine(Output,"roundtrip.classink");
            Store.SaveAsync(notebook,path).GetAwaiter().GetResult(); var loaded = Store.LoadAsync(path).GetAwaiter().GetResult();
            Equal(notebook.Id,loaded.Id); Equal(notebook.Pages[0].Width,loaded.Pages[0].Width); Equal(3,loaded.Pages.Count);
            Check(notebook.Assets["sample.png"].SequenceEqual(loaded.Assets["sample.png"]));
            Check(loaded.Pages[0].Objects.OfType<ClassInk.Core.InkStroke>().Any());
            using var zip = ZipFile.OpenRead(path); Check(zip.GetEntry("manifest.json") is not null && zip.GetEntry("notebook.json") is not null);
        });
        Run("atomic write failure preserves original", () =>
        {
            var path = Path.Combine(Output,"atomic.txt"); File.WriteAllText(path,"original");
            Throws<IOException>(() => AtomicFile.WriteAsync(path, async stream => { await stream.WriteAsync(new byte[] {1,2,3}); throw new IOException("simulated interruption"); }).GetAwaiter().GetResult());
            Equal("original",File.ReadAllText(path)); Check(!Directory.GetFiles(Output,"atomic.txt.*.tmp").Any());
        });
        Run("atomic overwrite replaces valid notebook", () =>
        {
            var path = Path.Combine(Output,"replace.classink"); var n = Sample(); Store.SaveAsync(n,path).GetAwaiter().GetResult();
            n.Title = "更新した講義"; Store.SaveAsync(n,path).GetAwaiter().GetResult(); Equal(n.Title,Store.LoadAsync(path).GetAwaiter().GetResult().Title);
        });
        Run("unknown format rejected", () =>
        {
            var path = Path.Combine(Output,"future.classink"); Store.SaveAsync(Sample(),path).GetAwaiter().GetResult();
            using (var zip = ZipFile.Open(path,ZipArchiveMode.Update)) { zip.GetEntry("manifest.json")!.Delete(); using var writer = new StreamWriter(zip.CreateEntry("manifest.json").Open()); writer.Write("{\"Version\":999,\"Application\":\"ClassInk\"}"); }
            Throws<InvalidDataException>(() => Store.LoadAsync(path).GetAwaiter().GetResult());
        });
        Run("missing image rejected", () => { var n = Sample(); n.Assets.Clear(); Throws<InvalidDataException>(() => NotebookStore.Validate(n)); });
        Run("invalid coordinates rejected", () => { var n = Sample(); n.Pages[0].Objects[0].X = double.NaN; Throws<InvalidDataException>(() => NotebookStore.Validate(n)); });
        Run("invalid stroke and duplicate IDs rejected", () =>
        {
            var n = Sample(); ((ClassInk.Core.InkStroke)n.Pages[0].Objects[1]).Points.Clear(); Throws<InvalidDataException>(() => NotebookStore.Validate(n));
            n = Sample(); n.Pages[0].Objects[1].Id = n.Pages[0].Objects[0].Id; Throws<InvalidDataException>(() => NotebookStore.Validate(n));
        });
        Run("asset traversal rejected without extraction", () => { var n = Sample(); ((ImageObject)n.Pages[0].Objects[0]).AssetId = "../../outside.png"; Throws<InvalidDataException>(() => NotebookStore.Validate(n)); });
        Run("undo redo and divergent edit", () =>
        {
            var h = new EditHistory(); var value = 0; h.Execute(new EditCommand(()=>value=1,()=>value=0)); h.Undo(); Equal(0,value); h.Redo(); Equal(1,value);
            h.Undo(); h.Execute(new EditCommand(()=>value=2,()=>value=0)); Check(!h.CanRedo); Equal(2,value);
        });
        Run("bounded undo history", () =>
        {
            var h = new EditHistory(); var value = 0;
            for (var i=0;i<150;i++) h.Execute(new EditCommand(()=>value++,()=>value--));
            for (var i=0;i<150;i++) h.Undo(); Equal(50,value);
        });
        Run("logical coordinate fit and pressure preserved", () =>
        {
            var f = CoordinateTransform.Fit(1920,1080,960,600); Equal(.5,f.Scale); Equal(30d,f.Y);
            var source = (ClassInk.Core.InkStroke)Sample().Pages[0].Objects[1]; var result = (ClassInk.Core.InkStroke)CoordinateTransform.Transform(source,f.Scale,f.X,f.Y);
            Equal(source.Points[1].X*.5,result.Points[1].X); Equal(source.Points[1].Y*.5+30,result.Points[1].Y); Equal(source.Points[1].Pressure,result.Points[1].Pressure); Check(source.Id != result.Id);
            Throws<ArgumentOutOfRangeException>(() => CoordinateTransform.Fit(0,1,1,1));
        });
        Run("page add duplicate delete reorder and undo", () =>
        {
            var vm = new NotebookViewModel(); vm.DeletePage(); Equal(1,vm.Pages.Count); vm.AddPage(); Equal(2,vm.Pages.Count);
            var id = vm.CurrentPage!.Id; vm.MovePage(-1); Equal(id,vm.Pages[0].Id); vm.Undo(); Equal(id,vm.Pages[1].Id);
            vm.DuplicatePage(); Equal(3,vm.Pages.Count); Check(vm.Pages.Select(p=>p.Id).Distinct().Count()==3);
            vm.DeletePage(); Equal(2,vm.Pages.Count); vm.Undo(); Equal(3,vm.Pages.Count); vm.Redo(); Equal(2,vm.Pages.Count);
        });
        Run("capture import is layered editable and undoable", () =>
        {
            var vm = new NotebookViewModel(); var n = Sample(); var ink = n.Pages[0].Objects[1];
            vm.ImportCapture(n.Assets["sample.png"],1920,1080,[ink],true,false);
            Equal(2,vm.Pages.Count); Check(vm.CurrentPage!.Objects[0] is ImageObject { IsBackground:false }); Check(vm.CurrentPage.Objects[1] is ClassInk.Core.InkStroke);
            var objects = vm.CurrentPage.Objects.Where(o=>o is not ClassInk.Core.InkStroke).ToList(); vm.ReplaceObjects(objects); Equal(1,vm.CurrentPage.Objects.Count);
            vm.Undo(); Equal(2,vm.CurrentPage.Objects.Count); vm.Undo(); Equal(1,vm.Pages.Count); vm.Redo(); Equal(2,vm.Pages.Count);
        });
        Run("current page capture preserves existing objects", () =>
        {
            var vm = new NotebookViewModel(); var n = Sample(); vm.Reset(n); var count = vm.CurrentPage!.Objects.Count;
            vm.ImportCapture(n.Assets["sample.png"],1920,1080,[n.Pages[0].Objects[1]],false,false); Equal(count+2,vm.CurrentPage.Objects.Count);
            vm.Undo(); Equal(count,vm.CurrentPage.Objects.Count);
        });
        Run("late save cannot clear newer edits", () => { var vm = new NotebookViewModel(); var revision = vm.Revision; vm.AddPage(); vm.MarkSaved(revision); Check(vm.IsDirty); vm.MarkSaved(vm.Revision); Check(!vm.IsDirty); });
        Run("WPF ink conversion preserves IDs and pressure", () =>
        {
            var ink = (ClassInk.Core.InkStroke)Sample().Pages[0].Objects[1]; var restored = NoteEditor.FromStroke(NoteEditor.ToStroke(ink));
            Equal(ink.Id,restored.Id); Equal(ink.Points[1].Pressure,restored.Points[1].Pressure);
        });
        Run("WPF page rendering has correct DPI and Japanese text", () =>
        {
            var n = Sample(); var page = n.Pages[0]; var image = NoteEditor.Render(page,n.Assets,144);
            Equal((int)Math.Ceiling(page.Width*1.5),image.PixelWidth); Equal(144d,image.DpiX);
            File.WriteAllBytes(Path.Combine(Output,"render.png"),NoteEditor.EncodePng(image));
            var editor = new NoteEditor(); editor.LoadPage(page,n.Assets); var objects = editor.GetObjects(); Equal(page.Objects.Count,objects.Count);
            Check(objects.OfType<TextObject>().Single().Text.Contains("ネットワーク"));
        });
        Run("PDF export produces xref and correct page sizes", () =>
        {
            var n = Sample(); var path = Path.Combine(Output,"classink-smoke.pdf");
            AtomicFile.WriteAsync(path,stream =>
            {
                using var pdf = new PdfWriter(stream);
                foreach (var page in n.Pages)
                {
                    var bitmap = NoteEditor.Render(page,n.Assets,144); var encoder = new JpegBitmapEncoder { QualityLevel = 92 }; encoder.Frames.Add(BitmapFrame.Create(bitmap));
                    using var memory = new MemoryStream(); encoder.Save(memory); pdf.AddPage(memory.ToArray(),bitmap.PixelWidth,bitmap.PixelHeight,page.Width,page.Height);
                }
                pdf.Complete(); return Task.CompletedTask;
            }).GetAwaiter().GetResult();
            var data = Encoding.ASCII.GetString(File.ReadAllBytes(path)); Check(data.StartsWith("%PDF-1.4") && data.Contains("/Count 3") && data.Contains("startxref") && data.EndsWith("%%EOF\n"));
        });
        Run("recovery snapshot round trip retains isolated model", () =>
        {
            var n = Sample(); var snapshot = ModelJson.Snapshot(n); n.Pages[0].Objects.Clear(); Equal(4,snapshot.Pages[0].Objects.Count);
            var path = Path.Combine(Output,"recovery.classink"); Store.SaveAsync(snapshot,path).GetAwaiter().GetResult(); Equal(4,Store.LoadAsync(path).GetAwaiter().GetResult().Pages[0].Objects.Count);
        });
        Run("global hotkey conflict and unregister", () =>
        {
            using var a = new HwndSource(new HwndSourceParameters("ClassInkTestA") { Width=1,Height=1 });
            using var b = new HwndSource(new HwndSourceParameters("ClassInkTestB") { Width=1,Height=1 });
            var keys = new[] { "Ctrl+Alt+Shift+F9", "Ctrl+Alt+Shift+F10", "Ctrl+Alt+Shift+F11", "Ctrl+Alt+Shift+F12" };
            using var second = new HotkeyService(b.Handle);
            using (var first = new HotkeyService(a.Handle)) { Equal(0,first.Configure(keys).Count); Equal(4,second.Configure(keys).Count); }
            Equal(0,second.Configure(keys).Count);
            Throws<ArgumentException>(() => second.Configure([keys[0],keys[0],keys[2],keys[3]]));
        });
        Run("editor flush preserves object ordering and clean state", () =>
        {
            var vm = new NotebookViewModel(); vm.Reset(Sample());
            var editor = new NoteEditor(); editor.LoadPage(vm.CurrentPage!,vm.Notebook.Assets);
            editor.ObjectsChanged += objects => vm.ReplaceObjects(objects); editor.Flush();
            Check(!vm.IsDirty); Check(!vm.History.CanUndo);
        });
        Run("inline text commits Japanese as one undo transaction", () =>
        {
            var vm = new NotebookViewModel(); var editor = new NoteEditor();
            editor.LoadPage(vm.CurrentPage!,vm.Notebook.Assets); editor.ObjectsChanged += objects => vm.ReplaceObjects(objects);
            editor.InsertText(new Point(120,150)); Check(editor.IsEditingText);
            Find<TextBox>(editor.Surface)!.Text = "IPアドレスを説明します\n192.168.1.1";
            editor.ApplyTextFontSize(56); editor.ApplyColor("#2563EB"); editor.Flush();
            var text = vm.CurrentPage!.Objects.OfType<TextObject>().Single(); Equal(56d,text.FontSize); Equal("#2563EB",text.Color); Equal(120d,text.X);
            Check(text.Text.Contains("192.168.1.1")); Check(!editor.IsEditingText);
            vm.Undo(); Equal(0,vm.CurrentPage.Objects.Count); vm.Redo(); Equal(1,vm.CurrentPage.Objects.Count);
        });
        Run("inline reedit retains ID and cancel preserves original", () =>
        {
            var n = Sample(); var editor = new NoteEditor { Tool = EditorTool.Select }; editor.LoadPage(n.Pages[0],n.Assets);
            var label = editor.Ink.Children.OfType<TextBlock>().Single();
            editor.Ink.Select(new System.Windows.Ink.StrokeCollection(),new[] { label }); editor.EditSelectedText();
            Find<TextBox>(editor.Surface)!.Text = "キャンセルされる編集"; editor.CancelTextEditing();
            Equal(((TextObject)n.Pages[0].Objects[2]).Text,editor.GetObjects().OfType<TextObject>().Single().Text);
            editor.Ink.Select(new System.Windows.Ink.StrokeCollection(),new[] { label }); editor.EditSelectedText();
            Find<TextBox>(editor.Surface)!.Text = "直接編集しました"; editor.CommitTextEditing();
            var text = editor.GetObjects().OfType<TextObject>().Single(); Equal(n.Pages[0].Objects[2].Id,text.Id); Equal("直接編集しました",text.Text);
        });
        Run("empty inline text creates no object", () =>
        {
            var editor = new NoteEditor(); editor.LoadPage(new NotebookPage(),new Dictionary<string,byte[]>());
            editor.InsertText(new Point(20,20)); editor.CommitTextEditing(); Equal(0,editor.GetObjects().Count);
            editor.InsertText(new Point(50,50)); Find<TextBox>(editor.Surface)!.Text="破棄"; editor.CancelTextEditing(); Equal(0,editor.GetObjects().Count);
        });
        Run("selected text formatting, moving, resizing and duplication", () =>
        {
            var n = Sample(); var editor = new NoteEditor { Tool=EditorTool.Select }; editor.LoadPage(n.Pages[0],n.Assets);
            var label = editor.Ink.Children.OfType<TextBlock>().Single(); editor.Ink.Select(new System.Windows.Ink.StrokeCollection(),new[] {label});
            editor.ApplyTextFontSize(72); editor.ApplyColor("#E5484D");
            InkCanvas.SetLeft(label,250); InkCanvas.SetTop(label,220); label.Width=700; label.Height=240;
            var text = editor.GetObjects().OfType<TextObject>().Single(); Equal(250d,text.X); Equal(220d,text.Y); Equal(700d,text.Width); Equal(240d,text.Height); Equal(72d,text.FontSize); Equal("#E5484D",text.Color);
            editor.DuplicateSelection(); var texts=editor.GetObjects().OfType<TextObject>().ToList(); Equal(2,texts.Count); Check(texts.Select(t=>t.Id).Distinct().Count()==2); Equal(274d,texts.Last().X);
        });
        Run("page navigation commits text to its original page", () =>
        {
            var vm = new NotebookViewModel(); vm.AddPage(); vm.CurrentPage=vm.Pages[0];
            var editor = new NoteEditor(); editor.LoadPage(vm.CurrentPage!,vm.Notebook.Assets);
            editor.ObjectsChanged += objects=>vm.ReplaceObjects(objects); vm.PageChanging+=editor.Flush;
            vm.RenderRequested += ()=>editor.LoadPage(vm.CurrentPage!,vm.Notebook.Assets);
            editor.InsertText(new Point(100,100)); Find<TextBox>(editor.Surface)!.Text="1ページ目の文字";
            vm.CurrentPage=vm.Pages[1];
            Equal("1ページ目の文字",vm.Pages[0].Objects.OfType<TextObject>().Single().Text); Equal(0,vm.Pages[1].Objects.Count);
        });
        Run("text formatting persists after save and reload", () =>
        {
            var n = Sample(); var editor = new NoteEditor(); editor.LoadPage(n.Pages[0],n.Assets);
            editor.InsertText(new Point(150,300)); Find<TextBox>(editor.Surface)!.Text="画面に直接入力した日本語"; editor.ApplyTextFontSize(56); editor.ApplyColor("#0D9474"); editor.Flush();
            n.Pages[0].Objects=editor.GetObjects(); var path=Path.Combine(Output,"inline-text.classink"); Store.SaveAsync(n,path).GetAwaiter().GetResult();
            var loaded=Store.LoadAsync(path).GetAwaiter().GetResult(); var text=loaded.Pages[0].Objects.OfType<TextObject>().Single(t=>t.Text.StartsWith("画面")); Equal(56d,text.FontSize); Equal("#0D9474",text.Color);
        });
        Run("cursor anchored zoom has no drift", () =>
        {
            var editor = new NoteEditor { EdgeToEdge=true,WheelZoom=true };
            editor.LoadPage(new NotebookPage { Width=1920,Height=1080 },new Dictionary<string,byte[]>());
            var window=new Window { Content=editor,Width=960,Height=600,WindowStyle=WindowStyle.None,ShowInTaskbar=false,ShowActivated=false,Left=-20000,Top=-20000 };
            try
            {
                window.Show(); window.UpdateLayout(); editor.FitPage(); editor.Scroller.UpdateLayout();
                var pointer=new Point(240,200); var before=editor.Scroller.TranslatePoint(pointer,editor.Surface);
                editor.ZoomAt(editor.Zoom*2,pointer); editor.Scroller.UpdateLayout();
                var after=editor.Scroller.TranslatePoint(pointer,editor.Surface);
                Check(Math.Abs(before.X-after.X)<1 && Math.Abs(before.Y-after.Y)<1);
            }
            finally { window.Close(); }
        });
        Run("arbitrary region selection supports reverse drag and square constraint",()=>
        {
            var limit=new Rect(0,0,800,600);
            Equal(new Rect(50,80,200,120),CanvasRegions.FromDrag(new Point(250,200),new Point(50,80),limit,false));
            foreach(var end in new[] {new Point(450,400),new Point(50,400),new Point(450,100),new Point(50,100)})
            {
                var square=CanvasRegions.FromDrag(new Point(250,250),end,limit,true);
                Equal(square.Width,square.Height); Check(limit.Contains(square));
            }
            var edge=CanvasRegions.FromDrag(new Point(750,550),new Point(1100,900),limit,true);
            Equal(50d,edge.Width); Equal(50d,edge.Height);
        });
        Run("crop maps logical selection through image scaling and offsets",()=>
        {
            var pixels=CanvasRegions.PixelBounds(new Rect(150,225,100,50),new Rect(100,200,400,200),800,400);
            Equal(new Int32Rect(100,50,200,100),pixels);
            var clipped=CanvasRegions.PixelBounds(new Rect(50,150,100,100),new Rect(100,200,400,200),800,400);
            Equal(new Int32Rect(0,0,100,100),clipped);
            Throws<ArgumentException>(()=>CanvasRegions.PixelBounds(new Rect(900,900,50,50),new Rect(100,200,400,200),800,400));
        });
        Run("screen selection works over unannotated background and changes no model",()=>
        {
            var n=Sample(); var editor=new NoteEditor { Tool=EditorTool.Region,AllowBackgroundSelection=false };
            editor.LoadPage(n.Pages[0],n.Assets); var before=JsonSerializer.Serialize(editor.GetObjects(),ModelJson.Options);
            editor.SelectRegion(new Point(120,250),new Point(420,370)); Equal(new Rect(120,250,300,120),editor.SelectedRegion!.Value);
            Equal(before,JsonSerializer.Serialize(editor.GetObjects(),ModelJson.Options));
            var bitmap=CanvasRegions.Crop(NoteEditor.Render(n.Pages[0],n.Assets,96),editor.SelectedRegion.Value,new Rect(0,0,n.Pages[0].Width,n.Pages[0].Height));
            Check(bitmap.PixelWidth is >=300 and <=301); Check(bitmap.PixelHeight is >=120 and <=121);
            editor.Tool=EditorTool.Pen; Check(editor.SelectedRegion is null);
        });
        Run("legacy notebook background is selectable and editable",()=>
        {
            var vm=new NotebookViewModel(); vm.Reset(Sample()); var editor=new NoteEditor { Tool=EditorTool.Select };
            editor.LoadPage(vm.CurrentPage!,vm.Notebook.Assets); editor.ObjectsChanged+=objects=>vm.ReplaceObjects(objects);
            var image=vm.CurrentPage!.Objects.OfType<ImageObject>().Single(); editor.SelectObjects([image.Id]); Equal(1,editor.GetSelectedObjects().Count);
            var view=editor.Ink.Children.OfType<System.Windows.Controls.Image>().Single(); InkCanvas.SetLeft(view,180); editor.Flush();
            Equal(180d,vm.CurrentPage.Objects.OfType<ImageObject>().Single().X); vm.Undo(); Equal(100d,vm.CurrentPage.Objects.OfType<ImageObject>().Single().X);
        });
        Run("image crop has a constrained selection and explicit cancel/apply",()=>
        {
            var n=Sample(); var editor=new NoteEditor(); editor.LoadPage(n.Pages[0],n.Assets);
            Check(!editor.BeginImageCrop()); var image=n.Pages[0].Objects.OfType<ImageObject>().Single(); editor.SelectObjects([image.Id]);
            Check(editor.BeginImageCrop()); editor.SelectRegion(new Point(0,0),new Point(350,350));
            Check(editor.IsCroppingImage); Equal(100d,editor.SelectedRegion!.Value.X); Equal(200d,editor.SelectedRegion.Value.Y);
            editor.CancelImageCrop(); Check(!editor.IsCroppingImage && editor.SelectedRegion is null);
            Equal(image.AssetId,editor.GetObjects().OfType<ImageObject>().Single().AssetId);
            editor.SelectObjects([image.Id]); Check(editor.BeginImageCrop()); editor.SelectRegion(new Point(120,250),new Point(320,400),true);
            Guid? received=null; Rect actual=Rect.Empty; editor.ImageCropRequested+=(id,region)=> { received=id; actual=region; };
            Check(editor.ApplyImageCrop()); Equal(image.Id,received); Equal(actual.Width,actual.Height); Check(!editor.IsCroppingImage);
        });
        Run("cropping preserves independent annotations and undo restores original asset",()=>
        {
            var vm=new NotebookViewModel(); vm.Reset(Sample()); var image=vm.CurrentPage!.Objects.OfType<ImageObject>().Single();
            var annotationIds=vm.CurrentPage.Objects.Where(o=>o is not ImageObject).Select(o=>o.Id).ToArray();
            var source=NoteEditor.Decode(vm.Notebook.Assets[image.AssetId]); var region=new Rect(250,300,450,253);
            var bitmap=CanvasRegions.Crop(source,region,new Rect(image.X,image.Y,image.Width,image.Height));
            vm.CropImage(image.Id,NoteEditor.EncodePng(bitmap),region.X,region.Y,region.Width,region.Height);
            var cropped=vm.CurrentPage.Objects.OfType<ImageObject>().Single(); Equal(image.Id,cropped.Id); Equal(450d,cropped.Width); Check(cropped.AssetId!=image.AssetId);
            Check(annotationIds.SequenceEqual(vm.CurrentPage.Objects.Where(o=>o is not ImageObject).Select(o=>o.Id)));
            vm.Undo(); Equal(image.AssetId,vm.CurrentPage.Objects.OfType<ImageObject>().Single().AssetId);
            Equal(640,NoteEditor.Decode(vm.Notebook.Assets[image.AssetId]).PixelWidth);
            vm.Redo(); Check(vm.CurrentPage.Objects.OfType<ImageObject>().Single().AssetId!=image.AssetId);
            var path=Path.Combine(Output,"cropped.classink"); Store.SaveAsync(vm.Notebook,path).GetAwaiter().GetResult(); var loaded=Store.LoadAsync(path).GetAwaiter().GetResult();
            var saved=loaded.Pages[0].Objects.OfType<ImageObject>().Single(); Equal(cropped.AssetId,saved.AssetId); Equal(bitmap.PixelWidth,NoteEditor.Decode(loaded.Assets[saved.AssetId]).PixelWidth);
        });
        Run("clipboard preserves editable objects, assets and independent paste IDs",()=>
        {
            var source=Sample(); var clipboard=CanvasClipboard.Selection(source,source.Pages[0].Objects);
            var restored=CanvasClipboard.Deserialize(CanvasClipboard.Serialize(clipboard)); Equal(4,restored.Pages[0].Objects.Count); Equal(1,restored.Assets.Count);
            var vm=new NotebookViewModel(); var first=vm.PasteObjects(restored); var second=vm.PasteObjects(restored);
            Equal(8,vm.CurrentPage!.Objects.Count); Check(!first.Intersect(second).Any());
            var images=vm.CurrentPage.Objects.OfType<ImageObject>().ToList(); Check(images[0].AssetId!=images[1].AssetId); Check(images.All(o=>!o.IsBackground));
            Equal(2,vm.CurrentPage.Objects.OfType<TextObject>().Count()); Equal(2,vm.CurrentPage.Objects.OfType<ClassInk.Core.InkStroke>().Count());
            vm.Undo(); Equal(4,vm.CurrentPage.Objects.Count); vm.Undo(); Equal(0,vm.CurrentPage.Objects.Count); vm.Redo(); Equal(4,vm.CurrentPage.Objects.Count);
        });
        Run("clipboard image stays selectable and small snippets are not enlarged",()=>
        {
            var vm=new NotebookViewModel(); var source=Sample(); var image=CanvasClipboard.Image(source.Assets["sample.png"],320,180);
            var ids=vm.PasteObjects(image); Equal(1,ids.Length); var pasted=vm.CurrentPage!.Objects.OfType<ImageObject>().Single(); Equal(320d,pasted.Width); Equal(180d,pasted.Height);
            var editor=new NoteEditor(); editor.LoadPage(vm.CurrentPage,vm.Notebook.Assets); editor.SelectObjects(ids); Equal(1,editor.GetSelectedObjects().Count); Check(editor.BeginImageCrop());
        });
        Run("screen enlargement starts unzoomed with arrow region selection",()=>
        {
            var n=Sample(); var window=new ClassInk.App.Views.ScreenAnnotationWindow(NoteEditor.Decode(n.Assets["sample.png"]));
            try
            {
                Check(!window.StartZoomed); var editor=((Grid)window.Content).Children.OfType<NoteEditor>().Single();
                Equal(EditorTool.Region,editor.Tool); Check(!editor.AllowBackgroundSelection); Equal(System.Windows.Input.Cursors.Arrow,editor.Ink.Cursor);
                Check(window.Title.Contains("画面拡大"));
            }
            finally { window.Close(); }
        });
        Run("malformed clipboard is rejected",()=>
        {
            Throws<InvalidOperationException>(()=>CanvasClipboard.Deserialize("{}"));
            var invalid=CanvasClipboard.Image(Sample().Assets["sample.png"],-1,100);
            Throws<InvalidDataException>(()=>CanvasClipboard.Deserialize(CanvasClipboard.Serialize(invalid)));
        });
        RunLifecycleAndInputTests();
        RunInputIsolationTests();
        RunWritingAndRecoveryTests();
        RunFullScreenSaveTests();
        RunRenderBoundaryTests();
        RunModeSwitchTests();
        RunSelectionDragTests();
        RunTextLayerTests();
        Console.WriteLine($"RESULT: {passed} passed, {failed} failed"); return failed == 0 ? 0 : 1;
    }
    private static Notebook Sample()
    {
        var visual = new DrawingVisual(); using (var d = visual.RenderOpen()) { d.DrawRectangle(Brushes.AliceBlue,null,new Rect(0,0,640,360)); d.DrawRectangle(Brushes.LightSteelBlue,null,new Rect(30,30,580,60)); }
        var image = new RenderTargetBitmap(640,360,96,96,PixelFormats.Pbgra32); image.Render(visual);
        var n = new Notebook { Title = "ClassInk 動作確認" }; n.Assets["sample.png"] = NoteEditor.EncodePng(image);
        n.Pages[0].Background = BackgroundKind.Grid;
        n.Pages[0].Objects = [new ImageObject { AssetId="sample.png",X=100,Y=200,Width=900,Height=506,IsBackground=true,ZIndex=0 },
            new ClassInk.Core.InkStroke { Color="#E5484D",Thickness=5,Points=[new(160,380,.3f),new(440,470,.8f),new(800,370,.5f)],ZIndex=1 },
            new TextObject { X=100,Y=70,Width=1100,Height=100,Text="ネットワークの授業 — パケットの流れ",FontSize=36,ZIndex=2 },
            new ShapeObject { X=500,Y=540,Width=260,Height=110,Kind=ShapeKind.Arrow,Color="#2563EB",Thickness=4,ZIndex=3 }];
        n.Pages.Add(new NotebookPage { Title="16:9",Width=1280,Height=720,Background=BackgroundKind.Dots,Objects=[new TextObject { X=100,Y=100,Width=900,Height=100,Text="2ページ目：日本語の表示を確認",FontSize=36 }] });
        n.Pages.Add(new NotebookPage { Title="A4 横",Width=297/25.4*96,Height=210/25.4*96,Background=BackgroundKind.Ruled }); return n;
    }
    private static void Run(string name,Action action) { try { action(); passed++; Console.WriteLine("PASS " + name); } catch(Exception e) { failed++; Console.WriteLine("FAIL " + name + ": " + e); } }
    private static void Check(bool condition) { if (!condition) throw new InvalidOperationException("assertion failed"); }
    private static void Equal<T>(T expected,T actual) { if (!EqualityComparer<T>.Default.Equals(expected,actual)) throw new InvalidOperationException($"expected {expected}; actual {actual}"); }
    private static void Throws<T>(Action action) where T:Exception { try { action(); } catch(T) { return; } throw new InvalidOperationException("expected " + typeof(T).Name); }
    private static T? Find<T>(DependencyObject parent) where T:DependencyObject
    {
        if (parent is T match) return match;
        for (var i=0;i<VisualTreeHelper.GetChildrenCount(parent);i++) if (Find<T>(VisualTreeHelper.GetChild(parent,i)) is { } child) return child;
        return null;
    }
}
