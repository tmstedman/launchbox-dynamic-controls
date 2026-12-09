using DynamicControls.Config;
using DynamicControls.Labels;
using NSubstitute;
using static DynamicControls.Core.TestHelpers.Labels.LabelsFileFixtures;

namespace DynamicControls.Core.Tests.Labels;

/// <summary>
/// Unit tests for <see cref="InputLabelsLoader"/>: which files it reads, how it merges the User
/// layer's over the shipped one, and how it finds a game's entry — by ID, then ROM name, then ROM
/// name with its tags stripped, the user's entries first at each step. The reader is a substitute:
/// each test states the files as read. Reading a file is <see cref="LabelsFileReaderTests"/>' job.
/// </summary>
public class InputLabelsLoaderTests
{
    private const string RootDir = @"C:\plugin";
    private const string Platform = "Sega Genesis";

    private readonly ILogger _logger = Substitute.For<ILogger>();
    private readonly ILabelsFileReader _reader = Substitute.For<ILabelsFileReader>();
    private readonly LayeredFileSystem _lfs = new(RootDir, TestFs.Create());
    private readonly InputLabelsLoader _underTest;

    public InputLabelsLoaderTests()
    {
        _underTest = new InputLabelsLoader(_logger, _lfs, _reader);
    }

    private static GameInfo Game(string romName, int? launchBoxId = null) => new(
        Platform: Platform,
        RomName: romName,
        CloneOf: null,
        LaunchBoxId: launchBoxId,
        EmulatorPath: null,
        RomDirectory: null,
        RetroArchCore: null);

    private void Shipped(ParsedLabelsFile file) => _reader.Read(_lfs.Defaults, PathOf(Platform)).Returns(file);

    private void Users(ParsedLabelsFile file) => _reader.Read(_lfs.User, PathOf(Platform)).Returns(file);

    private static string PathOf(string platform) => Path.Combine("Platforms", platform.SafeFileName(), "Labels.xml");

    /// <summary>The text the entry found for <paramref name="game"/> gives button A.</summary>
    private string? LabelOfAFor(GameInfo game) =>
        _underTest.Load(game)?.Labels.SingleOrDefault(e => e.Name == "A")?.Label;

    [Fact]
    public void IsEnabled_AlwaysReturnsTrue()
    {
        _underTest.IsEnabled(new GlobalConfig()).ShouldBeTrue();
    }

    // ---- Which files are read ----

    [Fact]
    public void Load_NeitherLayerHasAFile_ReturnsNull()
    {
        _underTest.Load(Game("OutRun")).ShouldBeNull();
        _underTest.LoadDefaultLabels(Platform).ShouldBeEmpty();
    }

    [Fact]
    public void Load_ReadsBothLayersAtTheSanitizedPlatformPath()
    {
        // given a platform name holding a character a file name can't
        string expected = Path.Combine("Platforms", "Sega/Genesis".SafeFileName(), "Labels.xml");

        // when the loader runs
        _underTest.LoadDefaultLabels("Sega/Genesis");

        // then both layers are read at the sanitized path
        _reader.Received().Read(_lfs.Defaults, expected);
        _reader.Received().Read(_lfs.User, expected);
    }

    [Fact]
    public void Load_ReadsEachPlatformOnce()
    {
        // given a shipped file
        Shipped(LabelsFileOf(LabelsGameOf("OutRun", labels: ("A", "Brake"))));

        // when two games on the platform are loaded, and its defaults asked for
        _underTest.Load(Game("OutRun"));
        _underTest.Load(Game("Sonic"));
        _underTest.LoadDefaultLabels(Platform);

        // then each layer was read once
        _reader.Received(1).Read(_lfs.Defaults, PathOf(Platform));
        _reader.Received(1).Read(_lfs.User, PathOf(Platform));
    }

    [Fact]
    public void Load_UserFileOnly_IsLoaded()
    {
        Users(LabelsFileOf(LabelsGameOf("OutRun", labels: ("A", "User Only"))));

        LabelOfAFor(Game("OutRun")).ShouldBe("User Only");
    }

    // ---- Finding a game ----

    [Fact]
    public void Load_GameFoundByRomName_IgnoringCase()
    {
        Shipped(LabelsFileOf(LabelsGameOf("OutRun", labels: ("A", "Brake"))));

        LabelOfAFor(Game("outrun")).ShouldBe("Brake");
    }

