using DynamicControls.Composition;
using DynamicControls.Config;
using DynamicControls.InputMapping;
using DynamicControls.Labels;
using static DynamicControls.Core.TestHelpers.InputMapping.InputMappingFixtures;
using static DynamicControls.Core.TestHelpers.InputMapping.MappingFixtures;

namespace DynamicControls.Core.IntegrationTests.Subsystem;

/// <summary>
/// Verifies the input-labels subsystem with its real internal wiring intact:
/// <see cref="InputLabelsLoader"/> (XML file parsing for game entries and <c>&lt;Defaults&gt;</c>
/// blocks from the per-platform <c>Platforms/{platform}/Labels.xml</c> file) and
/// <see cref="Plugins.ControlsXml.MameControlsXmlSource"/> +
/// <see cref="Plugins.ControlsXml.ControlsXmlLoader"/> (BYOAC controls.xml parsing, MAME-gated)
/// composing through <see cref="InputLabelsPlugins"/> (enable-filtering + chain order) into
/// <see cref="InputLabelsService"/> (game-loader chain, inheritable-default merge,
/// platform-button → generic-input translation, and the <c>IsGameSpecific</c> flag). Clone-of
/// fallback is pure service control flow with no loader-wiring dependency, so it stays in the
/// unit tier (<c>InputLabelsServiceTests</c>) rather than being re-tested here.
///
/// The only faked seam is <see cref="IFileSystem"/> — label XML lives inline in each test and is
/// parsed for real. The <see cref="ResolvedMapping"/> that drives translation is supplied
/// directly (it is the input-mapping subsystem's output, exercised in its own suite). This tier
/// covers the loader-interaction scenarios that unit tests (which substitute the loaders, so no
/// XML or MAME gating runs) and E2E tests (one on-disk fixture set per game) can't reach
/// economically.
/// </summary>
public class InputLabelsSubsystemTests
{
    private const string Platform = "Sega Genesis";
    private const string Arcade = "Arcade";
    private static readonly string RootDir = Path.DirectorySeparatorChar + "dc";
    private static readonly string MamePath = Path.Combine(RootDir, "Emulators", "mame", "mame64.exe");

    private readonly MockDynamicControlsFilesystem _dc = new(RootDir);

    /// <summary>Uses the production factory so the loader/plugins/service wiring under test
    /// matches production. <see cref="InputLabelsLoader"/> is always the first loader; the
    /// MAME controls.xml source is appended and enable-filtered on <see cref="GlobalConfig.EnableMame"/>.</summary>
    private InputLabelsService Build(bool enableMame = false, ILogger? logger = null) =>
        InputLabelsFactory.Create(
            _dc.Lfs,
            logger ?? new NullLogger(),
            config: new GlobalConfig { EnableMame = enableMame });

    /// <summary>Builds a <see cref="ResolvedMapping"/> from a platform-button → generic-inputs
    /// table; only <c>ButtonToInput</c> is read by the labels subsystem.</summary>
    private static ResolvedMapping Mapping(params (string Button, string[] Inputs)[] entries) =>
        MappingOf(buttonToInput: entries.ToDictionary(
            e => e.Button,
            e => (IReadOnlyList<string>)e.Inputs));

    // ---- game labels from a file, translated through the mapping ----

    [Fact]
    public void Load_GameLabelsFile_ParsedAndTranslatedToGenericInputs()
    {
        _dc.WriteGameLabels(Platform, "OutRun", """
            <InputLabels>
              <Input name="A">Accelerate</Input>
              <Input name="B">Brake</Input>
            </InputLabels>
            """);
        ResolvedMapping mapping = Mapping(("A", ["ButtonA"]), ("B", ["ButtonB"]));

        ResolvedLabels labels = Build().Load(Game(platform: Platform, romName: "OutRun"), mapping);

        labels.LabelText.ShouldBeDictionaryOf(
            ("ButtonA", "Accelerate"),
            ("ButtonB", "Brake"));
        labels.IsGameSpecific.ShouldBeTrue();
    }

    [Fact]
    public void Load_LabelForUnmappedButton_IsDiscardedDuringTranslation()
    {
        // C has a label but no entry in the mapping — it can't be placed on any input, so it drops.
        _dc.WriteGameLabels(Platform, "OutRun", """
            <InputLabels>
              <Input name="A">Accelerate</Input>
              <Input name="C">Nitro</Input>
            </InputLabels>
            """);
        ResolvedMapping mapping = Mapping(("A", ["ButtonA"]));

        ResolvedLabels labels = Build().Load(Game(platform: Platform, romName: "OutRun"), mapping);

        labels.LabelText.ShouldBeDictionaryOf(("ButtonA", "Accelerate"));
    }

