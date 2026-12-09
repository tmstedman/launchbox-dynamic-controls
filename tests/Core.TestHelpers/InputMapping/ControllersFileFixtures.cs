using DynamicControls.InputMapping;

namespace DynamicControls.Core.TestHelpers.InputMapping;

/// <summary>
/// Builders for a Controllers.xml as <see cref="ControllersFileReader"/> hands it back, for tests
/// of what is done with a file once read. Set the root's <c>default</c>, <c>inheritFrom</c> or
/// games with <c>with</c>: <c>ControllersFileOf(...) with { Default = "Pad" }</c>. Use via
/// <c>using static DynamicControls.Core.TestHelpers.InputMapping.ControllersFileFixtures;</c>.
/// </summary>
public static class ControllersFileFixtures
{
    public static ParsedFile ControllersFileOf(params ParsedController[] controllers) =>
        new("Controllers.xml", [.. controllers], [], InheritFrom: null, Default: null);

    /// <summary>A &lt;Controller&gt; as written. <paramref name="analogToDigital"/> counts as stated
    /// when given; pass <paramref name="statesAnalogToDigital"/> alone for <c>none</c>.
    /// <paramref name="path"/> is the file it was read from.</summary>
    public static ParsedController ParsedControllerOf(
        string name,
        string? inheritFrom = null,
        AnalogToDigitalMode? analogToDigital = null,
        bool statesAnalogToDigital = false,
        (string Name, string Input)[]? mappings = null,
        string[]? unmaps = null,
        (string Name, string Members)[]? controls = null,
        string path = "Controllers.xml") =>
        new(name,
            statesAnalogToDigital || analogToDigital != null,
            analogToDigital,
            inheritFrom,
            [.. (mappings ?? []).Select(m => new MappingEntry { Name = m.Name, Input = m.Input })],
            [.. unmaps ?? []],
            [.. (controls ?? []).Select(c => new ControlEntry { Name = c.Name, Mappings = [.. c.Members.Split(' ')] })],
            path);
}
