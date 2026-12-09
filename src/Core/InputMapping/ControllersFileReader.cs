using System.Xml;

namespace DynamicControls.InputMapping;

/// <summary>One layer's Controllers file as written: its controllers, its games and its root
/// inheritFrom and default.</summary>
/// <param name="Path">The file, as named in the log.</param>
/// <param name="InheritFrom">The root's inheritFrom: null when absent, empty when the file states
/// that it inherits from nothing.</param>
public sealed record ParsedFile(string Path, List<ParsedController> Controllers, List<GameMappingConfig> Games, string? InheritFrom, string? Default);

/// <summary>One &lt;Controller&gt; as written, before its inheritFrom chain is resolved.</summary>
/// <param name="StatesAnalogToDigital">The controller sets analogToDigital itself, <c>none</c>
/// included, rather than inheriting its base's.</param>
/// <param name="Path">The file it was read from, as named in the log. A controller moves through
/// the layer and platform merges whole, so this still names its file once merged.</param>
public sealed record ParsedController(
    string Name,
    bool StatesAnalogToDigital,
    AnalogToDigitalMode? AnalogToDigital,
    string? InheritFrom,
    List<MappingEntry> OwnMappings,
    List<string> OwnUnmaps,
    List<ControlEntry> OwnControls,
    string Path);

/// <summary>
/// Reads one layer's copy of a platform's Controllers.xml. The I/O seam for
/// <see cref="InputMappingLoader"/>, which decides which layers and platforms to read and merges
/// what comes back.
/// </summary>
public interface IControllersFileReader
{
    /// <summary>The file at <paramref name="relative"/> in <paramref name="layer"/>, as written;
    /// null when that layer has no such file.</summary>
    ParsedFile? Read(RootedFileSystem layer, string relative);
}

/// <summary>
/// Reads one Controllers.xml, as written, into <see cref="ParsedFile"/>: nothing is merged with
/// another layer and no inheritance is resolved, so what comes back is what the file says. A
/// malformed entry is logged and skipped, so a typo costs the line it is on.
/// </summary>
public sealed class ControllersFileReader(ILogger logger) : IControllersFileReader
{
    private readonly ILogger _logger = logger;

    /// <inheritdoc />
    public ParsedFile? Read(RootedFileSystem layer, string relative)
    {
        string path = layer.FullPath(relative);
        if (!layer.FileExists(relative))
        {
            _logger.Debug($"No Controllers file at {path}");
            return null;
        }
        // Logged before parsing, since a file that isn't well-formed throws an exception naming no file
        _logger.Debug($"Reading Controllers file {path}");
        using Stream stream = layer.OpenRead(relative);
        return Parse(stream, path);
    }

    private ParsedFile Parse(Stream stream, string path)
    {
        var doc = new XmlDocument();
        doc.Load(stream);
        XmlElement root = doc.DocumentElement!;

        var controllers = new List<ParsedController>();
        var games = new List<GameMappingConfig>();
        foreach (XmlElement node in root.ChildNodes.OfType<XmlElement>())
        {
            switch (node.Name)
            {
                case "Controller":
                    if (ParseController(node, path) is ParsedController pc) AddController(controllers, pc, path);
                    break;
                case "Game":
                    if (ParseGame(node, path) is GameMappingConfig game) AddGame(games, game, path);
                    break;
                default:
                    _logger.Error($"Skipping <{node.Name}> in {path}: expected <Controller> or <Game>");
                    break;
            }
        }

        // An empty inheritFrom still states something: that this file inherits from no platform,
        // which is how a user's file drops the shipped file's pointer. So only an absent one is null.
        string? inheritFrom = root.Attributes["inheritFrom"]?.Value.Trim();
        string? defaultName = root.Attributes["default"]?.Value.Trim();
        return new ParsedFile(path, controllers, games,
            inheritFrom,
            string.IsNullOrEmpty(defaultName) ? null : defaultName);
    }