    [Fact]
    public void Load_ButtonDrivingMultipleInputs_FansLabelOutToAll()
    {
        // A2D mirror: one Dpad button drives both the Dpad and the left stick generic.
        _dc.WriteGameLabels(Platform, "OutRun", """
            <InputLabels>
              <Input name="Dpad-Up">Look Up</Input>
            </InputLabels>
            """);
        ResolvedMapping mapping = Mapping(("Dpad-Up", ["ButtonDpadUp", "AxisLeftStickUp"]));

        ResolvedLabels labels = Build().Load(Game(platform: Platform, romName: "OutRun"), mapping);

        labels.LabelText.ShouldBeDictionaryOf(
            ("ButtonDpadUp", "Look Up"),
            ("AxisLeftStickUp", "Look Up"));
    }

    // ---- button combinations, loaded from a real file ----

    [Fact]
    public void Load_CombinationsOverlapOnAGeneric_TheExactlyMatchingComboWins()
    {
        // The rsgun shape: three buttons all fire together on one shared trigger (Sword), and
        // each pair among them ALSO shares a second, distinct trigger of its own -- because all
        // three individually reach Sword, every pairwise combination's intersection includes it
        // too, alongside that pair's own generic. Only the 3-button combo names exactly the set
        // that drives Sword, so it's the one that wins there.
        _dc.WriteGameLabels(Platform, "rsgun", """
            <InputLabels>
              <Input name="BUTTON1">Vulcan</Input>
              <Input name="BUTTON2">Homing</Input>
              <Input name="BUTTON3">Spread</Input>
              <Input name="BUTTON1 BUTTON2 BUTTON3">Sword</Input>
              <Input name="BUTTON1 BUTTON2">Homing Plasma</Input>
              <Input name="BUTTON2 BUTTON3">Lock On Spread</Input>
            </InputLabels>
            """);
        ResolvedMapping mapping = Mapping(
            ("BUTTON1", ["ButtonX", "Sword", "ButtonY"]),
            ("BUTTON2", ["ButtonA", "Sword", "ButtonY", "AxisTriggerLeft"]),
            ("BUTTON3", ["ButtonB", "Sword", "AxisTriggerLeft"]));

        ResolvedLabels labels = Build().Load(Game(platform: Platform, romName: "rsgun"), mapping);

        labels.LabelText.ShouldBeDictionaryOf(
            ("ButtonX", "Vulcan"),
            ("ButtonA", "Homing"),
            ("ButtonB", "Spread"),
            ("Sword", "Sword"),
            ("ButtonY", "Homing Plasma"),
            ("AxisTriggerLeft", "Lock On Spread"));
    }

    [Fact]
    public void Load_ThreeWayComboMissing_NoPairNamesTheFullSharedTrigger_LeavesItUnlabelled()
    {
        // Same shape, but the "BUTTON1 BUTTON2 BUTTON3"="Sword" entry is missing -- all three
        // buttons still drive Sword together, but every remaining entry names only two of them,
        // so none is an exact match and Sword goes unlabelled rather than showing one arbitrarily.
        _dc.WriteGameLabels(Platform, "rsgun", """
            <InputLabels>
              <Input name="BUTTON1">Vulcan</Input>
              <Input name="BUTTON2">Homing</Input>
              <Input name="BUTTON3">Spread</Input>
              <Input name="BUTTON1 BUTTON2">Homing Plasma</Input>
              <Input name="BUTTON1 BUTTON3">Back Wide</Input>
              <Input name="BUTTON2 BUTTON3">Lock On Spread</Input>
            </InputLabels>
            """);
        ResolvedMapping mapping = Mapping(
            ("BUTTON1", ["ButtonX", "Sword", "ButtonY"]),
            ("BUTTON2", ["ButtonA", "Sword", "ButtonY", "AxisTriggerLeft"]),
            ("BUTTON3", ["ButtonB", "Sword", "AxisTriggerLeft"]));

        ResolvedLabels labels = Build().Load(Game(platform: Platform, romName: "rsgun"), mapping);

        labels.LabelText.ShouldBeDictionaryOf(
            ("ButtonX", "Vulcan"),
            ("ButtonA", "Homing"),
            ("ButtonB", "Spread"),
            ("ButtonY", "Homing Plasma"),
            ("AxisTriggerLeft", "Lock On Spread"));
        labels.LabelText.ContainsKey("Sword").ShouldBeFalse();
    }

