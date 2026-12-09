using DynamicControls.Config;

namespace DynamicControls.Labels;

/// <summary>
/// Production implementation: loads labels from a per-platform
/// <c>Platforms/{platform}/Labels.xml</c> file that combines all game entries and platform defaults
/// in one place. Has <paramref name="reader"/> read the <c>Defaults\</c> and <c>User\</c> copies and
/// merges them at the entry level — User entries win over Defaults entries, matched first by
/// <c>launchBoxId</c> then by <c>romName</c>. The two <c>&lt;Defaults&gt;</c> blocks are returned as layers, User first, for
/// <see cref="InputLabelsService"/> to merge: whether two entries name the same buttons depends on
/// the mapping (a MAME port can be named two ways), which only it has. Each platform is read once
/// and cached. The file format is <see cref="LabelsFileReader"/>'s.
/// </summary>
public class InputLabelsLoader(ILogger logger, LayeredFileSystem lfs, ILabelsFileReader reader) : IInputLabelsLoader
{
    private readonly ILogger _logger = logger;
    private readonly LayeredFileSystem _lfs = lfs;
    private readonly ILabelsFileReader _reader = reader;
    private readonly Dictionary<string, PlatformLabels?> _cache = new(StringComparer.OrdinalIgnoreCase);

    public bool IsEnabled(GlobalConfig config) => true;

    public InputLabelsConfig? Load(GameInfo game)
    {
        PlatformLabels? platform = LoadPlatform(game.Platform);
        if (platform == null) return null;

        InputLabelsConfig? result = platform.Games.FindExact(game);

        if (result == null)
        {
            string normalized = game.RomName.NormalizeRomName();
            result = platform.Games.FindNormalized(normalized);
            if (result != null)
                _logger.Debug($"Label entry found by fuzzy romName match: '{game.RomName}' -> '{normalized}'");
        }

        if (result == null)
            _logger.Debug($"No label entry found for launchBoxId='{game.LaunchBoxId}' romName='{game.RomName}'");

        return result;
    }

    public IReadOnlyList<InputLabelsConfig> LoadDefaultLabels(string platform) =>
        LoadPlatform(platform)?.Defaults ?? [];

    private PlatformLabels? LoadPlatform(string platform)
    {
        if (_cache.TryGetValue(platform, out PlatformLabels? cached))
            return cached;

        string relative = Path.Combine("Platforms", platform.SafeFileName(), "Labels.xml");
        var sw = System.Diagnostics.Stopwatch.StartNew();
        ParsedLabelsFile? shipped = _reader.Read(_lfs.Defaults, relative);
        ParsedLabelsFile? user = _reader.Read(_lfs.User, relative);

        PlatformLabels? result = null;
        if (shipped != null || user != null)
        {
            result = Merge(shipped, user);
            _logger.Debug($"Platform labels '{platform}' loaded in {sw.ElapsedMilliseconds}ms");
        }

        _cache[platform] = result;
        return result;
    }

    /// <summary>Lays the user's games over the shipped ones key by key: a user entry takes over each
    /// key it states.</summary>
    private static PlatformLabels Merge(ParsedLabelsFile? shipped, ParsedLabelsFile? user)
    {
        InputLabelsConfig[] defaultLayers = [.. new[] { user?.Defaults, shipped?.Defaults }
            .OfType<InputLabelsConfig>()
            .Where(layer => layer.Labels.Count > 0)];
        return new PlatformLabels(defaultLayers, GameIndex.Of([.. shipped?.Games ?? [], .. user?.Games ?? []]));
    }

    private sealed record PlatformLabels(IReadOnlyList<InputLabelsConfig> Defaults, GameIndex Games);

    /// <summary>Games keyed every way a game is found: by ID, by ROM name ignoring case, and by ROM
    /// name with its tags stripped. A later entry wins a key.</summary>
    private sealed class GameIndex
    {
        private readonly Dictionary<int, InputLabelsConfig> _byId = [];
        private readonly Dictionary<string, InputLabelsConfig> _byName = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, InputLabelsConfig> _byNormalizedName = new(StringComparer.OrdinalIgnoreCase);

        public static GameIndex Of(IEnumerable<ParsedLabelsGame> games)
        {
            var index = new GameIndex();
            foreach (ParsedLabelsGame game in games)
            {
                if (game.LaunchBoxId is int id) index._byId[id] = game.Labels;
                if (game.RomName is string name)
                {
                    index._byName[name] = game.Labels;
                    index._byNormalizedName[name.NormalizeRomName()] = game.Labels;
                }
            }
            return index;
        }

        public InputLabelsConfig? FindExact(GameInfo game) =>
            (game.LaunchBoxId is int id ? _byId.GetValueOrDefault(id) : null) ?? _byName.GetValueOrDefault(game.RomName);

        public InputLabelsConfig? FindNormalized(string normalized) => _byNormalizedName.GetValueOrDefault(normalized);
    }
}