    /// <summary>
    /// Adds <paramref name="controller"/> to one file's controllers unless an earlier one has its
    /// name: which of the two applied would come down to document order, so the first is kept and
    /// the second logged, as a game stated twice is.
    /// </summary>
    private void AddController(List<ParsedController> controllers, ParsedController controller, string path)
    {
        if (controllers.Any(c => c.Name == controller.Name))
        {
            _logger.Error($"Skipping the second <Controller name=\"{controller.Name}\"> in {path}: the name is already taken");
            return;
        }
        controllers.Add(controller);
    }

    /// <summary>
    /// Adds <paramref name="game"/> to one file's games unless an earlier entry already has its ID
    /// or ROM name: the two would be one game stated twice, and which one applied would come down
    /// to document order, so the first is kept and the second logged.
    /// </summary>
    private void AddGame(List<GameMappingConfig> games, GameMappingConfig game, string path)
    {
        if (games.FirstOrDefault(g => GameKeys.Same(g, game)) is GameMappingConfig earlier)
        {
            _logger.Error($"Skipping <Game {GameKeys.Describe(game)}> in {path}: <Game {GameKeys.Describe(earlier)}> already names that game");
            return;
        }
        games.Add(game);
    }

    /// <summary>
    /// Parses a &lt;Game&gt;: the keys it is found by, the controller it remaps, and the remap
    /// itself. An entry with neither key could never be found, so it is logged and skipped.
    /// </summary>
    private GameMappingConfig? ParseGame(XmlElement node, string path)
    {
        string? idText = node.Attributes["launchBoxId"]?.Value.Trim();
        int? id = null;
        if (!string.IsNullOrEmpty(idText))
        {
            if (int.TryParse(idText, out int parsed)) id = parsed;
            else _logger.Error($"Ignoring launchBoxId=\"{idText}\" on a <Game> in {path}: not a number");
        }
        string? romName = node.Attributes["romName"]?.Value.Trim();
        if (string.IsNullOrEmpty(romName)) romName = null;
        if (id == null && romName == null)
        {
            _logger.Error($"Skipping <Game> in {path}: it needs a launchBoxId or a romName to be found by");
            return null;
        }

        string? inheritFrom = node.Attributes["inheritFrom"]?.Value.Trim();
        var game = new GameMappingConfig { LaunchBoxId = id, RomName = romName, InheritFrom = string.IsNullOrEmpty(inheritFrom) ? null : inheritFrom };
        if (TryParseAnalogToDigital(node, path, out AnalogToDigitalMode? a2d))
        {
            game.AnalogToDigital = a2d;
            game.StatesAnalogToDigital = true;
        }

        foreach (XmlElement child in node.ChildNodes.OfType<XmlElement>())
        {
            switch (child.Name)
            {
                case "Mapping":
                    if (ParseMappingEntry(child, path) is MappingEntry entry) game.Mappings.Add(entry);
                    break;
                case "Unmap":
                    if (ParseUnmapName(child, path) is string unmapped) game.Unmaps.Add(unmapped);
                    break;
                case "Control":
                    if (ParseControlEntry(child, path) is ControlEntry control) game.Controls.Add(control);
                    break;
                default:
                    _logger.Error($"Invalid element <{child.Name}> in <Game {GameKeys.Describe(game)}> in {path}");
                    break;
            }
        }

        _logger.Debug($"Game {GameKeys.Describe(game)}: inheritFrom={game.InheritFrom ?? "none"}, {game.Mappings.Count} mappings, {game.Unmaps.Count} unmaps");
        return game;
    }