    [Fact]
    public void Load_ButtonsShareAnInputEquallyWithNoCombination_LeavesItUnlabelled()
    {
        // The 3countb shape without its combination entry: BUTTON1 and BUTTON2 each have their
        // own generic plus an equally-direct shared claim on ButtonRightShoulder. Neither
        // button's own text was written to describe the shared trigger, so it renders
        // unlabelled rather than showing whichever button happened to be resolved last.
        _dc.WriteGameLabels(Platform, "3countb", """
            <InputLabels>
              <Input name="BUTTON1">Punch</Input>
              <Input name="BUTTON2">Kick</Input>
            </InputLabels>
            """);
        ResolvedMapping mapping = Mapping(
            ("BUTTON1", ["ButtonX", "ButtonRightShoulder"]),
            ("BUTTON2", ["ButtonA", "ButtonRightShoulder"]));

        ResolvedLabels labels = Build().Load(Game(platform: Platform, romName: "3countb"), mapping);

        labels.LabelText.ShouldBeDictionaryOf(
            ("ButtonX", "Punch"),
            ("ButtonA", "Kick"));
        labels.LabelText.ContainsKey("ButtonRightShoulder").ShouldBeFalse();
    }

    // ---- inheritable-default merge ----

    [Fact]
    public void Load_GameLabelsPresent_MergesAllDefaults()
    {
        _dc.WriteGameLabels(Platform, "OutRun", """
            <InputLabels>
              <Input name="A">Accelerate</Input>
            </InputLabels>
            """);
        _dc.WriteDefaultLabels(Platform, """
            <InputLabels>
              <Input name="Start">Pause</Input>
              <Input name="B">Brake</Input>
            </InputLabels>
            """);
        ResolvedMapping mapping = Mapping(
            ("A", ["ButtonA"]),
            ("Start", ["ButtonStart"]),
            ("B", ["ButtonB"]));

        ResolvedLabels labels = Build().Load(Game(platform: Platform, romName: "OutRun"), mapping);

        // game label kept, all defaults merged in for buttons the game doesn't define
        labels.LabelText.ShouldBeDictionaryOf(
            ("ButtonA", "Accelerate"),
            ("ButtonStart", "Pause"),
            ("ButtonB", "Brake"));
        labels.IsGameSpecific.ShouldBeTrue();
    }

    [Fact]
    public void Load_GameLabelOverridesInheritableDefaultForSameButton()
    {
        _dc.WriteGameLabels(Platform, "OutRun", """
            <InputLabels>
              <Input name="Start">Resume Race</Input>
            </InputLabels>
            """);
        _dc.WriteDefaultLabels(Platform, """
            <InputLabels>
              <Input name="Start">Pause</Input>
            </InputLabels>
            """);
        ResolvedMapping mapping = Mapping(("Start", ["ButtonStart"]));

        ResolvedLabels labels = Build().Load(Game(platform: Platform, romName: "OutRun"), mapping);

        // game's own Start wins; the inheritable default does not overwrite it
        labels.LabelText.ShouldBeDictionaryOf(("ButtonStart", "Resume Race"));
    }

    // ---- default-labels fallback ----

    [Fact]
    public void Load_NoGameLabels_FallsBackToAllDefaults_NotGameSpecific()
    {
        _dc.WriteDefaultLabels(Platform, """
            <InputLabels>
              <Input name="Start">Pause</Input>
              <Input name="A">Accelerate</Input>
            </InputLabels>
            """);
        ResolvedMapping mapping = Mapping(("Start", ["ButtonStart"]), ("A", ["ButtonA"]));

        ResolvedLabels labels = Build().Load(Game(platform: Platform, romName: "OutRun"), mapping);

        // defaults-only path takes every default regardless of inherit, and isn't game-specific
        labels.LabelText.ShouldBeDictionaryOf(
            ("ButtonStart", "Pause"),
            ("ButtonA", "Accelerate"));
        labels.IsGameSpecific.ShouldBeFalse();
    }

    [Fact]
    public void Load_NoLabelsAnywhere_ReturnsEmptyNonGameSpecific()
    {
        ResolvedLabels labels = Build().Load(Game(platform: Platform, romName: "OutRun"), Mapping());

        labels.LabelText.ShouldBeEmpty();
        labels.IsGameSpecific.ShouldBeFalse();
    }

    [Fact]
    public void Load_EmptyGameLabelsFile_TreatedAsMissing_FallsBackToDefaults()
    {
        _dc.WriteGameLabels(Platform, "OutRun", "<InputLabels></InputLabels>");
        _dc.WriteDefaultLabels(Platform, """
            <InputLabels>
              <Input name="A">Accelerate</Input>
            </InputLabels>
            """);
        ResolvedMapping mapping = Mapping(("A", ["ButtonA"]));

        ResolvedLabels labels = Build().Load(Game(platform: Platform, romName: "OutRun"), mapping);

        // an empty game file doesn't count as "the game has its own labels"
        labels.LabelText.ShouldBeDictionaryOf(("ButtonA", "Accelerate"));
        labels.IsGameSpecific.ShouldBeFalse();
    }

    // ---- MAME controls.xml source: gating, parsing, priority ----

