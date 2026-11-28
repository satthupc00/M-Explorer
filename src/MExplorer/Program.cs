using Velopack;

namespace MExplorer;

static class Program
{
    static bool _firstRun;

    [STAThread]
    static void Main(string[] args)
    {
        VelopackApp.Build()
            .OnFirstRun(_ => _firstRun = true)
            .OnBeforeUninstallFastCallback(_ => { try { App.Injector = new Injector(); App.Uninstall(); } catch { } })
            .Run();

        string command = "--background";
        string? openPath = null;
        for (int i = 0; i < args.Length; i++)
        {
            var a = args[i];
            if (a == "--smoke" && i + 1 < args.Length) App.SmokeDir = args[++i];
            else if (a is "--settings" or "--shortcuts" or "--whatsnew" or "--check-update" or "--background" or "--quit") command = a;
            else if (!a.StartsWith("--")) openPath = a;
        }
        if (App.SmokeDir != null) Log.Dir = App.SmokeDir;

        // Bản 1.x có thể đã chuyển Win+E / mở thư mục sang MExplorer → trả về cho Explorer gốc trước tiên
        LegacyIntegration.Remove();
        if (openPath != null) { App.OpenInExplorer(openPath); command = "--background"; }

        if (!SingleInstance.TryBecomePrimary())
        {
            if (SingleInstance.Send(command)) return;
        }

        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => Log.Write("UI exception: " + e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log.Write("Fatal: " + e.ExceptionObject);
        ApplicationConfiguration.Initialize();

        App.WriteHostInfo();
        App.ApplyStartup();
        App.MigrateFromV1();
        App.Updater = new Updater();
        App.Injector = new Injector();

        var host = new Form { ShowInTaskbar = false, FormBorderStyle = FormBorderStyle.None, Opacity = 0, Size = new Size(1, 1), StartPosition = FormStartPosition.Manual, Location = new Point(-32000, -32000) };
        _ = host.Handle;
        App.Host = host;

        App.Injector.Start();
        SingleInstance.Listen(cmd => { try { host.BeginInvoke(() => Run(cmd)); } catch { } });

        // kiểm tra cập nhật lúc mở và mỗi 6 giờ
        _ = App.Updater.CheckAsync();
        var updTimer = new System.Windows.Forms.Timer { Interval = 6 * 3600 * 1000 };
        updTimer.Tick += (_, _) => _ = App.Updater.CheckAsync();
        updTimer.Start();

        // lần đầu cài / vừa lên bản mới → mở Cài đặt + What's new
        bool newVersion = App.GetStr("SeenVersion") != App.Version;
        if (App.SmokeDir == null)
        {
            if (_firstRun) command = "--settings";
            else if (newVersion && command == "--background") command = "--whatsnew";
            App.SetStr("SeenVersion", App.Version);
        }
        Log.Write($"HOST READY v{App.Version} command={command}");
        if (command != "--background") host.BeginInvoke(() => Run(command));

        if (App.SmokeDir != null)
        {
            // tự kiểm tra khi build: chạy tối đa 4 phút rồi thoát
            var t = new System.Windows.Forms.Timer { Interval = 240000 };
            t.Tick += (_, _) => Application.ExitThread();
            t.Start();
        }

        Application.Run();
        App.Injector.Stop();
    }

    /// Lệnh từ add-on trong Explorer / lần mở app thứ hai.
    public static void Run(string command)
    {
        switch (command)
        {
            case "--settings": SettingsForm.Open(null); break;
            case "--shortcuts": SettingsForm.Open("shortcuts"); break;
            case "--whatsnew": SettingsForm.Open("whatsnew"); break;
            case "--check-update": SettingsForm.Open("update"); break;
            case "--quit": Quit(); break;
        }
    }

    public static void Quit()
    {
        App.Injector.DetachAll();
        App.Injector.Stop();
        Application.ExitThread();
    }
}
