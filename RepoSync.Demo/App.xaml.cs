namespace RepoSync;

public partial class App : System.Windows.Application
{
    protected override void OnStartup(System.Windows.StartupEventArgs e)
    {
        base.OnStartup(e);
        // A helper start (finishing an upgrade) shows nothing and exits; a restart start waits for the old instance, then opens normally.
        if (AppRunner.HandleStartup(e.Args)) { Shutdown(); return; }
        new MainWindow().Show();
    }
}
