using DynamicControls.InputMapping;
using NSubstitute;
using static DynamicControls.Core.TestHelpers.InputMapping.ControllersFileFixtures;
using static DynamicControls.Core.TestHelpers.InputMapping.InputMappingFixtures;

namespace DynamicControls.Core.Tests.InputMapping;

/// <summary>
/// Unit tests for <see cref="InputMappingLoader"/>: which layers and platforms it reads, and how it
/// merges what comes back — controllers and games User over Defaults, a root inheritFrom's base
/// platform beneath, the default chosen nearest first. The reader and inheritance are substitutes:
/// each test states the files as read, and inheritance resolves each controller as its own mappings
/// alone while recording what it was handed. Reading a file is
/// <see cref="ControllersFileReaderTests"/>' job and resolving a chain
/// <see cref="ControllerInheritanceTests"/>'.
/// </summary>
public class InputMappingLoaderTests
{
    private const string RootDir = @"C:\plugin";

    private readonly ILogger _logger = Substitute.For<ILogger>();
    private readonly IControllersFileReader _reader = Substitute.For<IControllersFileReader>();
    private readonly IControllerInheritance _inheritance = Substitute.For<IControllerInheritance>();
    private readonly LayeredFileSystem _lfs = new(RootDir, TestFs.Create());
    private readonly InputMappingLoader _underTest;

    /// <summary>The merged controllers the loader last handed to inheritance.</summary>
    private List<ParsedController> _handedToInheritance = [];

    public InputMappingLoaderTests()
    {
        _inheritance.Resolve(Arg.Any<List<ParsedController>>(), Arg.Any<string>()).Returns(call =>
        {
            _handedToInheritance = call.Arg<List<ParsedController>>();
            return [.. _handedToInheritance.Select(OwnOnly)];
        });
        _underTest = new InputMappingLoader(_logger, _lfs, _reader, _inheritance);
    }

    /// <summary>A controller resolved as it was written, with nothing inherited.</summary>
    private static ControllerConfig OwnOnly(ParsedController pc) => new()
    {
        Name = pc.Name,
        AnalogToDigital = pc.AnalogToDigital,
        Mappings = [.. pc.OwnMappings],
        Controls = [.. pc.OwnControls],
    };

    /// <summary>Has the reader hand back <paramref name="file"/> for the platform's shipped copy,
    /// named by its full path as the real reader names it.</summary>
    private void Shipped(string platform, ParsedFile file) => Reads(_lfs.Defaults, platform, file);

    private void Users(string platform, ParsedFile file) => Reads(_lfs.User, platform, file);

    private void Reads(RootedFileSystem layer, string platform, ParsedFile file) =>
        _reader.Read(layer, PathOf(platform)).Returns(file with { Path = layer.FullPath(PathOf(platform)) });

    private static string PathOf(string platform) => Path.Combine("Platforms", platform.SafeFileName(), "Controllers.xml");

    // ---- Which files are read ----

    [Fact]
    public void LoadPlatformMapping_NeitherLayerHasAFile_ReturnsNull()
    {
        // given no controllers file in either layer
        // when the loader is asked for the platform
        var result = _underTest.LoadPlatformMapping(Platform);

        // then there is nothing to load
        result.ShouldBeNull();
    }

    [Fact]
    public void LoadPlatformMapping_ReadsBothLayersAtTheSanitizedPlatformPath()
    {
        // given a platform name holding a character a file name can't
        string expected = Path.Combine("Platforms", "Sega/Genesis".SafeFileName(), "Controllers.xml");

        // when the loader runs
        _underTest.LoadPlatformMapping("Sega/Genesis");

        // then both layers are read at the sanitized path
        _reader.Received().Read(_lfs.Defaults, expected);
        _reader.Received().Read(_lfs.User, expected);
    }

    [Fact]
    public void LoadPlatformMapping_UserFileOnly_IsLoaded()
    {
        // given a controllers file in the User layer and none shipped
        Users(Platform, ControllersFileOf(ParsedControllerOf("Pad", mappings: [("A", "ButtonA")])));

        // when the loader runs
        var result = _underTest.LoadPlatformMapping(Platform)!;

        // then the user's controllers are the platform's
        result.Controllers.Select(c => c.Name).ShouldBe(["Pad"]);
    }

    // ---- The default ----

