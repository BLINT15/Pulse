using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Pulse.Core.Settings;

/// <summary>
/// Loads and saves <see cref="PulseSettings"/> as JSON (%APPDATA%\Pulse\settings.json by default).
/// Writes are atomic: a .tmp file replaces the old one, which is kept as .bak. A damaged file
/// falls back to the .bak, then to the defaults, and is set aside so nothing is lost.
/// Thread-safe; <see cref="Changed"/> is raised on the thread that made the change.
/// </summary>
public sealed class SettingsStore
{
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        // A local file meant to be readable by hand: "Ctrl+Alt+M" and "Hangszórók" as they are, not escaped.
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly object _gate = new();
    private PulseSettings _current;

    public SettingsStore(string path)
    {
        FilePath = path;
        _current = Load(path, out string source);
        LoadedFrom = source;
    }

    public static string DefaultPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Pulse", "settings.json");

    public string FilePath { get; }

    /// <summary>"file", "backup", or "defaults" (first run or unreadable files).</summary>
    public string LoadedFrom { get; }

    public PulseSettings Current
    {
        get { lock (_gate) return _current; }
    }

    /// <summary>(old, new) after every successful change.</summary>
    public event Action<PulseSettings, PulseSettings>? Changed;

    /// <summary>Apply a change, save it and notify. Returns the new settings.</summary>
    public PulseSettings Update(Func<PulseSettings, PulseSettings> change)
    {
        PulseSettings old, updated;
        lock (_gate)
        {
            old = _current;
            updated = change(old).Normalized();
            if (Serialize(updated) == Serialize(old)) return old;
            _current = updated;
            Save(updated);
        }
        try { Changed?.Invoke(old, updated); }
        catch (Exception ex) { Log.Error("Settings: change handler failed", ex); }
        return updated;
    }

    public static string Serialize(PulseSettings settings) => JsonSerializer.Serialize(settings, Json);

    public static PulseSettings Deserialize(string json) =>
        (JsonSerializer.Deserialize<PulseSettings>(json, Json) ?? PulseSettings.Default).Normalized();

    private void Save(PulseSettings settings)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            string tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, Serialize(settings));
            if (File.Exists(FilePath)) File.Replace(tmp, FilePath, FilePath + ".bak", ignoreMetadataErrors: true);
            else File.Move(tmp, FilePath);
        }
        catch (Exception ex)
        {
            // The change still applies for this session; the next change retries the save.
            Log.Error($"Settings: could not save {FilePath}", ex);
        }
    }

    private static PulseSettings Load(string path, out string source)
    {
        if (TryRead(path, out var settings, out var error))
        {
            source = "file";
            return settings;
        }
        if (error is not null)
        {
            Log.Warn($"Settings: {path} is unreadable ({error}); trying the backup");
            SetAside(path);
        }
        if (TryRead(path + ".bak", out settings, out var bakError))
        {
            source = "backup";
            Log.Warn("Settings: loaded from the backup");
            return settings;
        }
        if (bakError is not null) Log.Warn($"Settings: backup unreadable too ({bakError}); using defaults");
        source = "defaults";
        return PulseSettings.Default;
    }

    /// <returns>False with a null error when the file does not exist.</returns>
    private static bool TryRead(string path, out PulseSettings settings, out string? error)
    {
        settings = PulseSettings.Default;
        error = null;
        try
        {
            if (!File.Exists(path)) return false;
            settings = Deserialize(File.ReadAllText(path));
            return true;
        }
        catch (Exception ex)
        {
            error = $"{ex.GetType().Name}: {ex.Message}";
            return false;
        }
    }

    private static void SetAside(string path)
    {
        try { File.Move(path, $"{path}.damaged-{DateTime.Now:yyyyMMdd-HHmmss}", overwrite: true); }
        catch { /* best effort */ }
    }
}
