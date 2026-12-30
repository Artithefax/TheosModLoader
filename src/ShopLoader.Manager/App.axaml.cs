using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;

namespace ShopLoader.Manager
{
    public partial class App : Application
    {
        public static string[] StartArgs = new string[0];

        public override void Initialize() => AvaloniaXamlLoader.Load(this);

        public override void OnFrameworkInitializationCompleted()
        {
            if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
                desktop.MainWindow = new MainWindow(StartArgs);
            base.OnFrameworkInitializationCompleted();
        }
    }
}
