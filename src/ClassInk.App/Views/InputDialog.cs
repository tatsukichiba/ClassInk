using System.Windows;
using System.Windows.Controls;

namespace ClassInk.App.Views;

public static class InputDialog
{
    public static string? Ask(Window? owner, string title, string prompt, string initial)
    {
        var window = new Window { Title = title, Width = 500, Height = 250, WindowStartupLocation = WindowStartupLocation.CenterOwner, Owner = owner, ResizeMode = ResizeMode.NoResize };
        var panel = new StackPanel { Margin = new Thickness(24) }; window.Content = panel;
        panel.Children.Add(new TextBlock { Text = prompt, Margin = new Thickness(0,0,0,12) });
        var text = new TextBox { Text = initial, MinHeight = 72, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MaxLength = 1000 }; panel.Children.Add(text);
        var ok = new Button { Content = "決定", IsDefault = true, HorizontalAlignment = HorizontalAlignment.Right, MinWidth = 90, Margin = new Thickness(0,16,0,0) }; panel.Children.Add(ok);
        ok.Click += (_, _) => window.DialogResult = true; window.Loaded += (_, _) => { text.Focus(); text.SelectAll(); };
        return window.ShowDialog() == true ? text.Text : null;
    }
}
