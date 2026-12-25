using Microsoft.UI.Xaml;
namespace Gapless;
public partial class App : Application {
    Window? window;
    public App() {
        InitializeComponent();
        UnhandledException += (_,e) => File.WriteAllText(Path.Combine(Path.GetTempPath(),"Gapless-error.txt"),e.Exception.ToString());
    }
    protected override void OnLaunched(LaunchActivatedEventArgs args) {
        try { window = new MainWindow(); } catch(Exception ex) { File.WriteAllText(Path.Combine(Path.GetTempPath(),"Gapless-error.txt"),ex.ToString()); throw; }
        window.Activate();
    }
}
