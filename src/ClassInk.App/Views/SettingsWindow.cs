using System.Windows;
using System.Windows.Controls;
using ClassInk.Core;
using ClassInk.Windows;

namespace ClassInk.App.Views;

public sealed class SettingsWindow : Window
{
    public ApplicationSettings Settings { get; }
    public SettingsWindow(ApplicationSettings current)
    {
        Settings = ModelJson.Clone(current);
        Title = "ClassInk の設定"; Width = 580; Height = 620; ResizeMode = ResizeMode.NoResize; WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var panel = new StackPanel { Margin = new Thickness(28) }; Content = panel;
        panel.Children.Add(new TextBlock { Text = "表示とショートカット", FontSize = 22, FontWeight = FontWeights.Bold, Margin = new Thickness(0,0,0,20) });
        var dark = new CheckBox { Content = "ダークテーマ", IsChecked = current.DarkTheme, Margin = new Thickness(0,0,0,18) }; panel.Children.Add(dark);
        ComboBox DisplayPicker(string label, string id, string automatic)
        {
            panel.Children.Add(new TextBlock { Text = label });
            var picker = new ComboBox { DisplayMemberPath = "Content", SelectedValuePath = "Tag", Margin = new Thickness(0,5,0,14) };
            picker.Items.Add(new ComboBoxItem { Content = automatic, Tag = "" });
            foreach (var d in DisplayService.GetDisplays()) picker.Items.Add(new ComboBoxItem { Content = d.Label, Tag = d.DeviceName });
            picker.SelectedValue = id; if (picker.SelectedIndex < 0) picker.SelectedIndex = 0;
            panel.Children.Add(picker); return picker;
        }
        var capture = DisplayPicker("キャプチャ対象", current.CaptureDisplay, "マウスカーソルがあるディスプレイ");
        var projection = DisplayPicker("ノートの全画面表示先", current.PresentationDisplay, "マウスカーソルがあるディスプレイ");
        var labels = new[] { "画面拡大", "即時キャプチャ", "ノートを表示", "ノート全画面の切り替え" };
        var inputs = new List<TextBox>();
        for (var i=0; i<4; i++)
        {
            var row = new DockPanel { Margin = new Thickness(0,3,0,3) };
            row.Children.Add(new TextBlock { Text = labels[i], Width = 155, VerticalAlignment = VerticalAlignment.Center });
            var input = new TextBox { Text = current.Hotkeys[i] }; inputs.Add(input); row.Children.Add(input); panel.Children.Add(row);
        }
        panel.Children.Add(new TextBlock { Text = "例: Ctrl+Alt+D1、Ctrl+Shift+F8\n登録時に他のアプリとの競合を確認します。", Margin = new Thickness(0,12,0,10), Opacity = .7 });
        var save = new Button { Content = "設定を保存", HorizontalAlignment = HorizontalAlignment.Right, IsDefault = true }; panel.Children.Add(save);
        save.Click += (_, _) => { Settings.DarkTheme = dark.IsChecked == true; Settings.CaptureDisplay = (string)capture.SelectedValue; Settings.PresentationDisplay = (string)projection.SelectedValue; Settings.Hotkeys = inputs.Select(t => t.Text.Trim()).ToArray(); DialogResult = true; };
    }
}
