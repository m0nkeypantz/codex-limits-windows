namespace CodexLimits.Windows;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        ApplicationConfiguration.Initialize();
        var startedWithWindows = Environment.GetCommandLineArgs()
            .Skip(1)
            .Any(argument => argument.Equals("--startup", StringComparison.OrdinalIgnoreCase));
        Application.Run(new TrayApplicationContext(showDashboardOnLaunch: !startedWithWindows));
    }
}
