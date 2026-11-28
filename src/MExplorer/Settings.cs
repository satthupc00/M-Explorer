using System.Text.Json;

namespace MExplorer;

public sealed class Bookmark { public string Name { get; set; } = ""; public string Path { get; set; } = ""; }

public sealed class Settings
{
    public int X { get; set; } = int.MinValue;
    public int Y { get; set; } = int.MinValue;
    public int W { get; set; } = 1180;
    public int H { get; set; } = 720;
    public bool Maximized { get; set; }
    public List<string> Tabs { get; set; } = new();
    public List<string> TabTitles { get; set; } = new();
    public int Active { get; set; }
    public List<Bookmark> Bookmarks { get; set; } = new();
    /// dark | light | system
    public string Theme { get; set; } = "dark";
    /// Bấm Win+E mở MExplorer
    public bool WinE { get; set; }
    /// "Mở trong cửa sổ mới" của Windows mở thành tab MExplorer
    public bool NewWindowAsTab { get; set; } = true;
    /// Thư mục / ổ đĩa mở từ app khác (hoặc desktop) sẽ mở bằng MExplorer
    public bool OpenFolders { get; set; } = true;
    /// Độ rộng cây thư mục bên trái (px ở 100%)
    public int TreeWidth { get; set; } = 240;

    public static string FilePath => System.IO.Path.Combine(Log.Dir, "settings.json");

    public static Settings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)) ?? new Settings();
        }
        catch (Exception ex) { Log.Write("Settings.Load: " + ex.Message); }
        return new Settings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Log.Dir);
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(tmp, FilePath, true);
        }
        catch (Exception ex) { Log.Write("Settings.Save: " + ex.Message); }
    }
}
