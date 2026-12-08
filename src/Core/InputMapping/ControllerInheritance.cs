namespace DynamicControls.InputMapping;

/// <summary>
/// Resolves a platform's controllers' <c>inheritFrom</c> chains, once
/// <see cref="InputMappingLoader"/> has merged them across layers and platforms.
/// </summary>
public interface IControllerInheritance
{
    /// <summary>Resolves every controller in <paramref name="controllers"/>, in order; a second
    /// controller with a name already taken is logged and skipped.
    /// <paramref name="path"/> names the platform's file in the log.</summary>
    List<ControllerConfig> Resolve(List<ParsedController> controllers, string path);
}

/// <summary>
/// Turns a platform's parsed controllers, already merged across layers and platforms, into
/// <see cref="ControllerConfig"/>s with their <c>inheritFrom</c> chains resolved: each controller
/// accumulates every ancestor's own mappings and controls, root ancestor first and its own last.
/// Inheritance is transitive — a controller that inheritsFrom another which itself inheritsFrom a
/// third accumulates all three levels. Which controller is the default is not its concern.
/// </summary>
public sealed class ControllerInheritance(ILogger logger) : IControllerInheritance
{
    private readonly ILogger _logger = logger;

    /// <inheritdoc />
    public List<ControllerConfig> Resolve(List<ParsedController> controllers, string path)
    {
        var byName = new Dictionary<string, ParsedController>();
        var unique = new List<ParsedController>();
        foreach (ParsedController pc in controllers)
        {
            if (byName.TryAdd(pc.Name, pc)) unique.Add(pc);
            else _logger.Error($"Skipping the second controller named '{pc.Name}' in {path}: the name is already taken");
        }

        var resolved = new List<ControllerConfig>();
        foreach (ParsedController pc in unique)
        {
            (List<MappingEntry> inheritedMappings, List<ControlEntry> inheritedControls, AnalogToDigitalMode? a2d) =
                ResolveChain(pc, byName, path);
            var controller = new ControllerConfig { Name = pc.Name, AnalogToDigital = a2d };
            controller.Mappings.AddRange(inheritedMappings);
            controller.Controls.AddRange(inheritedControls);
            resolved.Add(controller);

            _logger.Debug($"Controller '{controller.Name}': {controller.Mappings.Count} mappings (inheritFrom={pc.InheritFrom ?? "none"}), analogToDigital={controller.AnalogToDigital}");
        }
        return resolved;
    }

    /// <summary>
    /// Resolves a controller's transitive inheritFrom chain into a single mapping list. Each level
    /// is applied as an overlay onto the accumulated result from the root down: a child entry
    /// whose Name matches a parent entry replaces it, a child's &lt;Unmap&gt; drops it, and names
    /// the child doesn't mention are inherited unchanged. analogToDigital is the nearest level's
    /// that states one, <c>none</c> included, so a controller with a stick of its own can switch
    /// off the mirror its base has. A missing base controller or an inheritFrom cycle is logged
    /// and stops the walk, so resolution never loops or throws.
    /// </summary>
    private (List<MappingEntry> Mappings, List<ControlEntry> Controls, AnalogToDigitalMode? AnalogToDigital) ResolveChain(
        ParsedController pc, Dictionary<string, ParsedController> byName, string path)
    {
        // Walk from pc up towards the root, collecting the chain leaf-first.
        var chain = new List<ParsedController>();
        var visited = new HashSet<string>();
        ParsedController? current = pc;
        while (current != null)
        {
            if (!visited.Add(current.Name))
            {
                _logger.Error($"Controller '{pc.Name}' in {path}: inheritFrom chain forms a cycle at '{current.Name}'; stopping resolution");
                break;
            }
            chain.Add(current);

            if (current.InheritFrom == null) break;
            if (!byName.TryGetValue(current.InheritFrom, out ParsedController? baseController))
            {
                _logger.Error($"Controller '{current.Name}' in {path}: inheritFrom='{current.InheritFrom}' names a controller that does not exist; using accumulated mappings only");
                break;
            }
            current = baseController;
        }

        // chain is leaf-first; fold root-first so each level's entries override the previous.
        List<MappingEntry> mappings = [];
        for (int i = chain.Count - 1; i >= 0; i--)
            mappings = MappingOverlay.Apply(mappings, chain[i].OwnMappings, chain[i].OwnUnmaps);

        // Controls inherit by the same rule, keyed on their own name.
        List<ControlEntry> controls = [];
        for (int i = chain.Count - 1; i >= 0; i--)
            controls = MappingOverlay.ApplyControls(controls, chain[i].OwnControls, chain[i].OwnUnmaps);

        AnalogToDigitalMode? a2d = chain.FirstOrDefault(c => c.StatesAnalogToDigital)?.AnalogToDigital;
        return (mappings, controls, a2d);
    }
}