    [Fact]
    public void Load_NoEntryForTheGame_ReturnsNull()
    {
        Shipped(LabelsFileOf(LabelsGameOf("Sonic", labels: ("A", "Jump"))));

        _underTest.Load(Game("OutRun")).ShouldBeNull();
    }

    [Fact]
    public void Load_GameFoundByLaunchBoxId_WhateverItsRomName()
    {
        Shipped(LabelsFileOf(LabelsGameOf("OutRun (USA, Europe)", launchBoxId: 42, ("A", "Brake"))));

        LabelOfAFor(Game("OutRun (EUR)", launchBoxId: 42)).ShouldBe("Brake");
    }

    [Fact]
    public void Load_LaunchBoxId_IsTriedBeforeRomName()
    {
        Shipped(LabelsFileOf(
            LabelsGameOf("OutRun", launchBoxId: 42, ("A", "By-Id")),
            LabelsGameOf("OutRun (Japan)", labels: ("A", "By-Name"))));

        LabelOfAFor(Game("OutRun (Japan)", launchBoxId: 42)).ShouldBe("By-Id");
    }

    [Fact]
    public void Load_EntryWithoutARomName_IsFoundByItsIdAlone()
    {
        Shipped(LabelsFileOf(LabelsGameOf(romName: null, launchBoxId: 42, ("A", "Brake"))));

        LabelOfAFor(Game("OutRun", launchBoxId: 42)).ShouldBe("Brake");
        _underTest.Load(Game("OutRun")).ShouldBeNull();
    }

    [Fact]
    public void Load_RomNameWithItsTagsStripped_IsTriedLast_IgnoringCase()
    {
        // given entries for one dump without tags and another with them
        Shipped(LabelsFileOf(
            LabelsGameOf("OutRun", labels: ("A", "Untagged")),
            LabelsGameOf("OutRun (USA, Europe)", labels: ("A", "Tagged"))));

        // then each name finds its own entry, and a dump neither names finds one by its stripped name
        LabelOfAFor(Game("OutRun")).ShouldBe("Untagged");
        LabelOfAFor(Game("OutRun (USA, Europe)")).ShouldBe("Tagged");
        LabelOfAFor(Game("OUTRUN (Japan)")).ShouldNotBeNull();
    }

    // ---- The Defaults blocks ----

    [Fact]
    public void LoadDefaultLabels_EachLayersBlock_UserFirst()
    {
        // given a Defaults block in each layer
        Shipped(LabelsFileOf() with { Defaults = LabelsConfigOf(("Start", "Pause"), ("A", "Default A")) });
        Users(LabelsFileOf() with { Defaults = LabelsConfigOf(("Start", "Resume")) });

        // then each is its own layer, User first: which entries name the same buttons depends on
        // the mapping, so the service merges them
        _underTest.LoadDefaultLabels(Platform).Select(layer => layer.Labels.Select(e => (e.Name, e.Label)).ToList()).ShouldBe(
        [
            [("Start", "Resume")],
            [("Start", "Pause"), ("A", "Default A")],
        ]);
    }

    [Fact]
    public void LoadDefaultLabels_MissingOrEmptyBlock_IsLeftOut()
    {
        // given a shipped file with no Defaults block, and a User file with an empty one
        Shipped(LabelsFileOf(LabelsGameOf("OutRun", labels: ("A", "Brake"))));
        Users(LabelsFileOf() with { Defaults = LabelsConfigOf() });

        // then there are no layers
        _underTest.LoadDefaultLabels(Platform).ShouldBeEmpty();
    }

    // ---- User entries over shipped ones ----

    [Fact]
    public void Load_UserEntry_ReplacesTheShippedOne_ByRomNameOrById()
    {
        Shipped(LabelsFileOf(
            LabelsGameOf("OutRun", labels: ("A", "Shipped OutRun")),
            LabelsGameOf("Sonic", launchBoxId: 7, ("A", "Shipped Sonic"))));
        Users(LabelsFileOf(
            LabelsGameOf("OutRun", labels: ("A", "My OutRun")),
            LabelsGameOf("Sonic", launchBoxId: 7, ("A", "My Sonic"))));

        LabelOfAFor(Game("OutRun")).ShouldBe("My OutRun");
        LabelOfAFor(Game("Sonic", launchBoxId: 7)).ShouldBe("My Sonic");
    }

