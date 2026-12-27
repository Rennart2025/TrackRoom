using System.Diagnostics;
using System.Xml.Linq;
using Avalonia;
using Avalonia.Media;

namespace Rennart.TrackRoom.Desktop.Services;

/// <summary>
/// Loads the supplied single-path Material Symbols SVG files once and shares
/// their geometry between every icon instance. SVG paint attributes are
/// deliberately ignored; Avalonia Foreground brushes control all icon colors.
/// </summary>
public sealed class SvgIconService
{
    private const string Parameters = "_24dp_E3E3E3_FILL0_wght400_GRAD0_opsz24.svg";
    private const string FilledParameters = "_24dp_E3E3E3_FILL1_wght400_GRAD0_opsz24.svg";
    private static readonly Geometry EmptyGeometry = new StreamGeometry();
    private static readonly IReadOnlyDictionary<string, string> FileNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["Play"] = "play_arrow" + FilledParameters,
        ["Pause"] = "pause" + FilledParameters,
        ["Stop"] = "stop" + FilledParameters,
        ["Repeat"] = "repeat" + Parameters,
        ["VolumeUp"] = "volume_up" + Parameters,
        ["Folder"] = "folder" + Parameters,
        ["FolderOpen"] = "folder_open" + Parameters,
        ["FolderData"] = "folder_data" + Parameters,
        ["FolderOff"] = "folder_off" + Parameters,
        ["LibraryMusic"] = "library_music" + Parameters,
        ["MusicNote"] = "music_note" + Parameters,
        ["StarOutline"] = "star" + Parameters,
        ["StarFilled"] = "star" + FilledParameters,
        ["FlagOutline"] = "flag" + Parameters,
        ["FlagFilled"] = "flag" + FilledParameters,
        ["Warning"] = "warning" + Parameters,
        ["Rename"] = "drive_file_rename" + Parameters,
        ["MoveGroup"] = "move_group" + Parameters,
        ["ManageSearch"] = "manage_search" + Parameters,
        ["Delete"] = "delete" + Parameters,
        ["CreateNewFolder"] = "create_new_folder" + Parameters,
        ["FolderEye"] = "folder_eye" + Parameters,
        ["FolderEyeFilled"] = "folder_eye" + FilledParameters
    };

    private readonly Dictionary<string, Geometry> _icons = new(StringComparer.OrdinalIgnoreCase);
    private bool _loaded;

    public static SvgIconService Current { get; } = new();
    public IReadOnlyList<string> LastErrors { get; private set; } = [];

    public void RegisterResources()
    {
        EnsureLoaded();
        if (Application.Current is null) return;
        foreach (var pair in _icons)
            Application.Current.Resources[ResourceKey(pair.Key)] = pair.Value;
    }

    public Geometry Get(string iconName)
    {
        EnsureLoaded();
        return _icons.TryGetValue(iconName, out var geometry) ? geometry : EmptyGeometry;
    }

    public static string ResourceKey(string iconName) => "Svg" + iconName;

    private void EnsureLoaded()
    {
        if (_loaded) return;
        _loaded = true;
        var errors = new List<string>();
        var directory = Path.Combine(AppContext.BaseDirectory, "svg");
        foreach (var pair in FileNames)
        {
            var path = Path.Combine(directory, pair.Value);
            try
            {
                var document = XDocument.Load(path, LoadOptions.None);
                var pathElement = document.Root?.Elements()
                    .FirstOrDefault(x => x.Name.LocalName == "path")
                    ?? document.Root?.Descendants().FirstOrDefault(x => x.Name.LocalName == "path");
                var data = pathElement?.Attribute("d")?.Value;
                if (string.IsNullOrWhiteSpace(data))
                    throw new InvalidDataException("The SVG does not contain a path.");
                _icons[pair.Key] = StreamGeometry.Parse(data);
            }
            catch (Exception ex)
            {
                _icons[pair.Key] = EmptyGeometry;
                errors.Add($"{pair.Value}: {ex.Message}");
                Trace.TraceWarning($"TrackRoom SVG icon '{pair.Value}': {ex.Message}");
            }
        }
        LastErrors = errors;
    }
}
