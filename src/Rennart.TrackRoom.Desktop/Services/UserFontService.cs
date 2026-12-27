using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Fonts;

namespace Rennart.TrackRoom.Desktop.Services;

public sealed record UserFontOption(string? FamilyName, string DisplayName, IReadOnlyList<string> Files)
{
    public override string ToString() => DisplayName;
}

public sealed class UserFontService
{
    private RuntimeFontCollection? _collection;
    private readonly Dictionary<string, IReadOnlyList<string>> _files = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _familiesByPath = new(StringComparer.OrdinalIgnoreCase);

    public string FontsPath => Path.Combine(AppContext.BaseDirectory, "fonts");
    public const string DefaultMainFontLabel = "Default (Roboto Condensed Light)";
    private const string DefaultMainFontFile = "RobotoCondensed-Light.ttf";
    private const string HeadingFontFile = "RobotoCondensed-Medium.ttf";
    public IReadOnlyList<string> LastErrors { get; private set; } = [];

    public IReadOnlyList<UserFontOption> LoadFontChoices()
    {
        var errors = new List<string>();
        _files.Clear();
        try
        {
            Directory.CreateDirectory(FontsPath);
            EnsureCollection();
            foreach (var path in Directory.EnumerateFiles(FontsPath)
                .Where(x => x.EndsWith(".ttf", StringComparison.OrdinalIgnoreCase) || x.EndsWith(".otf", StringComparison.OrdinalIgnoreCase))
                .OrderBy(x => x, StringComparer.CurrentCultureIgnoreCase))
            {
                try
                {
                    if (!_familiesByPath.TryGetValue(path, out var family))
                    {
                        using var stream = File.OpenRead(path);
                        if (_collection!.TryAddGlyphTypeface(stream, out var glyph) && glyph is not null)
                        {
                            family = glyph.FamilyName;
                            _familiesByPath[path] = family;
                        }
                        else
                        {
                            errors.Add($"{Path.GetFileName(path)}: unsupported or damaged font file.");
                            continue;
                        }
                    }
                    _files[family] = _files.TryGetValue(family, out var files)
                        ? files.Append(Path.GetFileName(path)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray()
                        : [Path.GetFileName(path)];
                }
                catch (Exception ex) { errors.Add($"{Path.GetFileName(path)}: {ex.Message}"); }
            }
        }
        catch (Exception ex) { errors.Add(ex.Message); }
        LastErrors = errors;
        return [new UserFontOption(null, DefaultMainFontLabel, []), .. _files
            .OrderBy(x => x.Key, StringComparer.CurrentCultureIgnoreCase)
            .Select(x => new UserFontOption(x.Key, x.Key, x.Value))];
    }

    public void Apply(string? familyName, double fontSize)
    {
        if (Application.Current is null) return;
        EnsureCollection();
        var defaultMainFamily = ResolveBundledFamily(DefaultMainFontFile);
        var selectedMainFamily = string.IsNullOrWhiteSpace(familyName) ? defaultMainFamily : familyName;
        var mainFamily = CreateRuntimeFamily(selectedMainFamily, new FontFamily("Inter"));
        var useLightWeight = defaultMainFamily is not null
            && string.Equals(selectedMainFamily, defaultMainFamily, StringComparison.OrdinalIgnoreCase);

        var headingFamilyName = ResolveBundledFamily(HeadingFontFile);
        var headingFamily = headingFamilyName is null
            ? mainFamily
            : CreateRuntimeFamily(headingFamilyName, mainFamily);

        Application.Current.Resources["AppFontFamily"] = mainFamily;
        Application.Current.Resources["AppFontWeight"] = useLightWeight ? FontWeight.Light : FontWeight.Normal;
        Application.Current.Resources["AppFontSize"] = Math.Clamp(fontSize, 10, 28);
        Application.Current.Resources["PlayerTimeFontSize"] = Math.Clamp(fontSize, 10, 28) + 2;
        Application.Current.Resources["HeadingFontFamily"] = headingFamily;
        Application.Current.Resources["HeadingFontWeight"] = headingFamilyName is null ? FontWeight.SemiBold : FontWeight.Medium;
    }

    private FontFamily CreateRuntimeFamily(string? familyName, FontFamily fallback)
    {
        if (string.IsNullOrWhiteSpace(familyName) || !_files.ContainsKey(familyName)) return fallback;
        try { return new FontFamily($"fonts:TrackRoomRuntime#{familyName}"); }
        catch { return fallback; }
    }

    private string? ResolveBundledFamily(string fileName) => _familiesByPath
        .FirstOrDefault(x => string.Equals(Path.GetFileName(x.Key), fileName, StringComparison.OrdinalIgnoreCase))
        .Value;

    private void EnsureCollection()
    {
        if (_collection is not null) return;
        _collection = new RuntimeFontCollection();
        FontManager.Current.AddFontCollection(_collection);
    }

    private sealed class RuntimeFontCollection : FontCollectionBase
    {
        public override Uri Key { get; } = new("fonts:TrackRoomRuntime");
    }
}
