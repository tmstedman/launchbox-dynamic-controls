namespace DynamicControls.InputMapping;

/// <summary>
/// What makes two <c>&lt;Game&gt;</c> entries one game: <see cref="ControllersFileReader"/> uses it
/// to refuse a game stated twice in a file, and <see cref="InputMappingLoader"/>'s merge to find
/// the shipped entries a user's replaces.
/// </summary>
internal static class GameKeys
{
    internal static bool Same(GameMappingConfig a, GameMappingConfig b) =>
        (a.LaunchBoxId != null && a.LaunchBoxId == b.LaunchBoxId)
        || (a.RomName != null && string.Equals(a.RomName, b.RomName, StringComparison.OrdinalIgnoreCase));

    internal static string Describe(GameMappingConfig game) =>
        string.Join(" ", new[]
        {
            game.LaunchBoxId is int id ? $"launchBoxId=\"{id}\"" : null,
            game.RomName is string rom ? $"romName=\"{rom}\"" : null,
        }.Where(k => k != null));
}
