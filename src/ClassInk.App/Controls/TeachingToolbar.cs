using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace ClassInk.App.Controls;

// The same visible tools are used over a captured desktop and over a notebook presentation.
internal sealed class TeachingToolbar : Border
{
    private readonly WrapPanel buttons = new() { HorizontalAlignment = HorizontalAlignment.Center };
    private readonly Dictionary<EditorTool, Button> toolButtons = [];
    private readonly ComboBox fontSize = new() { Width = 68, IsEditable = false, ToolTip = "文字サイズ" };
    private bool synchronizing;
    public TeachingToolbar(NoteEditor editor, bool screenSelection = false)
    {
        CornerRadius = new CornerRadius(12); Padding = new Thickness(7); Margin = new Thickness(16);
        HorizontalAlignment = HorizontalAlignment.Center; VerticalAlignment = VerticalAlignment.Bottom; MaxWidth = 1160;
        SetResourceReference(BackgroundProperty, "PanelBrush"); BorderBrush = Brushes.SlateGray; BorderThickness = new Thickness(1);
        Child = buttons;
        foreach (var (tool, label) in new[] { (screenSelection ? EditorTool.Region : EditorTool.Select,screenSelection ? "範囲選択 V" : "選択 V"), (EditorTool.Pen,"ペン P"), (EditorTool.Highlighter,"蛍光 H"), (EditorTool.Eraser,"消去 E"), (EditorTool.Text,"文字 T"), (EditorTool.Pan,"移動") })
        {
            var button = Add(label, () => editor.Tool = tool); toolButtons[tool] = button;
        }
        if (screenSelection) toolButtons[EditorTool.Select] = Add("注釈を選択",()=>editor.Tool=EditorTool.Select,"手書き・文字・図形を選んで編集");
        foreach (var color in new[] { "#243246", "#E5484D", "#2563EB", "#F4C93F" })
        {
            var button = Add("", () => editor.ApplyColor(color)); button.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
            button.Width = 25; button.Height = 25; button.Padding = new Thickness(0); button.ToolTip = "文字・線の色 " + color;
        }
        var shapes = new ComboBox { Width = 68, ToolTip = "図形を選んでドラッグ" };
        foreach (var (label, tool) in new[] { ("図形", (EditorTool?)null), ("矢印", EditorTool.Arrow), ("直線", EditorTool.Line), ("矩形", EditorTool.Rectangle), ("円", EditorTool.Ellipse) })
            shapes.Items.Add(new ComboBoxItem { Content = label, Tag = tool });
        shapes.SelectedIndex = 0;
        shapes.SelectionChanged += (_, _) => { if (shapes.SelectedItem is ComboBoxItem { Tag: EditorTool value }) editor.Tool = value; };
        buttons.Children.Add(shapes);
        foreach (var size in new[] { 24d, 32, 40, 56, 72 }) fontSize.Items.Add(size);
        fontSize.SelectedItem = editor.TextFontSize;
        fontSize.SelectionChanged += (_, _) => { if (!synchronizing && fontSize.SelectedItem is double size) editor.ApplyTextFontSize(size); };
        buttons.Children.Add(fontSize);
        var width = new ComboBox { Width=64,ToolTip="ペンの太さ" };
        foreach(var size in new[] {3d,5,8,12}) width.Items.Add(size);
        width.SelectedItem=editor.PenWidth;
        width.SelectionChanged+=(_,_)=> { if(width.SelectedItem is double size) { editor.PenWidth=size; editor.UpdateTool(); } };
        buttons.Children.Add(width);
        editor.TextStyleChanged += size => { synchronizing = true; if (!fontSize.Items.Contains(size)) fontSize.Items.Add(size); fontSize.SelectedItem = size; synchronizing = false; };
        editor.ToolChanged += HighlightTool; HighlightTool(editor.Tool);
    }
    public Button Add(string label, Action action, string? tip = null)
    {
        var button = new Button { Content = label, Padding = new Thickness(8,7,8,7), Margin = new Thickness(2), ToolTip = tip, Focusable = false };
        button.Click += (_, _) => action(); buttons.Children.Add(button); return button;
    }
    private void HighlightTool(EditorTool selected)
    {
        foreach (var (tool, button) in toolButtons)
        {
            button.BorderBrush = tool == selected ? Brushes.DodgerBlue : Brushes.Transparent;
            button.FontWeight = tool == selected ? FontWeights.Bold : FontWeights.Normal;
        }
    }
}
