using System.IO;
using System.Text.Json;

namespace PowerPlanSwitcher.Services;

/// <summary>
/// Persists the Recent Changes history (capped at 20, same as the in-memory
/// list) to history.json next to the settings file, so it survives restarts.
/// Best effort throughout: a history problem must never affect switching.
/// </summary>
public sealed class HistoryStore
{
    public const string FileName = "history.json";
    public const int MaxEntries = 20;

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
    };

    private readonly string _directory;

    public HistoryStore(string directory) => _directory = directory;

    public string HistoryPath => Path.Combine(_directory, FileName);

    public IReadOnlyList<SwitchRecord> Load()
    {
        try
        {
            if (!File.Exists(HistoryPath))
            {
                return Array.Empty<SwitchRecord>();
            }

            var records = JsonSerializer.Deserialize<List<SwitchRecord>>(
                File.ReadAllText(HistoryPath), SerializerOptions);
            if (records is null || records.Count == 0)
            {
                return Array.Empty<SwitchRecord>();
            }

            return records.Skip(Math.Max(0, records.Count - MaxEntries)).ToList();
        }
        catch (Exception)
        {
            // Corrupt or unreadable history starts empty; the log still has it all.
            return Array.Empty<SwitchRecord>();
        }
    }

    public bool Save(IReadOnlyList<SwitchRecord> history)
    {
        string tempPath = HistoryPath + ".tmp";
        try
        {
            Directory.CreateDirectory(_directory);
            File.WriteAllText(tempPath, JsonSerializer.Serialize(history, SerializerOptions));

            if (File.Exists(HistoryPath))
            {
                File.Replace(tempPath, HistoryPath, null);
            }
            else
            {
                File.Move(tempPath, HistoryPath);
            }

            return true;
        }
        catch (Exception)
        {
            try
            {
                if (File.Exists(tempPath))
                {
                    File.Delete(tempPath);
                }
            }
            catch (Exception)
            {
            }

            return false;
        }
    }
}