    [Fact]
    public void Load_MameEnabledAndMameEmulator_UsesControlsXmlWhenNoLabelFile()
    {
        _dc.WriteControlsXml("""
            <dat>
              <game romname="dkong">
                <player number="1">
                  <labels>
                    <label name="P1_BUTTON1" value="Jump"/>
                  </labels>
                </player>
              </game>
            </dat>
            """);
        ResolvedMapping mapping = Mapping(("P1_BUTTON1", ["ButtonA"]));
        GameInfo game = Game(platform: Arcade, romName: "dkong", emulatorPath: MamePath);

        ResolvedLabels labels = Build(enableMame: true).Load(game, mapping);

        // controls.xml parsed (name kept as-is, "P1_" included) and translated through the mapping
        labels.LabelText.ShouldBeDictionaryOf(("ButtonA", "Jump"));
        labels.IsGameSpecific.ShouldBeTrue();
    }

    [Fact]
    public void Load_MameDisabled_ControlsXmlNotIgnored()
    {
        _dc.WriteControlsXml("""
            <dat>
              <game romname="dkong">
                <player number="1">
                  <labels>
                    <label name="P1_BUTTON1" value="Jump"/>
                  </labels>
                </player>
              </game>
            </dat>
            """);
        ResolvedMapping mapping = Mapping(("P1_BUTTON1", ["ButtonA"]));
        GameInfo game = Game(platform: Arcade, romName: "dkong", emulatorPath: MamePath);

        // EnableMame=false filters the controls.xml source out of the chain entirely
        ResolvedLabels labels = Build(enableMame: false).Load(game, mapping);

        // controls.xml parsed (name kept as-is, "P1_" included) and translated through the mapping
        labels.LabelText.ShouldBeDictionaryOf(("ButtonA", "Jump"));
        labels.IsGameSpecific.ShouldBeTrue();
    }

    [Fact]
    public void Load_MameEnabledButNonMameEmulator_ControlsXmlNotConsulted()
    {
        _dc.WriteControlsXml("""
            <dat>
              <game romname="dkong">
                <player number="1">
                  <labels>
                    <label name="P1_BUTTON1" value="Jump"/>
                  </labels>
                </player>
              </game>
            </dat>
            """);
        ResolvedMapping mapping = Mapping(("BUTTON1", ["ButtonA"]));
        // Source is in the chain (EnableMame=true) but gates itself off: emulator isn't MAME.
        GameInfo game = Game(platform: Arcade, romName: "dkong",
            emulatorPath: Path.Combine(RootDir, "Emulators", "retroarch", "retroarch.exe"));

        ResolvedLabels labels = Build(enableMame: true).Load(game, mapping);

        labels.LabelText.ShouldBeEmpty();
        labels.IsGameSpecific.ShouldBeFalse();
    }

    [Fact]
    public void Load_LabelFileAndControlsXmlBothPresent_FileLoaderWins()
    {
        // The file-based loader is first in the chain, so it takes priority over controls.xml.
        _dc.WriteGameLabels(Arcade, "dkong", """
            <InputLabels>
              <Input name="BUTTON1">Leap</Input>
            </InputLabels>
            """);
        _dc.WriteControlsXml("""
            <dat>
              <game romname="dkong">
                <player number="1">
                  <labels>
                    <label name="P1_BUTTON1" value="Jump"/>
                  </labels>
                </player>
              </game>
            </dat>
            """);
        ResolvedMapping mapping = Mapping(("BUTTON1", ["ButtonA"]));
        GameInfo game = Game(platform: Arcade, romName: "dkong", emulatorPath: MamePath);

        ResolvedLabels labels = Build(enableMame: true).Load(game, mapping);

        labels.LabelText.ShouldBeDictionaryOf(("ButtonA", "Leap"));
    }

    [Fact]
    public void Load_UserLabelsFilePresent_WinsOverDefaultsFile()
    {
        // Defaults labels file has A=Accelerate; User labels file replaces it with A=Boost.
        _dc.WriteGameLabels(Platform, "OutRun", """
            <InputLabels>
              <Input name="A">Accelerate</Input>
            </InputLabels>
            """);
        _dc.WriteUserGameLabels(Platform, "OutRun", """
            <InputLabels>
              <Input name="A">Boost</Input>
            </InputLabels>
            """);
        ResolvedMapping mapping = Mapping(("A", ["ButtonA"]));

        ResolvedLabels labels = Build().Load(Game(platform: Platform, romName: "OutRun"), mapping);

        // The User file wins — Boost, not the Defaults Accelerate
        labels.LabelText.ShouldBeDictionaryOf(("ButtonA", "Boost"));
    }

