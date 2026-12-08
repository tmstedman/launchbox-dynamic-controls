using DynamicControls.InputMapping;
using static DynamicControls.Core.TestHelpers.InputMapping.InputMappingFixtures;

namespace DynamicControls.Core.Tests.InputMapping;

public class PlatformControllersConfigTests
{
    private static ControllerConfig Controller(string name, bool isDefault = false) =>
        new() { Name = name, IsDefault = isDefault };

    [Fact]
    public void Resolve_NoControllers_ReturnsNull()
    {
        new PlatformControllersConfig().Resolve(preferredName: null).ShouldBeNull();
    }

    [Fact]
    public void Resolve_PreferredNameMatches_ReturnsThatController()
    {
        var pad = Controller("Pad");
        var config = new PlatformControllersConfig { Controllers = [pad, Controller("Zapper")] };

        config.Resolve(preferredName: "Pad").ShouldBe(pad);
    }

    [Fact]
    public void Resolve_PreferredNameMissing_ReturnsNull()
    {
        var config = new PlatformControllersConfig { Controllers = [Controller("Pad")] };

        config.Resolve(preferredName: "Zapper").ShouldBeNull();
    }

    [Fact]
    public void Resolve_NullPreferredName_ReturnsDefaultFlaggedController()
    {
        var pad = Controller("Pad");
        var zapper = Controller("Zapper", isDefault: true);
        var config = new PlatformControllersConfig { Controllers = [pad, zapper] };

        config.Resolve(preferredName: null).ShouldBe(zapper);
    }

    [Fact]
    public void Resolve_NullPreferredNameNoDefault_ReturnsFirstController()
    {
        var pad = Controller("Pad");
        var config = new PlatformControllersConfig { Controllers = [pad, Controller("Zapper")] };

        config.Resolve(preferredName: null).ShouldBe(pad);
    }

    [Fact]
    public void FindGame_IsFoundByLaunchBoxIdBeforeRomName()
    {
        // given one entry keyed by the game's LaunchBox ID and another by its ROM name
        var config = PlatformConfig().WithGames(
            GameEntry(romName: "OutRun", inheritFrom: "ByName"),
            GameEntry(romName: null, launchBoxId: 42, inheritFrom: "ById"));

        // then its ID finds it first, and its ROM name only when no ID matches
        config.FindGame(Game(launchBoxId: 42))!.InheritFrom.ShouldBe("ById");
        config.FindGame(Game(launchBoxId: 7))!.InheritFrom.ShouldBe("ByName");
    }

    [Fact]
    public void FindGame_RomNameMatchesIgnoringCaseButNotTags()
    {
        // given an entry for one dump of a game
        var config = PlatformConfig().WithGames(GameEntry(romName: "OutRun (USA, Europe)"));

        // then a difference of case still finds it, but another region's dump does not: a mapping
        // is one ROM's setup, unlike a label
        config.FindGame(Game(romName: "outrun (usa, europe)")).ShouldNotBeNull();
        config.FindGame(Game(romName: "OutRun (Japan)")).ShouldBeNull();
    }

    [Fact]
    public void FindGame_TriesTheUsersEntriesBeforeTheShippedOnes()
    {
        // given a shipped entry keyed by the game's ID alone, and a User entry by its ROM name alone
        var config = PlatformConfig().WithGames(
            GameEntry(romName: null, launchBoxId: 42, inheritFrom: "Shipped"),
            GameEntry(romName: "OutRun", inheritFrom: "Mine") with { FromUser = true });

        // then the user's entry wins, though the shipped one matches by the key tried first
        config.FindGame(Game(romName: "OutRun", launchBoxId: 42))!.InheritFrom.ShouldBe("Mine");
        config.FindGame(Game(romName: "Other", launchBoxId: 42))!.InheritFrom.ShouldBe("Shipped");
    }
}
