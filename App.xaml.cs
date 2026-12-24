using System.Windows;
using WEVG.Cli;
using WEVG.Recording;

namespace WEVG;

public partial class App : Application
{
    /// <summary>With no arguments, the window. With a command (see WEVG --help), no window at all.</summary>
    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (!CliOptions.IsCli(e.Args))
        {
            MainWindow = new MainWindow();
            MainWindow.Show();
            _ = Task.Run(PutBack.AtStart);
            return;
        }
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        int code = (int)ExitCode.Failed;
        try { code = await Task.Run(() => { PutBack.AtStart(); return new CliRunner().RunAsync(e.Args); }); }
        catch { /* couldn't even open its output: there's nobody to tell, and the exit code says it failed */ }
        finally { Shutdown(code); }
    }
}