    [Fact]
    public void LoadPlatformMapping_MarksTheControllerTheRootNamesDefault()
    {
        // given a file naming its second controller default
        Shipped(Platform, ControllersFileOf(ParsedControllerOf("Pad-3btn"), ParsedControllerOf("Pad-6btn")) with { Default = "Pad-6btn" });

        // when the loader runs
        var result = _underTest.LoadPlatformMapping(Platform)!;

        // then that one, and only that one, is the default
        result.Controllers.Select(c => (c.Name, c.IsDefault)).ShouldBe([("Pad-3btn", false), ("Pad-6btn", true)]);
    }

    [Fact]
    public void LoadPlatformMapping_NoRootDefault_TheFirstControllerIsUsed()
    {
        // given a file naming no default
        Shipped(Platform, ControllersFileOf(ParsedControllerOf("3-Button"), ParsedControllerOf("6-Button")));

        // when the loader runs
        var result = _underTest.LoadPlatformMapping(Platform)!;

        // then none is marked, and resolution takes the first in document order
        result.Controllers.ShouldAllBe(c => !c.IsDefault);
        result.Resolve(null)!.Name.ShouldBe("3-Button");
        _logger.DidNotReceive().Error(Arg.Any<string>());
    }

    [Fact]
    public void LoadPlatformMapping_UserRootDefault_WinsOverTheShippedOne()
    {
        // given a shipped default and a User file naming another controller default
        Shipped(Platform, ControllersFileOf(ParsedControllerOf("3-Button"), ParsedControllerOf("6-Button")) with { Default = "6-Button" });
        Users(Platform, ControllersFileOf(ParsedControllerOf("3-Button")) with { Default = "3-Button" });

        // when the loader runs
        var result = _underTest.LoadPlatformMapping(Platform)!;

        // then the user's choice is the only default
        result.Controllers.Select(c => (c.Name, c.IsDefault)).ShouldBe([("3-Button", true), ("6-Button", false)]);
    }

    [Fact]
    public void LoadPlatformMapping_UserCopyOfTheDefaultController_KeepsItTheDefault()
    {
        // given the shipped default, and a User copy of it changing a button
        ParsedFile shipped = ControllersFileOf(
            ParsedControllerOf("3-Button"),
            ParsedControllerOf("6-Button", inheritFrom: "3-Button", mappings: [("X", "ButtonLeftShoulder")]));
        Shipped(Platform, shipped with { Default = "6-Button" });
        Users(Platform, ControllersFileOf(ParsedControllerOf("6-Button", inheritFrom: "3-Button", mappings: [("X", "ButtonY")])));

        // when the loader runs
        var result = _underTest.LoadPlatformMapping(Platform)!;

        // then the copy is still the default: which one is the default is the root's to say, and
        // the user's file doesn't say otherwise
        result.Resolve(null)!.Name.ShouldBe("6-Button");
        result.Resolve(null)!.Mappings.Select(m => (m.Name, m.Input)).ShouldBe([("X", "ButtonY")]);
    }

    [Fact]
    public void LoadPlatformMapping_RootDefaultNamingNoController_IsLoggedAndTheNextOneApplies()
    {
        // given a user file whose default is misspelt, over a shipped one with a default of its own
        Shipped(Platform, ControllersFileOf(ParsedControllerOf("3-Button"), ParsedControllerOf("6-Button")) with { Default = "6-Button" });
        Users(Platform, ControllersFileOf() with { Default = "6-Buton" });

        // when the loader runs
        var result = _underTest.LoadPlatformMapping(Platform)!;

        // then the typo is reported and costs nothing but its own line: the shipped default stands
        _logger.Received().Error(Arg.Is<string>(s => s.Contains("6-Buton") && s.Contains("names no controller")));
        result.Resolve(null)!.Name.ShouldBe("6-Button");
    }

    [Fact]
    public void LoadPlatformMapping_RootDefaultNamingNoController_NamesTheFileItIsIn()
    {
        // given a user file whose default is misspelt, over a shipped one with a default of its own
        Shipped(Platform, ControllersFileOf(ParsedControllerOf("6-Button")) with { Default = "6-Button" });
        Users(Platform, ControllersFileOf() with { Default = "6-Buton" });

        // when the loader runs
        _underTest.LoadPlatformMapping(Platform);

        // then the error names the user's file, the one the typo is in, not the shipped copy
        _logger.Received().Error(Arg.Is<string>(s => s.Contains("6-Buton") && s.Contains(_lfs.User.FullPath(PathOf(Platform)))));
    }

