using DynamicControls.Labels;

namespace DynamicControls.Core.TestHelpers.Labels;

/// <summary>
/// Builders for a Labels.xml as <see cref="LabelsFileReader"/> hands it back, for tests of what is
/// done with a file once read. Set the <c>&lt;Defaults&gt;</c> block with <c>with</c>:
/// <c>LabelsFileOf(...) with { Defaults = LabelsConfigOf(("Start", "Pause")) }</c>. Use via
/// <c>using static DynamicControls.Core.TestHelpers.Labels.LabelsFileFixtures;</c>.
/// </summary>
public static class LabelsFileFixtures
{
    public static ParsedLabelsFile LabelsFileOf(params ParsedLabelsGame[] games) =>
        new("Labels.xml", Defaults: null, [.. games]);

    /// <summary>A &lt;Game&gt; as written, found by <paramref name="romName"/> and, when given,
    /// <paramref name="launchBoxId"/>.</summary>
    public static ParsedLabelsGame LabelsGameOf(string? romName, int? launchBoxId = null, params (string Name, string Label)[] labels) =>
        new(launchBoxId, romName, LabelsConfigOf(labels));

    /// <summary>A block of <c>&lt;Input name="..."&gt;label&lt;/Input&gt;</c> entries.</summary>
    public static InputLabelsConfig LabelsConfigOf(params (string Name, string Label)[] labels) =>
        new() { Labels = [.. labels.Select(l => new LabelEntry { Name = l.Name, Label = l.Label })] };
}
