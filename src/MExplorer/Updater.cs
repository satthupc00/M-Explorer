using Velopack;
using Velopack.Sources;

namespace MExplorer;

/// Tự cập nhật qua GitHub Releases (Velopack).
public sealed class Updater
{
    public const string RepoUrl = "https://github.com/satthupc00/M-Explorer";
    // idle | checking | latest | available | downloading | error | dev
    public string Status { get; private set; } = "idle";
    public string NewVersion { get; private set; } = "";
    public int Progress { get; private set; }
    public event Action? Changed;

    readonly UpdateManager? _mgr;
    UpdateInfo? _info;

    public Updater()
    {
        try { _mgr = new UpdateManager(new GithubSource(RepoUrl, null, false)); }
        catch (Exception ex) { Log.Write("Updater: " + ex.Message); }
    }

    public string CurrentVersion
    {
        get
        {
            try { if (_mgr is { IsInstalled: true, CurrentVersion: not null }) return _mgr.CurrentVersion.ToString(); } catch { }
            var v = typeof(Updater).Assembly.GetName().Version;
            return v == null ? "1.0.0" : $"{v.Major}.{v.Minor}.{v.Build}";
        }
    }

    void Set(string s)
    {
        Status = s;
        // add-on trong Explorer đọc trạng thái này để hiện chấm xanh trên logo
        if (s is "latest" or "available" or "dev") { App.SetStr("UpdateStatus", s); App.SetStr("NewVersion", NewVersion); }
        Changed?.Invoke();
    }

    public async Task CheckAsync()
    {
        if (Status is "checking" or "downloading") return;
        if (_mgr == null || !_mgr.IsInstalled) { Set("dev"); return; }
        Set("checking");
        try
        {
            _info = await _mgr.CheckForUpdatesAsync();
            if (_info == null) { Set("latest"); return; }
            NewVersion = _info.TargetFullRelease.Version.ToString();
            Set("available");
        }
        catch (Exception ex) { Log.Write("Update check: " + ex.Message); Set("error"); }
    }

    public async Task ApplyAsync()
    {
        if (_mgr == null || _info == null || Status != "available") return;
        Set("downloading");
        try
        {
            await _mgr.DownloadUpdatesAsync(_info, p => { Progress = p; Changed?.Invoke(); });
            _mgr.ApplyUpdatesAndRestart(_info);
        }
        catch (Exception ex) { Log.Write("Update apply: " + ex.Message); Set("error"); }
    }
}