    [Fact]
    public void LoadPlatformMapping_RootDefaultNamingNoController_FallsThroughToTheBasePlatforms()
    {
        // given a platform pointing at a base, with a default naming a controller neither has
        Shipped("_SharedBase", ControllersFileOf(ParsedControllerOf("Stick"), ParsedControllerOf("Pad")) with { Default = "Pad" });
        Shipped(Platform, ControllersFileOf() with { Default = "Missing", InheritFrom = "_SharedBase" });

        // when the loader runs
        var result = _underTest.LoadPlatformMapping(Platform)!;

        // then the base's default applies, not the first controller the merge happens to list
        result.Resolve(null)!.Name.ShouldBe("Pad");
        _logger.Received().Error(Arg.Is<string>(s => s.Contains("Missing")));
    }

    [Fact]
    public void LoadPlatformMapping_RootInheritFrom_PlatformsOwnDefault_OverridesBaseDefault()
    {
        // given a base whose default is "Pad", and a platform that adds a new, unrelated controller
        // and names it default (e.g. a CD add-on introducing a controller the base platform lacks)
        Shipped("_SharedBase", ControllersFileOf(ParsedControllerOf("Pad", mappings: [("A", "ButtonA")])) with { Default = "Pad" });
        ParsedFile cd = ControllersFileOf(ParsedControllerOf("CD-Pad", mappings: [("A", "ButtonB")]));
        Shipped("NEC PC Engine-CD", cd with { Default = "CD-Pad", InheritFrom = "_SharedBase" });

        // when the loader runs
        var result = _underTest.LoadPlatformMapping("NEC PC Engine-CD")!;

        // then the platform's own default wins, and Pad is no longer one
        result.Controllers.Select(c => (c.Name, c.IsDefault)).ShouldBe([("Pad", false), ("CD-Pad", true)]);
        result.Resolve(null)!.Name.ShouldBe("CD-Pad");
    }

    [Fact]
    public void LoadPlatformMapping_RootInheritFrom_OwnHasNoDefault_BaseDefaultIsUnaffected()
    {
        // given a base with a default "Pad", and a platform that adds a controller and names no
        // default of its own
        Shipped("_SharedBase", ControllersFileOf(ParsedControllerOf("Pad", mappings: [("A", "ButtonA")])) with { Default = "Pad" });
        Shipped(Platform, ControllersFileOf(ParsedControllerOf("Special", mappings: [("S", "ButtonS")])) with { InheritFrom = "_SharedBase" });

        // when the loader runs
        var result = _underTest.LoadPlatformMapping(Platform)!;

        // then the base's default stands
        result.Resolve(null)!.Name.ShouldBe("Pad");
    }

    // ---- Controllers: User over Defaults ----

    [Fact]
    public void LoadPlatformMapping_UserController_ReplacesTheShippedOneByName_AndKeepsTheRest()
    {
        // given a shipped file with two controllers, and a User file redefining one of them and
        // adding a third
        ParsedFile shipped = ControllersFileOf(
            ParsedControllerOf("3-Button", mappings: [("A", "ButtonX")]),
            ParsedControllerOf("6-Button", mappings: [("A", "ButtonX"), ("X", "ButtonLeftShoulder")]));
        Shipped(Platform, shipped with { Default = "6-Button" });
        Users(Platform, ControllersFileOf(
            ParsedControllerOf("3-Button", mappings: [("A", "ButtonA")]),
            ParsedControllerOf("Mouse", mappings: [("Left", "ButtonA")])));

        // when the loader runs
        var result = _underTest.LoadPlatformMapping(Platform)!;

        // then the user's 3-Button replaces the shipped one in place, the shipped 6-Button is kept
        // and stays the default, and the new controller is appended
        result.Controllers.Select(c => c.Name).ShouldBe(["3-Button", "6-Button", "Mouse"]);
        result.Controllers[0].Mappings.Select(m => (m.Name, m.Input)).ShouldBe([("A", "ButtonA")]);
        result.Resolve(null)!.Name.ShouldBe("6-Button");
    }

