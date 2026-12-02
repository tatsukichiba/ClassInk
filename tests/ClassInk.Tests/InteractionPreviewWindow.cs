using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Input;
using ClassInk.App.Controls;
using ClassInk.App.ViewModels;
using ClassInk.App.Views;
using ClassInk.Core;
using ClassInk.Windows;

namespace ClassInk.Tests;

// An isolated, disposable editor session; no user settings, notes, autosave or global keys are touched.
internal sealed class InteractionPreviewWindow : Window
{
    public InteractionPreviewWindow(Notebook notebook)
    {
        Title = "ClassInk — 操作検証（ユーザーノートとは独立）"; Width = 1250; Height = 820;
        var vm = new NotebookViewModel(); vm.Reset(notebook);
        var editor = new NoteEditor { Tool = EditorTool.Select };
        var root = new DockPanel(); Content = root;
        var tools = new WrapPanel(); DockPanel.SetDock(tools,Dock.Top); root.Children.Add(tools);
        var status = new TextBlock { Margin = new Thickness(14) }; DockPanel.SetDock(status,Dock.Bottom); root.Children.Add(status); root.Children.Add(editor);
        PresentationWindow? projection = null;
        void Button(string label, Action action) { var button = new Button { Content = label }; button.Click += (_,_)=>action(); tools.Children.Add(button); }
        Button("選択",()=>editor.Tool=EditorTool.Select); Button("文字",()=>editor.Tool=EditorTool.Text); Button("ペン",()=>editor.Tool=EditorTool.Pen);
        Button("文字56",()=>editor.ApplyTextFontSize(56)); Button("赤",()=>editor.ApplyColor("#E5484D")); Button("Undo",vm.Undo); Button("Redo",vm.Redo);
        void Paste()
        {
            editor.Flush(); if(CanvasClipboard.Read() is not { } clip) return;
            var ids=vm.PasteObjects(clip); editor.Tool=EditorTool.Select; editor.SelectObjects(ids);
        }
        Button("貼り付け Ctrl+V",Paste);
        editor.CopyRequested += () => CanvasClipboard.CopyFromEditor(editor,vm.Notebook,vm.CurrentPage!);
        editor.PasteRequested += Paste; editor.UndoRequested += vm.Undo; editor.RedoRequested += vm.Redo;
        Button("トリミング",()=> { editor.BeginImageCrop(); status.Text="残す範囲をドラッグ → Enterで確定 / Escで取消"; editor.Focus(); });
        Button("切取を確定",()=>editor.ApplyImageCrop());
        editor.ImageCropRequested+=(id,region)=>
        {
            var image=vm.CurrentPage!.Objects.OfType<ImageObject>().Single(o=>o.Id==id);
            var crop=CanvasRegions.CropImage(image,vm.Notebook.Assets[image.AssetId],region);
            vm.CropImage(id,crop.Bytes,crop.Bounds.X,crop.Bounds.Y,crop.Bounds.Width,crop.Bounds.Height); editor.SelectObjects([id]);
        };
        Button("画面拡大を確認",()=>
        {
            editor.Flush();
            var screen = new ScreenAnnotationWindow(NoteEditor.Render(vm.CurrentPage!,vm.Notebook.Assets,96)) { WindowState=WindowState.Maximized };
            DesktopInteractionSession? desktop = null;
            screen.DesktopOperationRequested += () =>
            {
                if (desktop is not null) return;
                var session = new DesktopInteractionSession(screen,DisplayService.AtCursor(),screen.CreateDesktopInk(),
                    async display =>
                    {
                        var updated = await Task.Run(() => DisplayService.Capture(display));
                        if (desktop is not null) screen.UpdateCapture(updated);
                    },"書き込みへ戻る");
                desktop = session; session.Finished += () => desktop = null;
                session.Start(new System.Windows.Interop.WindowInteropHelper(this).Handle);
            };
            screen.Closed += (_,_) => desktop?.Dispose();
            screen.SendRequested += transfer =>
            {
                if(transfer.Flattened && !transfer.NewPage)
                {
                    var ids=vm.PasteObjects(CanvasClipboard.Image(transfer.Background,transfer.Width,transfer.Height)); editor.SelectObjects(ids);
                }
                else vm.ImportCapture(transfer.Background,transfer.Width,transfer.Height,transfer.Annotations,transfer.NewPage,transfer.Flattened);
                screen.Close();
            };
            screen.Show();
        });
        Button("ノート全画面を確認",()=>
        {
            editor.Flush(); projection = new PresentationWindow(vm) { WindowState=WindowState.Maximized };
            projection.Closed += (_,_)=> { projection=null; editor.LoadPage(vm.CurrentPage!,vm.Notebook.Assets); }; projection.Show();
        });
        editor.ObjectsChanged += objects=>vm.ReplaceObjects(objects);
        vm.PageChanging += ()=> { if (projection is null) editor.Flush(); };
        vm.RenderRequested += ()=>editor.LoadPage(vm.CurrentPage!,vm.Notebook.Assets);
        vm.Edited += ()=>status.Text=$"{vm.CurrentPage!.Objects.Count} オブジェクト · 直接入力 → Ctrl+Enterで確定 → ダブルクリックで再編集 → 選択枠で移動・サイズ変更";
        Loaded += (_,_)=> { editor.LoadPage(vm.CurrentPage!,vm.Notebook.Assets); editor.FitPage(); };
        PreviewKeyDown+=(_,e)=> { if(!editor.IsEditingText && Keyboard.Modifiers==ModifierKeys.Control && e.Key==Key.V) { Paste(); e.Handled=true; } };
    }
}
