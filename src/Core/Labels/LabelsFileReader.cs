using System.Xml;

namespace DynamicControls.Labels;

/// <summary>One layer's Labels file as written: its <c>&lt;Defaults&gt;</c> block and its games.</summary>
/// <param name="Path">The file, as named in the log.</param>
/// <param name="Defaults">The <c>&lt;Defaults&gt;</c> block; null when the file has none.</param>
public sealed record ParsedLabelsFile(string Path, InputLabelsConfig? Defaults, List<ParsedLabelsGame> Games);

/// <summary>One <c>&lt;Game&gt;</c> as written: the keys it is found by and its labels, control
/// sets included.</summary>
public sealed record ParsedLabelsGame(int? LaunchBoxId, string? RomName, InputLabelsConfig Labels);

/// <summary>
/// Reads one layer's copy of a platform's Labels.xml. The I/O seam for
/// <see cref="InputLabelsLoader"/>, which decides which layers to read and merges what comes back.
/// </summary>
public interface ILabelsFileReader
{
    /// <summary>The file at <paramref name="relative"/> in <paramref name="layer"/>, as written;
    /// null when that layer has no such file.</summary>
    ParsedLabelsFile? Read(RootedFileSystem layer, string relative);
}

/// <summary>
/// Reads one Labels.xml, as written, into <see cref="ParsedLabelsFile"/>: nothing is merged with
/// another layer, so what comes back is what the file says. A malformed entry is logged and
/// skipped, so a typo costs the line it is on.
///
/// <para>File format. Each entry names a platform button in the <c>name</c> attribute and carries
/// its display text as the element's content:</para>
/// <code>
/// &lt;Labels&gt;
///   &lt;Defaults&gt;
///     &lt;Input name="Start"&gt;Pause&lt;/Input&gt;
///   &lt;/Defaults&gt;
///   &lt;Game launchBoxId="12345" romName="Sonic the Hedgehog (USA, Europe)"&gt;
///     &lt;Input name="A"&gt;Jump&lt;/Input&gt;
///   &lt;/Game&gt;
/// &lt;/Labels&gt;
/// </code>
/// <para>A space-separated <c>name</c> denotes a button combination — an action performed by
/// pressing those buttons together. It is carried through unchanged; <see cref="InputLabelsService"/>
/// resolves it against the mapping.</para>
///
/// <para>A game whose controls change with the vehicle, view or mode can also declare
/// <c>&lt;ControlSet name="..."&gt;</c>s, each labelling every control as it stands in that
/// context. The <c>&lt;Input&gt;</c>s directly under <c>&lt;Game&gt;</c> stay its default — one
/// picture of all of it — and a set takes nothing from them.</para>
/// </summary>
public sealed class LabelsFileReader(ILogger logger) : ILabelsFileReader
{
    private readonly ILogger _logger = logger;

    private static readonly string[] LineBreaks = ["\r\n", "\n"];

    /// <inheritdoc />
    public ParsedLabelsFile? Read(RootedFileSystem layer, string relative)
    {
        string path = layer.FullPath(relative);
        if (!layer.FileExists(relative))
        {
            _logger.Debug($"No Labels file at {path}");
            return null;
        }
        // Logged before parsing, since a file that isn't well-formed throws an exception naming no file
        _logger.Debug($"Reading Labels file {path}");
        using Stream stream = layer.OpenRead(relative);
        return Parse(stream, path);
    }

    private ParsedLabelsFile Parse(Stream stream, string path)
    {
        var doc = new XmlDocument();
        doc.Load(stream);
        XmlElement root = doc.DocumentElement!;

        InputLabelsConfig? defaults = null;
        var games = new List<ParsedLabelsGame>();
        foreach (XmlElement node in root.ChildNodes.OfType<XmlElement>())
        {
            if (node.Name == "Defaults")
            {
                defaults = ParseLabels(node, path);
            }
            else if (node.Name == "Game")
            {
                string? idStr = node.Attributes["launchBoxId"]?.Value;
                int? id = idStr != null && int.TryParse(idStr, out int parsed) ? parsed : null;
                string? name = node.Attributes["romName"]?.Value;
                games.Add(new ParsedLabelsGame(id, name, ParseLabels(node, path, controlSetsAllowed: true)));
            }
            else if (node.Name == "ControlSet")
            {
                _logger.Error($"Skipping <ControlSet> in {path}: a control set belongs directly inside <Game>");
            }
            else
            {
                _logger.Error($"Skipping <{node.Name}> in {path}: expected <Defaults> or <Game>");
            }
        }

        return new ParsedLabelsFile(path, defaults, games);
    }

