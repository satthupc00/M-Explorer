using Velopack;

namespace MExplorer;

static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        VelopackApp.Build().Run();

        string? smokeDir = null, openPath = null;
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--smoke" && i + 1 < args.Length) smokeDir = args[++i];
            else if (!args[i].StartsWith("--")) openPath = args[i];
        }
        if (smokeDir != null) Log.Dir = smokeDir;

        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => Log.Write("UI exception: " + e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log.Write("Fatal: " + e.ExceptionObject);

        ApplicationConfiguration.Initialize();
        Shell.AllowDarkMode();
        Application.Run(new MainForm(openPath, smokeDir));
    }
}
