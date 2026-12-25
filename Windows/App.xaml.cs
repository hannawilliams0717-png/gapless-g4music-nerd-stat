using Microsoft.UI.Xaml;
namespace Gapless;
public partial class App : Application {
    Window? window;
    public App() {
        InitializeComponent();
        UnhandledException += (_,e) => File.WriteAllText(Path.Combine(Path.GetTempPath(),"Gapless-error.txt"),e.Exception.ToString());
    }
    protected override void OnLaunched(LaunchActivatedEventArgs args) {
        window = new MainWindow();
        window.Activate();
    }
}