    private ParsedController? ParseController(XmlElement node, string path)
    {
        // Trimmed like the default= and inheritFrom= that name it, so a stray space on either side
        // doesn't stop them matching
        string? name = node.Attributes["name"]?.Value.Trim();
        if (string.IsNullOrEmpty(name))
        {
            _logger.Error($"Skipping <Controller> in {path}: missing 'name' attribute");
            return null;
        }

        if (node.Attributes["default"] != null)
            _logger.Error($"Ignoring default= on <Controller name=\"{name}\"> in {path}: the default is named on the root, <Controllers default=\"{name}\">");

        bool statesA2d = TryParseAnalogToDigital(node, path, out AnalogToDigitalMode? a2d);

        string? inheritFrom = node.Attributes["inheritFrom"]?.Value.Trim();
        if (string.IsNullOrEmpty(inheritFrom)) inheritFrom = null;

        var ownMappings = new List<MappingEntry>();
        var ownUnmaps = new List<string>();
        var ownControls = new List<ControlEntry>();
        foreach (XmlElement child in node.ChildNodes.OfType<XmlElement>())
        {
            switch (child.Name)
            {
                case "Mapping":
                    MappingEntry? entry = ParseMappingEntry(child, path);
                    if (entry != null) ownMappings.Add(entry);
                    break;
                case "Unmap":
                    if (ParseUnmapName(child, path) is string unmapped) ownUnmaps.Add(unmapped);
                    break;
                case "Control":
                    ControlEntry? control = ParseControlEntry(child, path);
                    if (control != null) ownControls.Add(control);
                    break;
                default:
                    // Silently skipping a typo'd element is how a whole button goes missing with
                    // nothing to read afterwards -- the same shape as an unrecognised <Head> child.
                    _logger.Error($"Invalid element <{child.Name}> in <Controller name=\"{name}\"> in {path}");
                    break;
            }
        }

        return new ParsedController(name, statesA2d, a2d, inheritFrom, ownMappings, ownUnmaps, ownControls, path);
    }

    /// <summary>
    /// Parses an &lt;Control&gt;: one platform button standing for several others. Both attributes
    /// are required, and the button it stands for must be more than one — a single member is that
    /// button under another name, which the mapping entries already express.
    /// </summary>
    private ControlEntry? ParseControlEntry(XmlElement node, string path)
    {
        string? name = node.Attributes["name"]?.Value;
        string? mappings = node.Attributes["mappings"]?.Value;

        if (string.IsNullOrEmpty(name))
        {
            _logger.Error($"Skipping <Control> in {path}: missing 'name' attribute");
            return null;
        }

        string[] members = mappings?.Split(' ', StringSplitOptions.RemoveEmptyEntries) ?? [];
        if (members.Length < 2)
        {
            _logger.Error($"Skipping <Control name=\"{name}\"> in {path}: 'mappings' must name more than one button");
            return null;
        }

        return new ControlEntry { Name = name, Mappings = [.. members] };
    }

    private MappingEntry? ParseMappingEntry(XmlElement node, string path)
    {
        string? name = node.Attributes["name"]?.Value;
        string? input = node.Attributes["input"]?.Value;
        if (name == null || input == null)
        {
            _logger.Error($"Skipping <Mapping> in {path}: missing 'name' or 'input' attribute");
            return null;
        }
        return new MappingEntry { Name = name, Input = input };
    }

    private string? ParseUnmapName(XmlElement node, string path)
    {
        string? name = node.Attributes["name"]?.Value;
        if (!string.IsNullOrEmpty(name)) return name;
        _logger.Error($"Skipping <Unmap> in {path}: missing 'name' attribute");
        return null;
    }

    /// <summary>
    /// Reads an <c>analogToDigital</c> attribute. Returns true when the element states one —
    /// <c>none</c> included, with a null <paramref name="result"/> — and false when it is absent
    /// or invalid, so the value is inherited.
    /// </summary>
    private bool TryParseAnalogToDigital(XmlElement node, string path, out AnalogToDigitalMode? result)
    {
        result = null;
        string? attr = node.Attributes["analogToDigital"]?.Value;
        if (attr == null) return false;
        switch (attr.ToLowerInvariant())
        {
            case "left": result = AnalogToDigitalMode.Left; return true;
            case "right": result = AnalogToDigitalMode.Right; return true;
            case "none": return true;
            default:
                break;
        }
        _logger.Error($"Invalid analogToDigital value '{attr}' in {path} (expected 'left', 'right' or 'none')");
        return false;
    }
}