    [Fact]
    public void Load_UserEntryByRomName_WinsOverAShippedEntryThatAlsoHasAnId()
    {
        // The shipped entry names the game by its LaunchBox ID as well as its ROM name; the user's
        // names it by ROM name alone. The ID is tried first, so the user's entry has to replace the
        // shipped one whole for it to be found.
        _dc.WriteGameLabels(Platform, "OutRun", """
            <InputLabels>
              <Input name="A">Accelerate</Input>
            </InputLabels>
            """, launchBoxId: 42);
        _dc.WriteUserGameLabels(Platform, "OutRun", """
            <InputLabels>
              <Input name="A">Boost</Input>
            </InputLabels>
            """);
        ResolvedMapping mapping = Mapping(("A", ["ButtonA"]));

        ResolvedLabels labels = Build().Load(Game(platform: Platform, romName: "OutRun", launchBoxId: 42), mapping);

        labels.LabelText.ShouldBeDictionaryOf(("ButtonA", "Boost"));
    }

    // ---- control sets ----

    [Fact]
    public void Load_ControlSets_EachResolvedBesideTheDefault_OverThePlatformDefaults()
    {
        // The platform's <Defaults> sit beneath the default and each set alike; a set takes
        // nothing from the default.
        _dc.WriteDefaultLabels(Platform, """<Defaults><Input name="Start">Pause</Input></Defaults>""");
        _dc.WriteGameLabels(Platform, "OutRun", """
            <InputLabels>
              <Input name="A">Accelerate</Input>
              <ControlSet name="Low Gear"><Input name="B">Brake</Input></ControlSet>
              <ControlSet name="High Gear"><Input name="A">Cruise</Input></ControlSet>
            </InputLabels>
            """);
        ResolvedMapping mapping = Mapping(("A", ["ButtonA"]), ("B", ["ButtonB"]), ("Start", ["ButtonStart"]));

        ResolvedLabels labels = Build().Load(Game(platform: Platform, romName: "OutRun"), mapping);

        labels.LabelText.ShouldBeDictionaryOf(("ButtonA", "Accelerate"), ("ButtonStart", "Pause"));
        labels.ControlSets.Select(s => s.SetName).ShouldBe(["Low Gear", "High Gear"]);
        labels.ControlSets[0].LabelText.ShouldBeDictionaryOf(("ButtonB", "Brake"), ("ButtonStart", "Pause"));
        labels.ControlSets[1].LabelText.ShouldBeDictionaryOf(("ButtonA", "Cruise"), ("ButtonStart", "Pause"));
    }

    [Fact]
    public void Load_ControlSet_NamingAButtonThePlatformDefaultsLabel_OverridesItForThatSetOnly()
    {
        // A set speaks for a button the same way a game does: naming it beats the platform's
        // <Defaults>, and only in that set. The default and the other sets keep the platform's.
        _dc.WriteDefaultLabels(Platform, """<Defaults><Input name="Start">Pause</Input></Defaults>""");
        _dc.WriteGameLabels(Platform, "OutRun", """
            <InputLabels>
              <Input name="A">Accelerate</Input>
              <ControlSet name="Menu"><Input name="Start">Select</Input></ControlSet>
              <ControlSet name="Race"><Input name="A">Cruise</Input></ControlSet>
            </InputLabels>
            """);
        ResolvedMapping mapping = Mapping(("A", ["ButtonA"]), ("Start", ["ButtonStart"]));

        ResolvedLabels labels = Build().Load(Game(platform: Platform, romName: "OutRun"), mapping);

        labels.LabelText["ButtonStart"].ShouldBe("Pause");
        labels.ControlSets[0].LabelText.ShouldBeDictionaryOf(("ButtonStart", "Select"));
        labels.ControlSets[1].LabelText.ShouldBeDictionaryOf(("ButtonA", "Cruise"), ("ButtonStart", "Pause"));
    }

    [Fact]
    public void Load_EmptyUserEntry_OverAGameWithSets_FallsThroughToThePlatformDefaults()
    {
        // A User entry replaces the shipped one whole, sets and all, so an empty one clears the
        // game's labels and it falls through to the platform's <Defaults>, as it did before sets.
        _dc.WriteDefaultLabels(Platform, """<Defaults><Input name="Start">Pause</Input></Defaults>""");
        _dc.WriteGameLabels(Platform, "OutRun", """
            <InputLabels>
              <Input name="A">Accelerate</Input>
              <ControlSet name="High Gear"><Input name="A">Cruise</Input></ControlSet>
            </InputLabels>
            """);
        _dc.WriteUserGameLabels(Platform, "OutRun", "<InputLabels />");
        ResolvedMapping mapping = Mapping(("A", ["ButtonA"]), ("Start", ["ButtonStart"]));

        ResolvedLabels labels = Build().Load(Game(platform: Platform, romName: "OutRun"), mapping);

        labels.IsGameSpecific.ShouldBeFalse();
        labels.LabelText.ShouldBeDictionaryOf(("ButtonStart", "Pause"));
        labels.ControlSets.ShouldBeEmpty();
    }