    [Fact]
    public void LoadPlatformMapping_UserCopyOfABaseController_ReachesInheritanceInPlaceOfTheShippedOne()
    {
        // given a shipped 6-Button inheriting a 3-Button that mirrors left, and a User 3-Button
        // that moves A and states no mirror
        ParsedFile shipped = ControllersFileOf(
            ParsedControllerOf("3-Button", analogToDigital: AnalogToDigitalMode.Left, mappings: [("A", "ButtonX")]),
            ParsedControllerOf("6-Button", inheritFrom: "3-Button", mappings: [("X", "ButtonLeftShoulder")]));
        Shipped(Platform, shipped with { Default = "6-Button" });
        ParsedController users3Button = ParsedControllerOf("3-Button", mappings: [("A", "ButtonA")]);
        Users(Platform, ControllersFileOf(users3Button));

        // when the loader runs
        _underTest.LoadPlatformMapping(Platform);

        // then inheritance is handed the user's 3-Button, not the shipped one, beside the shipped
        // 6-Button: a controller is replaced before inheritance is resolved, so the shipped variant
        // inherits the user's version whole, its mirror included
        _handedToInheritance.Select(c => c.Name).ShouldBe(["3-Button", "6-Button"]);
        _handedToInheritance[0].ShouldBeSameAs(users3Button);
    }

    [Fact]
    public void LoadPlatformMapping_IsWhatInheritanceResolves_ForThePlatformsFile()
    {
        // given a file, and inheritance resolving its one controller to mappings it wasn't written with
        Shipped(Platform, ControllersFileOf(ParsedControllerOf("6-Button", inheritFrom: "3-Button")));
        var resolved = new ControllerConfig { Name = "6-Button", Mappings = [new MappingEntry { Name = "A", Input = "ButtonA" }] };
        _inheritance.Resolve(Arg.Any<List<ParsedController>>(), PathOf(Platform)).Returns([resolved]);

        // when the loader runs
        var result = _underTest.LoadPlatformMapping(Platform)!;

        // then the platform's controllers are inheritance's answer, asked about the platform's file
        result.Controllers.ShouldHaveSingleItem().ShouldBeSameAs(resolved);
    }

    // ---- Root inheritFrom: a base platform's controllers ----

    [Fact]
    public void LoadPlatformMapping_RootInheritFrom_PullsInBaseFileControllers()
    {
        // given a platform file that only points at a shared base file
        Shipped(Platform, ControllersFileOf() with { InheritFrom = "_SharedBase" });
        Shipped("_SharedBase", ControllersFileOf(ParsedControllerOf("Pad", mappings: [("A", "ButtonA")])) with { Default = "Pad" });

        // when the loader runs
        var result = _underTest.LoadPlatformMapping(Platform)!;

        // then the base file's controllers are used wholesale, its default too
        result.Controllers.Select(c => c.Name).ShouldBe(["Pad"]);
        result.Controllers[0].IsDefault.ShouldBeTrue();
        result.Controllers[0].Mappings.Select(m => (m.Name, m.Input)).ShouldBe([("A", "ButtonA")]);
    }

    [Fact]
    public void LoadPlatformMapping_RootInheritFrom_OwnControllersOverrideByNameAndAppendNew()
    {
        // given a base with Pad and Extra, and a platform that overrides Pad and adds a controller
        ParsedFile shared = ControllersFileOf(
            ParsedControllerOf("Pad", mappings: [("A", "ButtonA")]),
            ParsedControllerOf("Extra", mappings: [("E", "ButtonE")]));
        ParsedFile own = ControllersFileOf(
            ParsedControllerOf("Pad", mappings: [("A", "ButtonB")]),
            ParsedControllerOf("Special", mappings: [("S", "ButtonS")]));
        Shipped("_SharedBase", shared with { Default = "Pad" });
        Shipped(Platform, own with { Default = "Pad", InheritFrom = "_SharedBase" });

        // when the loader runs
        var result = _underTest.LoadPlatformMapping(Platform)!;

        // then Pad is overridden in place, Extra survives from the base, and Special is appended
        result.Controllers.Select(c => c.Name).ShouldBe(["Pad", "Extra", "Special"]);
        result.Controllers[0].Mappings.Select(m => (m.Name, m.Input)).ShouldBe([("A", "ButtonB")]);
        result.Controllers[1].Mappings.Select(m => (m.Name, m.Input)).ShouldBe([("E", "ButtonE")]);
        result.Controllers[2].Mappings.Select(m => (m.Name, m.Input)).ShouldBe([("S", "ButtonS")]);
    }