    /// <summary>
    /// Reads the <c>&lt;Input&gt;</c> children of <paramref name="parent"/>, and when
    /// <paramref name="controlSetsAllowed"/> (directly inside a <c>&lt;Game&gt;</c>) its
    /// <c>&lt;ControlSet&gt;</c>s too. A set anywhere else is refused: in <c>&lt;Defaults&gt;</c>
    /// it would belong to every game, and inside another set it would be a set of a set.
    /// </summary>
    private InputLabelsConfig ParseLabels(XmlElement parent, string path, bool controlSetsAllowed = false)
    {
        var result = new InputLabelsConfig();
        foreach (XmlElement node in parent.ChildNodes.OfType<XmlElement>())
        {
            if (node.Name == "Input")
            {
                if (ParseInput(node, path) is LabelEntry entry) result.Labels.Add(entry);
            }
            else if (node.Name == "ControlSet" && controlSetsAllowed)
            {
                if (ParseControlSet(node, path, result.ControlSets) is ControlSetConfig set) result.ControlSets.Add(set);
            }
            else if (node.Name == "ControlSet")
            {
                _logger.Error($"Skipping <ControlSet> in {path}: a control set belongs directly inside <Game>");
            }
            else
            {
                _logger.Error($"Skipping <{node.Name}> in {path}: expected <Input name=\"...\">label</Input>");
            }
        }
        return result;
    }

    private LabelEntry? ParseInput(XmlElement node, string path)
    {
        string? name = node.Attributes["name"]?.Value;
        if (string.IsNullOrWhiteSpace(name))
        {
            _logger.Error($"Skipping <Input> in {path}: missing 'name' attribute");
            return null;
        }

        string label = LabelText(node);
        if (string.IsNullOrEmpty(label))
        {
            _logger.Error($"Skipping <Input name=\"{name}\"> in {path}: element has no text value");
            return null;
        }

        return new LabelEntry { Name = name, Label = label };
    }

    /// <summary>
    /// Reads one <c>&lt;ControlSet&gt;</c>, or null when it can't be one: a set is shown under
    /// its name, so it needs one, distinct from every <paramref name="earlier"/> set's (compared
    /// case-insensitively, since two that differ only in case read as one), and a set with no
    /// labels says nothing.
    /// </summary>
    private ControlSetConfig? ParseControlSet(XmlElement node, string path, List<ControlSetConfig> earlier)
    {
        string? name = node.Attributes["name"]?.Value.Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            _logger.Error($"Skipping <ControlSet> in {path}: missing 'name' attribute");
            return null;
        }

        if (earlier.Any(set => SameSetName(set.Name, name)))
        {
            _logger.Error($"Skipping <ControlSet name=\"{name}\"> in {path}: a set of that name is already declared for this game");
            return null;
        }

        InputLabelsConfig labels = ParseLabels(node, path);
        if (labels.Labels.Count == 0)
        {
            _logger.Error($"Skipping <ControlSet name=\"{name}\"> in {path}: it has no <Input> labels");
            return null;
        }

        return new ControlSetConfig { Name = name, Labels = labels.Labels };
    }

    private static bool SameSetName(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// An entry's text in one form however it was written: each line trimmed and the lines joined
    /// by <c>\n</c>. A break written <c>&amp;#10;</c> and one typed into the file (which
    /// <see cref="XmlDocument"/> keeps as CRLF, indent and all) then read the same, so two entries
    /// saying the same thing compare equal wherever labels are compared.
    /// </summary>
    private static string LabelText(XmlElement node) =>
        string.Join("\n", node.InnerText.Split(LineBreaks, StringSplitOptions.None).Select(l => l.Trim())).Trim();
}
