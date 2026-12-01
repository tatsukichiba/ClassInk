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
        var panel = new StackPanel { Margin = new Thickness(12) };
        panel.Children.Add(new TextBlock { Text = ink is null ? "PC操作中 · ノートと注釈は保持しています" : "PC操作中 · 注釈の下のアプリを操作できます", FontWeight = FontWeights.Bold });
        var buttons = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) }; panel.Children.Add(buttons);
        resumeButton = new Button { Content = resumeLabel }; buttons.Children.Add(resumeButton);
        var exit = new Button { Content = "終了" }; buttons.Children.Add(exit);
        resumeButton.Click += async (_, _) => await ResumeAsync();
        exit.Click += (_, _) => pausedWindow.Close();
        controls.Content = panel;
        panel.MouseLeftButtonDown += (_, e) => { if (e.OriginalSource is TextBlock) controls.DragMove(); };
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