    [Fact]
    public void LoadPlatformMapping_RootInheritFrom_HandsInheritanceTheBaseFilesControllersToo()
    {
        // given a base defining 3-Button and a platform adding a 6-Button that inherits from it
        Shipped("_SharedBase", ControllersFileOf(ParsedControllerOf("3-Button", mappings: [("A", "ButtonX"), ("Start", "ButtonStart")])));
        ParsedFile own = ControllersFileOf(ParsedControllerOf("6-Button", inheritFrom: "3-Button", mappings: [("Y", "ButtonY")]));
        Shipped(Platform, own with { Default = "6-Button", InheritFrom = "_SharedBase" });

        // when the loader runs
        _underTest.LoadPlatformMapping(Platform);

        // then inheritance gets the merged set in one list, so 6-Button's inheritFrom can reach a
        // controller from the base file
        _handedToInheritance.Select(c => c.Name).ShouldBe(["3-Button", "6-Button"]);
        _inheritance.Received(1).Resolve(Arg.Any<List<ParsedController>>(), Arg.Any<string>());
    }

    [Fact]
    public void LoadPlatformMapping_RootInheritFrom_IsTransitiveAcrossFiles()
    {
        // given a platform -> _Mid -> _Root chain of files
        Shipped(Platform, ControllersFileOf() with { InheritFrom = "_Mid" });
        Shipped("_Mid", ControllersFileOf() with { InheritFrom = "_Root" });
        Shipped("_Root", ControllersFileOf(ParsedControllerOf("Pad", mappings: [("A", "ButtonA")])) with { Default = "Pad" });

        // when the loader runs
        var result = _underTest.LoadPlatformMapping(Platform)!;

        // then the root file's controllers resolve through both hops
        result.Controllers.Select(c => c.Name).ShouldBe(["Pad"]);
        result.Controllers[0].Mappings.Select(m => (m.Name, m.Input)).ShouldBe([("A", "ButtonA")]);
    }

    [Fact]
    public void LoadPlatformMapping_RootInheritFrom_MissingBaseFile_LogsErrorAndUsesOwn()
    {
        // given a platform file pointing at a base file which does not exist
        Shipped(Platform, ControllersFileOf(ParsedControllerOf("Pad", mappings: [("A", "ButtonA")])) with { InheritFrom = "_DoesNotExist" });

        // when the loader runs
        var result = _underTest.LoadPlatformMapping(Platform)!;

        // then only the platform's own controllers are used and the missing base is logged
        result.Controllers.Select(c => c.Name).ShouldBe(["Pad"]);
        _logger.Received().Error(Arg.Is<string>(s => s.Contains("_DoesNotExist") && s.Contains("found in neither")));
    }

    [Fact]
    public void LoadPlatformMapping_RootInheritFrom_Cycle_LogsErrorAndStopsWithoutLooping()
    {
        // given two files that inheritFrom each other
        Shipped(Platform, ControllersFileOf(ParsedControllerOf("Pad", mappings: [("A", "ButtonA")])) with { InheritFrom = "_Other" });
        Shipped("_Other", ControllersFileOf(ParsedControllerOf("OtherPad", mappings: [("B", "ButtonB")])) with { InheritFrom = Platform });

        // when the loader runs
        var result = _underTest.LoadPlatformMapping(Platform)!;

        // then resolution terminates and the cycle is reported; the merged set is finite, the
        // base's controller first
        result.Controllers.Select(c => c.Name).ShouldBe(["OtherPad", "Pad"]);
        _logger.Received().Error(Arg.Is<string>(s => s.Contains("cycle")));
    }

    [Fact]
    public void LoadPlatformMapping_UserFileStatingNoRootInheritFrom_KeepsTheShippedOne()
    {
        // given a shipped one-line pointer at a base platform, and a User file for the same
        // platform that adds a controller without restating the pointer
        Shipped("Nintendo Famicom", ControllersFileOf() with { InheritFrom = "Nintendo Entertainment System" });
        Shipped("Nintendo Entertainment System", ControllersFileOf(ParsedControllerOf("Pad", mappings: [("A", "ButtonA")])) with { Default = "Pad" });
        Users("Nintendo Famicom", ControllersFileOf(ParsedControllerOf("Zapper", mappings: [("Trigger", "ButtonA")])));

        // when the loader runs
        var result = _underTest.LoadPlatformMapping("Nintendo Famicom")!;

        // then the base platform's controllers still arrive, with the user's added after them
        result.Controllers.Select(c => c.Name).ShouldBe(["Pad", "Zapper"]);
    }

