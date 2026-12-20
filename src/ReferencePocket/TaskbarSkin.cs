using System;
using System.IO;
using System.Security;

namespace ReferencePocket;

internal enum TaskbarSkin { Pocket, Graphite, Frost, Aurora }

internal sealed class SkinPreference(string? directory = null)
{
    private readonly PreferenceFile _file = new("skin.txt", directory);

    public TaskbarSkin Load()
    {
        var name = _file.Read();
        foreach (var skin in Enum.GetValues<TaskbarSkin>())
            if (skin.ToString() == name) return skin;
        return TaskbarSkin.Pocket;
    }

    public bool Save(TaskbarSkin skin) => _file.Write(skin.ToString());
}

internal sealed class PreferenceFile
{
    private readonly string _path;

    public PreferenceFile(string file, string? directory = null)
    {
        directory ??= Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ReferencePocket");
        _path = Path.Combine(directory, file);
    }

    public string Read()
    {
        try { return File.ReadAllText(_path).Trim(); }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
        { AppErrors.Record(ex, "Preferences.Read"); }
        return "";
    }

    public bool Write(string value)
    {
        var temp = _path + "." + Guid.NewGuid().ToString("N");
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            File.WriteAllText(temp, value);
            File.Move(temp, _path, overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
        {
            AppErrors.Record(ex);
            try { File.Delete(temp); }
            catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException or SecurityException) { }
            return false;
        }
    }
}