    [Fact]
    public void Load_UserEntryByRomName_ReplacesAShippedEntryThatAlsoHasAnId()
    {
        // given a shipped entry keyed by the game's ID and ROM name, and a User entry by its ROM name
        Shipped(LabelsFileOf(LabelsGameOf("OutRun", launchBoxId: 42, ("A", "Shipped"))));
        Users(LabelsFileOf(LabelsGameOf("OutRun", labels: ("A", "Mine"))));

        // then the user's entry is found, though the shipped one would match the ID tried first
        LabelOfAFor(Game("OutRun", launchBoxId: 42)).ShouldBe("Mine");
    }

    [Fact]
    public void Load_UserEntry_ReplacesEveryShippedEntryItSharesAKeyWith()
    {
        // given shipped entries keyed by the game's ID and by its ROM name, and a User entry naming
        // the game by its ID alone
        Shipped(LabelsFileOf(
            LabelsGameOf(romName: null, launchBoxId: 42, ("A", "Shipped By Id")),
            LabelsGameOf("OutRun", launchBoxId: 42, ("A", "Shipped By Both"))));
        Users(LabelsFileOf(LabelsGameOf(romName: null, launchBoxId: 42, ("A", "Mine"))));

        // then the shipped entry sharing the ID is gone, so the ROM name alone no longer finds it
        LabelOfAFor(Game("OutRun", launchBoxId: 42)).ShouldBe("Mine");
        _underTest.Load(Game("OutRun")).ShouldBeNull();
    }

    [Fact]
    public void Load_UserEntrySharingNoKeyWithTheShippedOne_IsTriedFirst()
    {
        // given a shipped entry keyed by the game's ID alone, and a User entry by its ROM name alone,
        // which share no key for the merge to replace one with the other
        Shipped(LabelsFileOf(LabelsGameOf(romName: null, launchBoxId: 42, ("A", "Shipped"))));
        Users(LabelsFileOf(LabelsGameOf("OutRun", labels: ("A", "Mine"))));

        // then the user's entry wins, though the shipped one matches by the key tried first
        LabelOfAFor(Game("OutRun", launchBoxId: 42)).ShouldBe("Mine");
        LabelOfAFor(Game("Other", launchBoxId: 42)).ShouldBe("Shipped");
    }

    [Fact]
    public void Load_ShippedExactMatch_BeatsAUserEntryForAnotherDump()
    {
        // given a shipped entry for this dump, and a User entry for another region's
        Shipped(LabelsFileOf(LabelsGameOf("OutRun (Japan)", labels: ("A", "Shipped Japan"))));
        Users(LabelsFileOf(LabelsGameOf("OutRun (USA)", labels: ("A", "My USA"))));

        // then the exact match wins: a stripped name is a guess, tried only once nothing names the dump
        LabelOfAFor(Game("OutRun (Japan)")).ShouldBe("Shipped Japan");
        LabelOfAFor(Game("OutRun (Europe)")).ShouldBe("My USA");
    }

    [Fact]
    public void Load_UserEntry_IsReturnedWhole()
    {
        // given a shipped entry with a default and control sets, and a User entry with one set of its own
        InputLabelsConfig shipped = new()
        {
            Labels = [new LabelEntry { Name = "Dpad-Left", Label = "Turn Left" }],
            ControlSets = [new ControlSetConfig { Name = "Light Plane", Labels = [new LabelEntry { Name = "B", Label = "Throttle" }] }],
        };
        InputLabelsConfig mine = new()
        {
            ControlSets = [new ControlSetConfig { Name = "Rocket Belt", Labels = [new LabelEntry { Name = "A", Label = "Lift" }] }],
        };
        Shipped(LabelsFileOf(new ParsedLabelsGame(null, "Pilotwings", shipped)));
        Users(LabelsFileOf(new ParsedLabelsGame(null, "Pilotwings", mine)));

        // then the user's entry is the answer as written, nothing of the shipped one merged in
        _underTest.Load(Game("Pilotwings")).ShouldBeSameAs(mine);
    }
}
