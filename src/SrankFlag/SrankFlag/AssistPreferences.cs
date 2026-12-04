using System.IO;
using System.Text.Json;

namespace SrankFlag;

internal sealed record AssistPreferences(bool Nearby = false, bool Instance = false, bool ZoneHint = false,
    bool CountEvents = true, bool Share = true)
{
    internal static AssistPreferences Load(string path)
    {
        try
        {
            return JsonSerializer.Deserialize<AssistPreferences>(File.ReadAllText(path))
                ?? throw new JsonException("触发助手设置内容为空");
        }
        catch (FileNotFoundException) { return new(); }
        catch (DirectoryNotFoundException) { return new(); }
    }

    internal void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(this));
        File.Move(path + ".tmp", path, true);
    }
}
