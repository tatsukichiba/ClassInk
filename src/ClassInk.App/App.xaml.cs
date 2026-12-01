using System.Threading;
using System.Windows;

namespace ClassInk.App;

public partial class App : Application
{
    private Mutex? instance;
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        instance = new Mutex(true, "Local\\ClassInk.Desktop", out var created);
        if (!created) { MessageBox.Show("ClassInkは既に起動しています。Ctrl + Alt + 3でノート画面を表示できます。", "ClassInk"); Shutdown(); return; }
        var window = new MainWindow(); MainWindow = window; window.Show();
    }
    protected override void OnExit(ExitEventArgs e) { instance?.Dispose(); base.OnExit(e); }
}