    [Fact]
    public void Load_UserEntryWithSomeOfTheSets_ReplacesTheShippedEntryWhole()
    {
        // The User entry is the whole entry: its default and the one set it keeps, with the set
        // it leaves out gone, and nothing of the shipped default or sets showing through.
        WriteOutRunWithSets("OutRun");
        _dc.WriteUserGameLabels(Platform, "OutRun", """
            <InputLabels>
              <Input name="A">Mine</Input>
              <ControlSet name="High Gear"><Input name="A">Mine Cruise</Input></ControlSet>
            </InputLabels>
            """);
        ResolvedMapping mapping = Mapping(("A", ["ButtonA"]), ("B", ["ButtonB"]));

        ResolvedLabels labels = Build().Load(Game(platform: Platform, romName: "OutRun"), mapping);

        labels.LabelText.ShouldBeDictionaryOf(("ButtonA", "Mine"));
        labels.ControlSets.Select(s => s.SetName).ShouldBe(["High Gear"]);
        labels.ControlSets[0].LabelText.ShouldBeDictionaryOf(("ButtonA", "Mine Cruise"));
    }

    [Fact]
    public void Load_UserEntryWithoutSets_DropsTheShippedSets()
    {
        WriteOutRunWithSets("OutRun");
        _dc.WriteUserGameLabels(Platform, "OutRun", """<InputLabels><Input name="A">Mine</Input></InputLabels>""");
        ResolvedMapping mapping = Mapping(("A", ["ButtonA"]), ("B", ["ButtonB"]));

        ResolvedLabels labels = Build().Load(Game(platform: Platform, romName: "OutRun"), mapping);

        labels.LabelText.ShouldBeDictionaryOf(("ButtonA", "Mine"));
        labels.ControlSets.ShouldBeEmpty();
    }

    [Fact]
    public void Load_ControlSets_FoundByLaunchBoxId_WhenRomNameDoesNotMatch()
    {
        WriteOutRunWithSets("OutRun (USA, Europe)", launchBoxId: 42);

        ResolvedLabels labels = Build().Load(
            Game(platform: Platform, romName: "a-renamed-rom", launchBoxId: 42), Mapping(("A", ["ButtonA"]), ("B", ["ButtonB"])));

        labels.ControlSets.Select(s => s.SetName).ShouldBe(["Low Gear", "High Gear"]);
    }

    [Fact]
    public void Load_ControlSets_FoundByAFuzzyRomNameMatch()
    {
        WriteOutRunWithSets("OutRun");

        ResolvedLabels labels = Build().Load(
            Game(platform: Platform, romName: "OutRun (USA, Europe)"), Mapping(("A", ["ButtonA"]), ("B", ["ButtonB"])));

        labels.ControlSets.Select(s => s.SetName).ShouldBe(["Low Gear", "High Gear"]);
    }

    [Fact]
    public void Load_ControlSets_InheritedByACloneFromItsParent()
    {
        WriteOutRunWithSets("OutRun");

        ResolvedLabels labels = Build().Load(
            Game(platform: Platform, romName: "outrunp", cloneOf: "OutRun"), Mapping(("A", ["ButtonA"]), ("B", ["ButtonB"])));

        labels.ControlSets.Select(s => s.SetName).ShouldBe(["Low Gear", "High Gear"]);
        labels.ControlSets[0].LabelText.ShouldBeDictionaryOf(("ButtonB", "Brake"));
    }

    [Fact]
    public void Load_ControlSetNamingAPortByItsTagAndMask_OverridesTheDefaultWrittenBare()
    {
        // As for a game's own default: a set naming escounts' Bonus port by tag and mask is the
        // same label as the platform default naming it bare, so it overrides it without a clash
        _dc.WriteDefaultLabels(Arcade, """
            <InputLabels>
              <Input name="OTHER">Bonus</Input>
            </InputLabels>
            """);
        _dc.WriteGameLabels(Arcade, "escounts", """
            <InputLabels>
              <ControlSet name="Round 2"><Input name="OTHER:STROBE1:16">Mine</Input></ControlSet>
            </InputLabels>
            """);
        var aliases = new Dictionary<string, string> { ["OTHER:STROBE1:16"] = "OTHER" };
        ResolvedMapping mapping = Mapping(("OTHER", ["AxisTriggerRight"])) with { ButtonAliases = aliases };
        var logger = new ErrorRecordingLogger();

        ResolvedLabels labels = Build(logger: logger).Load(Game(platform: Arcade, romName: "escounts"), mapping);

        labels.ControlSets.Single().LabelText.ShouldBeDictionaryOf(("AxisTriggerRight", "Mine"));
        logger.Errors.ShouldBeEmpty();
    }