    [Fact]
    public void LoadPlatformMapping_UserFileStatingARootInheritFrom_ReplacesTheShippedOne()
    {
        // given a shipped pointer at one base, and a User file pointing at another
        Shipped(Platform, ControllersFileOf() with { InheritFrom = "_Shipped" });
        Shipped("_Shipped", ControllersFileOf(ParsedControllerOf("ShippedPad")));
        Shipped("_Mine", ControllersFileOf(ParsedControllerOf("MyPad")));
        Users(Platform, ControllersFileOf() with { InheritFrom = "_Mine" });

        // when the loader runs
        var result = _underTest.LoadPlatformMapping(Platform)!;

        // then the user's pointer is the one followed
        result.Controllers.Select(c => c.Name).ShouldBe(["MyPad"]);
    }

    [Fact]
    public void LoadPlatformMapping_UserFileWithAnEmptyRootInheritFrom_InheritsFromNothing()
    {
        // given a shipped pointer at a base platform, and a User file for the platform stating it
        // inherits from nothing, with a controller of its own
        Shipped("Sega CD", ControllersFileOf() with { InheritFrom = Platform });
        Shipped(Platform, ControllersFileOf(ParsedControllerOf("6-Button")) with { Default = "6-Button" });
        Users("Sega CD", ControllersFileOf(ParsedControllerOf("Mouse")) with { InheritFrom = "" });

        // when the loader runs
        var result = _underTest.LoadPlatformMapping("Sega CD")!;

        // then the base platform's controllers and default are gone, not brought back by the
        // shipped pointer
        result.Controllers.Select(c => c.Name).ShouldBe(["Mouse"]);
        result.Resolve(null)!.Name.ShouldBe("Mouse");
    }

    [Fact]
    public void LoadPlatformMapping_BasePlatformsUserFile_ReachesThePlatformsInheritingFromIt()
    {
        // given a shipped pointer from Famicom to NES, and a User NES file changing the pad
        Shipped("Nintendo Famicom", ControllersFileOf() with { InheritFrom = "Nintendo Entertainment System" });
        Shipped("Nintendo Entertainment System", ControllersFileOf(ParsedControllerOf("Pad", mappings: [("A", "ButtonA")])) with { Default = "Pad" });
        Users("Nintendo Entertainment System", ControllersFileOf(ParsedControllerOf("Pad", mappings: [("A", "ButtonB")])) with { Default = "Pad" });

        // when the Famicom is loaded
        var result = _underTest.LoadPlatformMapping("Nintendo Famicom")!;

        // then it inherits the NES pad as the user changed it
        result.Controllers.Single().Mappings.Select(m => (m.Name, m.Input)).ShouldBe([("A", "ButtonB")]);
    }

    // ---- Games ----

    [Fact]
    public void LoadPlatformMapping_Game_IsFoundByLaunchBoxIdBeforeRomName()
    {
        // given one entry keyed by the game's LaunchBox ID and another by its ROM name
        Shipped(Platform, ControllersFileOf() with
        {
            Games = [GameEntry(romName: "OutRun", inheritFrom: "ByName"), GameEntry(romName: null, launchBoxId: 42, inheritFrom: "ById")],
        });

        // when the game is looked up
        var platform = _underTest.LoadPlatformMapping(Platform)!;

        // then its ID finds it first, and its ROM name only when no ID matches
        platform.FindGame(Game(launchBoxId: 42))!.InheritFrom.ShouldBe("ById");
        platform.FindGame(Game(launchBoxId: 7))!.InheritFrom.ShouldBe("ByName");
    }

    [Fact]
    public void LoadPlatformMapping_Game_RomNameMatchesIgnoringCaseButNotTags()
    {
        // given an entry for one dump of a game
        Shipped(Platform, ControllersFileOf() with { Games = [GameEntry(romName: "OutRun (USA, Europe)")] });

        // when the game is looked up
        var platform = _underTest.LoadPlatformMapping(Platform)!;

        // then a difference of case still finds it, but another region's dump does not: a mapping
        // is one ROM's setup, unlike a label
        platform.FindGame(Game(romName: "outrun (usa, europe)")).ShouldNotBeNull();
        platform.FindGame(Game(romName: "OutRun (Japan)")).ShouldBeNull();
    }

