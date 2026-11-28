using Velopack;

namespace MExplorer;

static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        // Khi gỡ app: trả Win+E và "Mở trong cửa sổ mới" về cho Explorer của Windows
        VelopackApp.Build().OnBeforeUninstallFastCallback(_ => ShellIntegration.Apply(false, false, false)).Run();

        string? smokeDir = null, openPath = null;
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--smoke" && i + 1 < args.Length) smokeDir = args[++i];
            else if (args[i] == "--variant" && i + 1 < args.Length) App.Variant = args[++i];
            else if (args[i] == "--probe") App.Probe = true;
            else if (!args[i].StartsWith("--")) openPath = args[i];
        }
        if (smokeDir != null) { Log.Dir = smokeDir; App.SmokeDir = smokeDir; }
        else if (!SingleInstance.TryBecomePrimary() && SingleInstance.SendToPrimary(openPath ?? "")) return;

        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => Log.Write("UI exception: " + e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log.Write("Fatal: " + e.ExceptionObject);

        ApplicationConfiguration.Initialize();
        App.Settings = Settings.Load();
        App.Updater = new Updater();
        Shell.SetAppMode(App.Dark);

        var first = new MainForm(null);
        first.RestoreSession(openPath);
        first.Show();

        if (smokeDir == null)
        {
            ShellIntegration.Apply(App.Settings.WinE, App.Settings.NewWindowAsTab, App.Settings.OpenFolders);
            SingleInstance.Listen(path =>
            {
                var w = App.Current;
                if (w != null && w.IsHandleCreated) w.BeginInvoke(() => (App.Current ?? w).OpenExternal(path));
            });
        }
        // Chuẩn bị sẵn 1 cửa sổ ẩn để lần tách tab đầu tiên không bị khựng
        var spareTimer = new System.Windows.Forms.Timer { Interval = 2500 };
        spareTimer.Tick += (_, _) => { spareTimer.Stop(); spareTimer.Dispose(); App.PrepareSpare(); };
        spareTimer.Start();

        Microsoft.Win32.SystemEvents.UserPreferenceChanged += (_, e) =>
        {
            if (e.Category == Microsoft.Win32.UserPreferenceCategory.General && App.Settings.Theme == "system") App.Current?.BeginInvoke(App.ApplyTheme);
        };
        Application.Run();
    }
}