    /// <summary>A game with a default and two sets, as the shipped file would hold it.</summary>
    private void WriteOutRunWithSets(string romName, int? launchBoxId = null) =>
        _dc.WriteGameLabels(Platform, romName, """
            <InputLabels>
              <Input name="A">Accelerate</Input>
              <ControlSet name="Low Gear"><Input name="B">Brake</Input></ControlSet>
              <ControlSet name="High Gear"><Input name="A">Cruise</Input></ControlSet>
            </InputLabels>
            """, launchBoxId);

    // ---- LaunchBoxId-based lookup ----

    [Fact]
    public void Load_GameMatchedByLaunchBoxId_WhenRomNameDoesNotMatchEntryName()
    {
        // The entry's name attribute is the canonical No-Intro name; the ROM on disk may differ.
        // Matching by id lets the entry be found regardless of the ROM filename.
        _dc.WriteGameLabels(Platform, "OutRun (USA, Europe)", """
            <InputLabels>
              <Input name="A">Brake</Input>
            </InputLabels>
            """, launchBoxId: 42);
        ResolvedMapping mapping = Mapping(("A", ["ButtonA"]));
        GameInfo game = Game(platform: Platform, romName: "OutRun", launchBoxId: 42);

        ResolvedLabels labels = Build().Load(game, mapping);

        labels.LabelText.ShouldBeDictionaryOf(("ButtonA", "Brake"));
        labels.IsGameSpecific.ShouldBeTrue();
    }

    // ---- Fuzzy romName matching ----

    [Fact]
    public void Load_FuzzyMatch_BareEntryFoundByBracketedRomName()
    {
        // Entry uses the bare title; ROM on disk has a region tag. Fuzzy match strips the
        // ROM's brackets so "OutRun (USA, Europe)" finds the "OutRun" entry.
        _dc.WriteGameLabels(Platform, "OutRun", """
            <InputLabels>
              <Input name="A">Brake</Input>
            </InputLabels>
            """);
        ResolvedMapping mapping = Mapping(("A", ["ButtonA"]));
        GameInfo game = Game(platform: Platform, romName: "OutRun (USA, Europe)");

        ResolvedLabels labels = Build().Load(game, mapping);

        labels.LabelText.ShouldBeDictionaryOf(("ButtonA", "Brake"));
        labels.IsGameSpecific.ShouldBeTrue();
    }

    [Fact]
    public void Load_FuzzyMatch_BracketedEntryFoundByBareRomName()
    {
        // Entry was written with a region tag; ROM on disk is bare. Fuzzy match strips the
        // entry's brackets so "OutRun" finds the "OutRun (USA, Europe)" entry.
        _dc.WriteGameLabels(Platform, "OutRun (USA, Europe)", """
            <InputLabels>
              <Input name="A">Brake</Input>
            </InputLabels>
            """);
        ResolvedMapping mapping = Mapping(("A", ["ButtonA"]));
        GameInfo game = Game(platform: Platform, romName: "OutRun");

        ResolvedLabels labels = Build().Load(game, mapping);

        labels.LabelText.ShouldBeDictionaryOf(("ButtonA", "Brake"));
        labels.IsGameSpecific.ShouldBeTrue();
    }

    [Fact]
    public void Load_FuzzyMatch_BothBracketedDifferently_StillMatch()
    {
        // Entry and ROM both have region tags but different ones. Both normalize to the same
        // bare title, so the match succeeds.
        _dc.WriteGameLabels(Platform, "OutRun (USA, Europe)", """
            <InputLabels>
              <Input name="A">Brake</Input>
            </InputLabels>
            """);
        ResolvedMapping mapping = Mapping(("A", ["ButtonA"]));
        GameInfo game = Game(platform: Platform, romName: "OutRun (USA)");

        ResolvedLabels labels = Build().Load(game, mapping);

        labels.LabelText.ShouldBeDictionaryOf(("ButtonA", "Brake"));
        labels.IsGameSpecific.ShouldBeTrue();
    }

    [Fact]
    public void Load_FuzzyMatch_NormalizationDoesNotOverMatch_UnrelatedTitles()
    {
        // Fuzzy match only strips brackets — it does not do substring or similarity matching.
        // "Sonic" should not match an "OutRun" entry.
        _dc.WriteGameLabels(Platform, "OutRun", """
            <InputLabels>
              <Input name="A">Brake</Input>
            </InputLabels>
            """);
        ResolvedMapping mapping = Mapping(("A", ["ButtonA"]));
        GameInfo game = Game(platform: Platform, romName: "Sonic (USA)");

        ResolvedLabels labels = Build().Load(game, mapping);

        labels.LabelText.ShouldBeEmpty();
        labels.IsGameSpecific.ShouldBeFalse();
    }

