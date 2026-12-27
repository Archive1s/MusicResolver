using System.Windows;
using MusicResolver.UI;

namespace MusicResolver;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        // An optional Spotify link on the command line opens straight away.
        new MainWindow(e.Args.FirstOrDefault()).Show();
    }
}
