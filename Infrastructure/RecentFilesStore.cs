using System.Text.Json;

namespace LazyCut.Infrastructure;

public record RecentItem(string Path, string Name, DateTime LastOpenedUtc);

public class RecentFilesStore
{
    private readonly string _storePath;
    private const int MaxItems = 5;

    public RecentFilesStore()
    {
        string dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "LazyCut");
        Directory.CreateDirectory(dir);
        _storePath = Path.Combine(dir, "recent.json");
    }

    public List<RecentItem> GetAll()
    {
        if (!File.Exists(_storePath)) return [];
        try
        {
            var items = JsonSerializer.Deserialize<List<RecentItem>>(File.ReadAllText(_storePath)) ?? [];
            return items.Where(i => File.Exists(i.Path)).Take(MaxItems).ToList();
        }
        catch
        {
            return [];
        }
    }

    public void Add(string filePath)
    {
        var items = GetAll();
        items.RemoveAll(i => string.Equals(i.Path, filePath, StringComparison.OrdinalIgnoreCase));
        items.Insert(0, new RecentItem(filePath, Path.GetFileName(filePath), DateTime.UtcNow));
        if (items.Count > MaxItems) items = items.Take(MaxItems).ToList();

        try
        {
            File.WriteAllText(_storePath, JsonSerializer.Serialize(items));
        }
        catch { }
    }
}