    // ---- User <Defaults> block merging ----

    [Fact]
    public void Load_UserDefaultsBlockOverridesDefaultsBlock_PerButton()
    {
        // User <Defaults> wins per-button: Start is overridden; B is not present in User so
        // the Defaults entry is kept.
        _dc.WriteDefaultLabels(Platform, """
            <InputLabels>
              <Input name="Start">Pause</Input>
              <Input name="B">Cancel</Input>
            </InputLabels>
            """);
        _dc.WriteUserDefaultLabels(Platform, """
            <InputLabels>
              <Input name="Start">Resume</Input>
            </InputLabels>
            """);
        ResolvedMapping mapping = Mapping(("Start", ["ButtonStart"]), ("B", ["ButtonB"]));

        ResolvedLabels labels = Build().Load(Game(platform: Platform, romName: "Unknown"), mapping);

        labels.LabelText.ShouldBeDictionaryOf(
            ("ButtonStart", "Resume"),
            ("ButtonB", "Cancel"));
        labels.IsGameSpecific.ShouldBeFalse();
    }

    [Fact]
    public void Load_GameWithItsOwnLabels_TakesTheUserDefaultsOverTheShippedOnes()
    {
        // game, then User <Defaults>, then shipped: C is the game's, Start the user's, B the
        // shipped default no one else named
        _dc.WriteDefaultLabels(Platform, """
            <InputLabels>
              <Input name="Start">Pause</Input>
              <Input name="B">Cancel</Input>
              <Input name="C">Shipped C</Input>
            </InputLabels>
            """);
        _dc.WriteUserDefaultLabels(Platform, """
            <InputLabels>
              <Input name="Start">Resume</Input>
              <Input name="C">User C</Input>
            </InputLabels>
            """);
        _dc.WriteGameLabels(Platform, "OutRun", """
            <InputLabels>
              <Input name="A">Gas</Input>
              <Input name="C">Game C</Input>
            </InputLabels>
            """);
        ResolvedMapping mapping = Mapping(
            ("Start", ["ButtonStart"]), ("A", ["ButtonA"]), ("B", ["ButtonB"]), ("C", ["ButtonX"]));

        ResolvedLabels labels = Build().Load(Game(platform: Platform, romName: "OutRun"), mapping);

        labels.LabelText.ShouldBeDictionaryOf(
            ("ButtonStart", "Resume"),
            ("ButtonA", "Gas"),
            ("ButtonB", "Cancel"),
            ("ButtonX", "Game C"));
        labels.IsGameSpecific.ShouldBeTrue();
    }

    [Fact]
    public void Load_UserDefaultNamesTheShippedOnesButtonsInAnotherOrder_OverridesItWithoutAClash()
    {
        // the two tiers are layers: the User entry overriding the shipped one is what it is for,
        // however each spells the combination
        _dc.WriteDefaultLabels(Platform, """
            <InputLabels>
              <Input name="A B">Pause</Input>
            </InputLabels>
            """);
        _dc.WriteUserDefaultLabels(Platform, """
            <InputLabels>
              <Input name="B A">Resume</Input>
            </InputLabels>
            """);
        ResolvedMapping mapping = Mapping(("A", ["ButtonStart"]), ("B", ["ButtonStart"]));
        var logger = new ErrorRecordingLogger();

        ResolvedLabels labels = Build(logger: logger).Load(Game(platform: Platform, romName: "Unknown"), mapping);

        labels.LabelText.ShouldBeDictionaryOf(("ButtonStart", "Resume"));
        logger.Errors.ShouldBeEmpty();
    }

    [Fact]
    public void Load_UserDefaultNamesTheShippedOnesPortByItsTagAndMask_OverridesItWithoutAClash()
    {
        // Arcade's shipped default names escounts' Bonus port bare; a User default names it by tag
        // and mask, which only the mapping can say is the same port
        _dc.WriteDefaultLabels(Arcade, """
            <InputLabels>
              <Input name="OTHER">Bonus</Input>
            </InputLabels>
            """);
        _dc.WriteUserDefaultLabels(Arcade, """
            <InputLabels>
              <Input name="OTHER:STROBE1:16">Mine</Input>
            </InputLabels>
            """);
        ResolvedMapping mapping = Mapping(("OTHER", ["AxisTriggerRight"]))
            with { ButtonAliases = new Dictionary<string, string> { ["OTHER:STROBE1:16"] = "OTHER" } };
        var logger = new ErrorRecordingLogger();

        ResolvedLabels labels = Build(logger: logger).Load(Game(platform: Arcade, romName: "escounts"), mapping);

        labels.LabelText.ShouldBeDictionaryOf(("AxisTriggerRight", "Mine"));
        logger.Errors.ShouldBeEmpty();
    }
}
