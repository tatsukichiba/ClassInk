using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ClassInk.Windows;

namespace ClassInk.App.Views;

internal sealed class DesktopInteractionSession : IDisposable
{
    private readonly Window pausedWindow;
    private readonly DisplayInfo display;
    private readonly Func<DisplayInfo, Task>? refresh;
    private readonly Window controls;
    private readonly Window? inkOverlay;
    private readonly Button resumeButton;
    private bool disposed;
    private bool resuming;
    private bool controlsClosed;
    public event Action? Finished;
    internal Window? InkOverlay => inkOverlay;
    internal Window Controls => controls;

    public DesktopInteractionSession(Window pausedWindow, DisplayInfo display, BitmapSource? ink,
        Func<DisplayInfo, Task>? refresh, string resumeLabel)
    {
        this.pausedWindow = pausedWindow; this.display = display; this.refresh = refresh;
        pausedWindow.Closed += OnPausedWindowClosed;
        if (ink is not null)
        {
            inkOverlay = new Window { Title = "ClassInk — PC操作中の注釈", WindowStyle = WindowStyle.None,
                AllowsTransparency = true, Background = Brushes.Transparent, ResizeMode = ResizeMode.NoResize,
                ShowInTaskbar = false, ShowActivated = false, Topmost = true, Focusable = false,
                Content = new Image { Source = ink, Stretch = Stretch.Fill, IsHitTestVisible = false } };
            inkOverlay.SourceInitialized += (_, _) => DisplayService.EnableInputPassthrough(inkOverlay);
        }
        controls = new Window { Title = "ClassInk — PC操作", Width = 500, SizeToContent = SizeToContent.Height,
            WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false,
            ShowActivated = false, Topmost = true };
        var panel = new StackPanel { Margin = new Thickness(8) };
        var header = new DockPanel(); panel.Children.Add(header);
        var fold = new Button { Content = "小さく", Padding = new Thickness(8,2,8,2), ToolTip = "操作パネルを折りたたむ" };
        DockPanel.SetDock(fold, Dock.Right); header.Children.Add(fold);
        var title = new TextBlock { Text = "PC操作中 · ドラッグで移動", FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center };
        header.Children.Add(title);
        resumeButton = new Button { Content = resumeLabel }; panel.Children.Add(resumeButton);
        var details = new StackPanel(); panel.Children.Add(details);
        details.Children.Add(new TextBlock { Text = ink is null ? "ノートと注釈は保持しています" : "注釈の下のアプリを操作できます", Margin = new Thickness(4), TextWrapping = TextWrapping.Wrap });
        var buttons = new WrapPanel(); details.Children.Add(buttons);
        if (inkOverlay is not null)
        {
            var toggleInk = new Button { Content = "注釈を一時非表示", ToolTip = "見づらいときだけ隠します。注釈は削除しません" }; buttons.Children.Add(toggleInk);
            toggleInk.Click += (_, _) =>
            {
                if (disposed || resuming) return;
                inkOverlay.Opacity = inkOverlay.Opacity == 0 ? 1 : 0;
                toggleInk.Content = inkOverlay.Opacity == 0 ? "注釈を再表示" : "注釈を一時非表示";
            };
        }
        var exit = new Button { Content = "終了" }; buttons.Children.Add(exit);
        var compact = false;
        fold.Click += (_, _) =>
        {
            compact = !compact; details.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
            controls.Width = compact ? 300 : 500;
            title.Text = compact ? "PC操作中" : "PC操作中 · ドラッグで移動";
            fold.Content = compact ? "詳しく" : "小さく";
            fold.ToolTip = compact ? "操作パネルを広げる" : "操作パネルを折りたたむ";
            resumeButton.Content = compact ? resumeLabel.Split("  ")[0] : resumeLabel;
        };
        resumeButton.Click += async (_, _) => await ResumeAsync();
        exit.Click += (_, _) => pausedWindow.Close();
        controls.Content = panel;
        title.MouseLeftButtonDown += (_, e) => { controls.DragMove(); e.Handled = true; };
        controls.Closed += (_, _) => { controlsClosed = true; if (!disposed) pausedWindow.Close(); };
        controls.PreviewKeyDown += async (_, e) =>
        {
            if (e.Key == Key.Escape) { pausedWindow.Close(); e.Handled = true; }
            else if (e.Key == Key.F4) { await ResumeAsync(); e.Handled = true; }
        };
    }
    public void Start(IntPtr previousApplication)
    {
        pausedWindow.Hide();
        if (inkOverlay is not null) { inkOverlay.Show(); DisplayService.PlaceWindow(inkOverlay, display); }
        controls.Show(); DisplayService.PlaceControls(controls, display);
        DisplayService.RestoreForegroundWindow(previousApplication);
    }
    public async Task ResumeAsync()
    {
        if (disposed || resuming) return;
        resuming = true; resumeButton.IsEnabled = false;
        controls.Hide(); inkOverlay?.Hide();
        Exception? failure = null;
        var target = display;
        try
        {
            target = DisplayService.GetDisplays().FirstOrDefault(d => d.DeviceName == display.DeviceName) ?? DisplayService.AtCursor();
            if (refresh is not null)
            {
                // Neither the controls nor the old annotation layer should be burned into the new capture.
                await Task.Delay(180);
                if (disposed) return;
                await refresh(target);
            }
        }
        catch (Exception error) { failure = error; }
        if (disposed) return;
        Dispose();
        pausedWindow.Show(); DisplayService.PlaceWindow(pausedWindow, target); pausedWindow.Activate();
        if (failure is not null) MessageBox.Show(pausedWindow, "画面を更新できなかったため、前の画面に戻りました。\n" + failure.Message, "ClassInk", MessageBoxButton.OK, MessageBoxImage.Warning);
    }
    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        pausedWindow.Closed -= OnPausedWindowClosed;
        inkOverlay?.Close();
        if (!controlsClosed) controls.Close();
        Finished?.Invoke();
    }
    private void OnPausedWindowClosed(object? sender, EventArgs e) => Dispose();
}