    [Fact]
    public void LoadPlatformMapping_UserGame_ReplacesTheShippedEntryItSharesEitherKeyWith()
    {
        // given shipped entries for two games, and a User entry naming one of them by ROM name only
        // where the shipped entry also has an ID
        Shipped(Platform, ControllersFileOf() with
        {
            Games =
            [
                GameEntry(romName: "OutRun", launchBoxId: 42, inheritFrom: "Shipped", mappings: [("A", "ButtonA")]),
                GameEntry(romName: "Aladdin", inheritFrom: "Shipped"),
            ],
        });
        Users(Platform, ControllersFileOf() with
        {
            Games = [GameEntry(romName: "OutRun", inheritFrom: "Mine"), GameEntry(romName: "Sonic", inheritFrom: "Mine")],
        });

        // when the loader runs
        var platform = _underTest.LoadPlatformMapping(Platform)!;

        // then the user's entry replaces the shipped one whole, so the game's ID no longer finds the
        // shipped entry; the other shipped game is kept, and the user's new game is added
        platform.FindGame(Game(launchBoxId: 42))!.InheritFrom.ShouldBe("Mine");
        platform.FindGame(Game(launchBoxId: 42))!.Mappings.ShouldBeEmpty();
        platform.Games.Select(g => (g.RomName, g.InheritFrom)).ShouldBe(
        [
            ("OutRun", "Mine"),
            ("Aladdin", "Shipped"),
            ("Sonic", "Mine"),
        ]);
    }

    [Fact]
    public void LoadPlatformMapping_UserGame_ReplacesEveryShippedEntryItSharesAKeyWith()
    {
        // given two shipped entries, one keyed by the game's ID and one by its ROM name, and a User
        // entry naming both keys
        Shipped(Platform, ControllersFileOf() with
        {
            Games =
            [
                GameEntry(romName: null, launchBoxId: 42, inheritFrom: "ShippedById"),
                GameEntry(romName: "Aladdin", inheritFrom: "Shipped"),
                GameEntry(romName: "OutRun", inheritFrom: "ShippedByName"),
            ],
        });
        Users(Platform, ControllersFileOf() with { Games = [GameEntry(romName: "OutRun", launchBoxId: 42, inheritFrom: "Mine")] });

        // when the loader runs
        var platform = _underTest.LoadPlatformMapping(Platform)!;

        // then the user's entry takes the first one's place and the second is gone, leaving one
        // entry for the game
        platform.Games.Select(g => g.InheritFrom).ShouldBe(["Mine", "Shipped"]);
    }

    [Fact]
    public void LoadPlatformMapping_UserGame_IsFoundBeforeAShippedOneKeyedDifferently()
    {
        // given a shipped entry keyed by the game's ID alone, and a User entry by its ROM name alone,
        // which share no key for the merge to replace one with the other
        Shipped(Platform, ControllersFileOf() with { Games = [GameEntry(romName: null, launchBoxId: 42, inheritFrom: "Shipped")] });
        Users(Platform, ControllersFileOf() with { Games = [GameEntry(romName: "OutRun", inheritFrom: "Mine")] });

        // when the game is looked up by both
        var platform = _underTest.LoadPlatformMapping(Platform)!;

        // then the user's entry wins, though the shipped one matches by the key tried first
        platform.FindGame(Game(romName: "OutRun", launchBoxId: 42))!.InheritFrom.ShouldBe("Mine");
        platform.FindGame(Game(romName: "Other", launchBoxId: 42))!.InheritFrom.ShouldBe("Shipped");
    }

    [Fact]
    public void LoadPlatformMapping_RootInheritFrom_DoesNotBringInTheBaseFilesGames()
    {
        // given a base platform with a game entry, and a platform pointing at it
        Shipped(Platform, ControllersFileOf() with { InheritFrom = "_SharedBase" });
        Shipped("_SharedBase", ControllersFileOf(ParsedControllerOf("Pad")) with
        {
            Default = "Pad",
            Games = [GameEntry(romName: "OutRun", inheritFrom: "Pad")],
        });

        // when the loader runs
        var platform = _underTest.LoadPlatformMapping(Platform)!;

        // then the controllers arrive but the game, which belongs to the base platform, doesn't
        platform.Controllers.Select(c => c.Name).ShouldBe(["Pad"]);
        platform.Games.ShouldBeEmpty();
    }
}
