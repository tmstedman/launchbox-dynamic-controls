using DynamicControls.Composition;
using DynamicControls.Config;
using DynamicControls.InputMapping;
using static DynamicControls.Core.TestHelpers.InputMapping.InputMappingFixtures;

namespace DynamicControls.Core.IntegrationTests.Subsystem;

/// <summary>
/// Verifies the input-mapping pipeline with its real internal wiring intact:
/// <see cref="ControllersFileReader"/> (XML parsing) → <see cref="InputMappingLoader"/> (layer
/// and platform merge) → <see cref="ControllerInheritance"/> (inheritFrom chains) →
/// <see cref="PerGameMappingProvider"/> /
/// <see cref="PlatformDefaultMappingProvider"/> (provider chain) → <see cref="InputMappingProviders"/>
/// (priority + filtering) → <see cref="InputMappingResolver"/> (forward/reverse build +
/// <see cref="AnalogToDigitalMirror"/>) → <see cref="InputMappingService"/>
/// (orchestration + natural-map splicing). Each test stages Controllers.xml and game entries in
/// an in-memory <see cref="MockFileSystem"/> and asserts on the fully-resolved
/// <see cref="ResolvedMapping"/>. Stub <see cref="IInputMappingProvider"/>
/// instances are injected when a test needs to exercise the middle-priority position or a remap
/// of the platform default without dragging in the
/// RetroArch or MAME plugin internals (each of which warrants its own subsystem suite).
/// </summary>
public class InputMappingSubsystemTests
{
    private const string Platform = "Sega Genesis";
    private static readonly string RootDir = Path.DirectorySeparatorChar + "dc";

    private readonly MockDynamicControlsFilesystem _dc = new(RootDir);

    // ---- factory helpers ----

    /// <summary>Uses the production factory so loader/resolver/providers/service wiring under test
    /// matches what the rest of the system uses. <see cref="PerGameMappingProvider"/> and
    /// <see cref="PlatformDefaultMappingProvider"/> are framework-fixed — the factory always wires
    /// them — so the suite only controls the middle (where RetroArch and MAME live in
    /// production).</summary>
    private InputMappingService Build(IInputMappingProvider? provider = null, ILogger? logger = null) =>
        InputMappingFactory.Create(
            _dc.Lfs,
            _dc.Fs,
            logger ?? new NullLogger(),
            providers: provider == null ? [] : [provider]);

    // ---- provider priority ----

    [Fact]
    public void Load_NoPlatformAndNoGame_ReturnsEmptyMapping()
    {
        // No Controllers.xml, no game entry, no middle provider. Every provider declines;
        // the service falls back to an empty config rather than throwing.
        ResolvedMapping mapping = Build().Load(Game(platform: Platform));

        mapping.Platform.ShouldBe(Platform);
        mapping.Controller.ShouldBeNull();
        mapping.ButtonToInput.ShouldBeEmpty();
        mapping.InputToButton.ShouldBeEmpty();
    }

    [Fact]
    public void Load_GameEntryPresent_WinsOverMiddleAndPlatformDefault()
    {
        _dc.WritePlatform(Platform, """
            <Controllers default="Pad">
              <Controller name="Pad">
                <Mapping name="A" input="ButtonA" />
              </Controller>
            </Controllers>
            """);
        _dc.WriteGameMapping(Platform, "OutRun", """
            <Game>
              <Mapping name="A" input="ButtonStart" />
            </Game>
            """);
        var middle = new StubMappingProvider(MappingConfig(mappings: [("A", "ButtonY")]));

        ResolvedMapping mapping = Build(middle).Load(Game(romName: "OutRun"));

        // Per-game override wins — A drives ButtonStart, not the platform default's ButtonA
        // nor the middle provider's ButtonY.
        mapping.ButtonToInput["A"].ShouldBe(["ButtonStart"]);
    }

    [Fact]
    public void Load_GameEntryMissing_MiddleProviderPresent_WinsOverPlatformDefault()
    {
        _dc.WritePlatform(Platform, """
            <Controllers default="Pad">
              <Controller name="Pad">
                <Mapping name="A" input="ButtonA" />
              </Controller>
            </Controllers>
            """);
        var middle = new StubMappingProvider(MappingConfig(mappings: [("A", "ButtonY")]));

        ResolvedMapping mapping = Build(middle).Load(Game(romName: "OutRun"));

        mapping.ButtonToInput["A"].ShouldBe(["ButtonY"]);
    }

    [Fact]
    public void Load_GameEntryMissing_MiddleProviderDeclines_FallsThroughToPlatformDefault()
    {
        _dc.WritePlatform(Platform, """
            <Controllers default="Pad">
              <Controller name="Pad">
                <Mapping name="A" input="ButtonA" />
              </Controller>
            </Controllers>
            """);
        var middle = new StubMappingProvider(returns: null);

        ResolvedMapping mapping = Build(middle).Load(Game(romName: "OutRun"));

        mapping.ButtonToInput["A"].ShouldBe(["ButtonA"]);
        mapping.Controller.ShouldBe("Pad");
    }

    // ---- per-game overlay onto baseline controller ----

    [Fact]
    public void Load_PerGameMapping_ReplacesBaselineEntriesByName_PreservesUnrelatedNames()
    {
        _dc.WritePlatform(Platform, """
            <Controllers default="Pad">
              <Controller name="Pad">
                <Mapping name="A" input="ButtonA" />
                <Mapping name="B" input="ButtonB" />
                <Mapping name="Start" input="ButtonStart" />
              </Controller>
            </Controllers>
            """);
        // Per-game overrides A; B and Start should survive from the baseline.
        _dc.WriteGameMapping(Platform, "OutRun", """
            <Game>
              <Mapping name="A" input="ButtonY" />
            </Game>
            """);

        ResolvedMapping mapping = Build().Load(Game(romName: "OutRun"));

        mapping.ButtonToInput.ShouldBeDictionaryOf(
            ("A", ["ButtonY"]),
            ("B", ["ButtonB"]),
            ("Start", ["ButtonStart"]));
    }

    [Fact]
    public void Load_PerGameUnmap_DropsBaselineEntryWithoutReplacement()
    {
        // <Unmap name="A" /> in the game entry removes A from the baseline mapping entirely —
        // parity with RetroArch's -1 sentinel. Other Names survive.
        _dc.WritePlatform(Platform, """
            <Controllers default="Pad">
              <Controller name="Pad">
                <Mapping name="A" input="ButtonA" />
                <Mapping name="B" input="ButtonB" />
                <Mapping name="Start" input="ButtonStart" />
              </Controller>
            </Controllers>
            """);
        _dc.WriteGameMapping(Platform, "OutRun", """
            <Game>
              <Unmap name="A" />
            </Game>
            """);

        ResolvedMapping mapping = Build().Load(Game(romName: "OutRun"));

        mapping.ButtonToInput.ShouldBeDictionaryOf(
            ("B", ["ButtonB"]),
            ("Start", ["ButtonStart"]));
        mapping.InputToButton.ShouldBeDictionaryOf(
            ("ButtonB", "B"),
            ("ButtonStart", "Start"));
    }

    // ---- AnalogToDigital cascade ----

    [Fact]
    public void Load_PerGameOmitsAnalogToDigital_InheritsFromBaselineController_AndMirrorApplied()
    {
        // Baseline controller declares analogToDigital="left"; game entry inherits it,
        // and the resolver's AnalogToDigitalMirror appends AxisLeftStickUp to the same
        // platform button that drives ButtonDpadUp.
        _dc.WritePlatform(Platform, """
            <Controllers default="Pad">
              <Controller name="Pad" analogToDigital="left">
                <Mapping name="Up" input="ButtonDpadUp" />
              </Controller>
            </Controllers>
            """);
        _dc.WriteGameMapping(Platform, "OutRun", """
            <Game>
              <Mapping name="A" input="ButtonA" />
            </Game>
            """);

        ResolvedMapping mapping = Build().Load(Game(romName: "OutRun"));

        mapping.AnalogToDigital.ShouldBe(AnalogToDigitalMode.Left);
        mapping.ButtonToInput["Up"].ShouldBe(["ButtonDpadUp", "AxisLeftStickUp"]);
    }

    [Fact]
    public void Load_GameEntrySaysAnalogToDigitalNone_TheControllersMirrorIsOff()
    {
        // The controller mirrors the d-pad onto the left stick; a game whose stick does something
        // else switches it off with analogToDigital="none", read through the real loader.
        _dc.WritePlatform(Platform, """
            <Controllers default="Pad">
              <Controller name="Pad" analogToDigital="left">
                <Mapping name="Up" input="ButtonDpadUp" />
              </Controller>
            </Controllers>
            """);
        _dc.WriteGameMapping(Platform, "OutRun", """
            <Game analogToDigital="none" />
            """);

        ResolvedMapping mapping = Build().Load(Game(romName: "OutRun"));

        mapping.AnalogToDigital.ShouldBeNull();
        mapping.ButtonToInput["Up"].ShouldBe(["ButtonDpadUp"]);
    }

    [Fact]
    public void Load_PerGameSetsAnalogToDigitalItsControllerLacks_TheNaturalStateMirrorsToo()
    {
        // The mirror describes the hardware, not a remap, so the natural state takes the file's
        // value of it. Were it left at the controller's (none), the stick directions the file's
        // mirror reaches would have no natural button and read as moved there by a remap.
        _dc.WritePlatform(Platform, """
            <Controllers default="Pad">
              <Controller name="Pad">
                <Mapping name="Up" input="ButtonDpadUp" />
              </Controller>
            </Controllers>
            """);
        _dc.WriteGameMapping(Platform, "OutRun", """
            <Game analogToDigital="left">
              <Mapping name="A" input="ButtonA" />
            </Game>
            """);

        ResolvedMapping mapping = Build().Load(Game(romName: "OutRun"));

        mapping.ButtonToInput["Up"].ShouldBe(["ButtonDpadUp", "AxisLeftStickUp"]);
        mapping.NaturalButtonToInput["Up"].ShouldBe(["ButtonDpadUp", "AxisLeftStickUp"]);
        mapping.NaturalInputToButton["AxisLeftStickUp"].ShouldBe("Up");
    }

    // ---- controller selection ----

    [Fact]
    public void Load_PerGameSelectsNonDefaultController_OverlaysOnThatBaseline()
    {
        // 6-Button uses inheritFrom="Pad" so it prepends Pad's A mapping, then adds X.
        // The per-game override replaces A; X survives from the inherited baseline.
        _dc.WritePlatform(Platform, """
            <Controllers default="Pad">
              <Controller name="Pad">
                <Mapping name="A" input="ButtonA" />
              </Controller>
              <Controller name="6-Button" inheritFrom="Pad">
                <Mapping name="X" input="ButtonX" />
              </Controller>
            </Controllers>
            """);
        _dc.WriteGameMapping(Platform, "OutRun", """
            <Game inheritFrom="6-Button">
              <Mapping name="A" input="ButtonY" />
            </Game>
            """);

        ResolvedMapping mapping = Build().Load(Game(romName: "OutRun"));

        mapping.Controller.ShouldBe("6-Button");
        // 6-Button's resolved baseline (A from Pad + X own) is overlaid by the per-game mapping.
        // The exact-dict assertion also catches any accidental cross-controller bleed.
        mapping.ButtonToInput.ShouldBeDictionaryOf(
            ("A", ["ButtonY"]),
            ("X", ["ButtonX"]));
    }

    [Fact]
    public void Load_PerGameSelectsTransitivelyInheritingController_AccumulatesWholeChain()
    {
        // 6-Button inheritFrom 3-Button inheritFrom 2-Button. Selecting 6-Button must resolve the
        // whole chain through the real loader: I/II from 2-Button (grandparent), III from 3-Button
        // (parent), IV from 6-Button's own. This is the discriminator against one-level inheritance,
        // where the grandparent (2-Button) entries would be missing.
        _dc.WritePlatform(Platform, """
            <Controllers default="2-Button">
              <Controller name="2-Button">
                <Mapping name="I" input="ButtonB" />
                <Mapping name="II" input="ButtonA" />
              </Controller>
              <Controller name="3-Button" inheritFrom="2-Button">
                <Mapping name="III" input="ButtonX" />
              </Controller>
              <Controller name="6-Button" inheritFrom="3-Button">
                <Mapping name="IV" input="ButtonY" />
              </Controller>
            </Controllers>
            """);
        _dc.WriteGameMapping(Platform, "Fatal Fury", """
            <Game inheritFrom="6-Button" />
            """);

        ResolvedMapping mapping = Build().Load(Game(romName: "Fatal Fury"));

        mapping.Controller.ShouldBe("6-Button");
        mapping.ButtonToInput.ShouldBeDictionaryOf(
            ("I", ["ButtonB"]),      // grandparent (2-Button)
            ("II", ["ButtonA"]),     // grandparent (2-Button)
            ("III", ["ButtonX"]),    // parent (3-Button)
            ("IV", ["ButtonY"]));    // own (6-Button)
    }

    [Fact]
    public void Load_PlatformInheritsSharedBaseFile_ResolvesThroughRealLoader()
    {
        // The platform's Controllers file is a one-line pointer at a shared base file; the base
        // holds the actual 2/3/6-Button chain. Selecting 6-Button must resolve root-level file
        // inheritFrom AND controller-level transitive inheritFrom (which crosses the file boundary)
        // through the real loader, accumulating every ancestor's mappings.
        _dc.WritePlatform("_NEC Pad", """
            <Controllers default="2-Button">
              <Controller name="2-Button">
                <Mapping name="I" input="ButtonB" />
                <Mapping name="II" input="ButtonA" />
              </Controller>
              <Controller name="3-Button" inheritFrom="2-Button">
                <Mapping name="III" input="ButtonX" />
              </Controller>
              <Controller name="6-Button" inheritFrom="3-Button">
                <Mapping name="IV" input="ButtonY" />
              </Controller>
            </Controllers>
            """);
        _dc.WritePlatform(Platform, """<Controllers inheritFrom="_NEC Pad" />""");
        _dc.WriteGameMapping(Platform, "Fatal Fury", """
            <Game inheritFrom="6-Button" />
            """);

        ResolvedMapping mapping = Build().Load(Game(romName: "Fatal Fury"));

        mapping.Controller.ShouldBe("6-Button");
        mapping.ButtonToInput.ShouldBeDictionaryOf(
            ("I", ["ButtonB"]),
            ("II", ["ButtonA"]),
            ("III", ["ButtonX"]),
            ("IV", ["ButtonY"]));
    }

    [Fact]
    public void Load_PlatformAddsNewDefaultControllerOverBaseFile_OverridesInheritedDefault()
    {
        // The platform's own Controllers file inherits a shared base whose "Pad" is the default,
        // but also declares its own new controller and names it default (e.g. a CD add-on platform
        // introducing a controller the base platform never had). No per-game mapping selects a
        // controller explicitly, so PlatformDefaultMappingProvider falls back to whichever controller
        // resolves as the platform default — this must be the platform file's own, not the base's.
        _dc.WritePlatform("_SharedBase", """
            <Controllers default="Pad">
              <Controller name="Pad">
                <Mapping name="A" input="ButtonA" />
              </Controller>
            </Controllers>
            """);
        _dc.WritePlatform(Platform, """
            <Controllers default="CD-Pad" inheritFrom="_SharedBase">
              <Controller name="CD-Pad">
                <Mapping name="A" input="ButtonB" />
              </Controller>
            </Controllers>
            """);

        ResolvedMapping mapping = Build().Load(Game());

        mapping.Controller.ShouldBe("CD-Pad");
        mapping.ButtonToInput.ShouldBeDictionaryOf(("A", ["ButtonB"]));
    }

    [Fact]
    public void Load_PerGameSelectsUnknownController_FallsBackToPlatformDefault()
    {
        _dc.WritePlatform(Platform, """
            <Controllers default="Pad">
              <Controller name="Pad">
                <Mapping name="A" input="ButtonA" />
              </Controller>
            </Controllers>
            """);
        _dc.WriteGameMapping(Platform, "OutRun", """
            <Game inheritFrom="DoesNotExist">
              <Mapping name="A" input="ButtonY" />
            </Game>
            """);

        ResolvedMapping mapping = Build().Load(Game(romName: "OutRun"));

        mapping.Controller.ShouldBe("Pad");
        mapping.ButtonToInput["A"].ShouldBe(["ButtonY"]);
    }

    [Fact]
    public void Load_PerGameSelectsUnknownController_TheFallbackControllersControlsStillApply()
    {
        // The mappings and the controls are reached by different routes — mappings come from the
        // baseline the provider already resolved, controls from a second lookup by name. They agree
        // only because PerGameMappingProvider overwrites the requested name with the resolved
        // one. Without that, a game naming a controller that does not exist would get the default
        // variant's buttons and no controls at all.
        _dc.WritePlatform(Platform, """
            <Controllers default="Pad">
              <Controller name="Pad">
                <Control name="Dpad-Any" mappings="Dpad-Up Dpad-Down" />
                <Mapping name="Dpad-Up" input="ButtonDpadUp" />
                <Mapping name="Dpad-Down" input="ButtonDpadDown" />
              </Controller>
            </Controllers>
            """);
        _dc.WriteGameMapping(Platform, "OutRun", """
            <Game inheritFrom="DoesNotExist" />
            """);

        ResolvedMapping mapping = Build().Load(Game(romName: "OutRun"));

        mapping.Controller.ShouldBe("Pad");
        mapping.ButtonToInput["Dpad-Any"].ShouldBe(["ButtonDpadUp", "ButtonDpadDown"]);
    }

    [Fact]
    public void Load_GameEntryDeclaresAControl_ItReachesWhatItsMembersReachAfterTheRemap()
    {
        // The controller says Dpad-Any is three directions; the game redefines it as the vertical
        // pair and adds a control of its own over two face buttons, one of which it moves. Each
        // control is read last, against wherever the entry left its members.
        _dc.WritePlatform(Platform, """
            <Controllers default="Pad">
              <Controller name="Pad">
                <Control name="Dpad-Any" mappings="Dpad-Up Dpad-Down Dpad-Left" />
                <Mapping name="Dpad-Up" input="ButtonDpadUp" />
                <Mapping name="Dpad-Down" input="ButtonDpadDown" />
                <Mapping name="Dpad-Left" input="ButtonDpadLeft" />
                <Mapping name="A" input="ButtonA" />
                <Mapping name="B" input="ButtonB" />
              </Controller>
            </Controllers>
            """);
        _dc.WriteGameMapping(Platform, "OutRun", """
            <Game>
              <Control name="Dpad-Any" mappings="Dpad-Up Dpad-Down" />
              <Control name="Pedals" mappings="A B" />
              <Mapping name="A" input="ButtonX" />
            </Game>
            """);

        ResolvedMapping mapping = Build().Load(Game(romName: "OutRun"));

        mapping.ButtonToInput["Dpad-Any"].ShouldBe(["ButtonDpadUp", "ButtonDpadDown"]);
        mapping.ButtonToInput["Pedals"].ShouldBe(["ButtonX", "ButtonB"]);
    }

    [Fact]
    public void Load_GameEntryUnmapsAControl_ItReachesNothing()
    {
        // A control is a platform button like any other, so a game leaving it unbound drops it
        // while the buttons it stood for keep their own bindings.
        _dc.WritePlatform(Platform, """
            <Controllers>
              <Controller name="Pad">
                <Control name="Dpad-Any" mappings="Dpad-Up Dpad-Down" />
                <Mapping name="Dpad-Up" input="ButtonDpadUp" />
                <Mapping name="Dpad-Down" input="ButtonDpadDown" />
              </Controller>
            </Controllers>
            """);
        _dc.WriteGameMapping(Platform, "OutRun", """
            <Game>
              <Unmap name="Dpad-Any" />
            </Game>
            """);

        ResolvedMapping mapping = Build().Load(Game(romName: "OutRun"));

        mapping.ButtonToInput.ContainsKey("Dpad-Any").ShouldBeFalse();
        mapping.ButtonToInput["Dpad-Up"].ShouldBe(["ButtonDpadUp"]);
    }

    [Fact]
    public void Load_ControllerUnmapsAnInheritedControl_ItReachesNothing()
    {
        // A controller can drop a control its base declares, as a game can — read here through the
        // controller's own controls rather than a provider's, the route a game entry never takes.
        _dc.WritePlatform(Platform, """
            <Controllers default="6-Button">
              <Controller name="3-Button">
                <Control name="Dpad-Any" mappings="Dpad-Up Dpad-Down" />
                <Mapping name="Dpad-Up" input="ButtonDpadUp" />
                <Mapping name="Dpad-Down" input="ButtonDpadDown" />
              </Controller>
              <Controller name="6-Button" inheritFrom="3-Button">
                <Unmap name="Dpad-Any" />
              </Controller>
            </Controllers>
            """);

        ResolvedMapping mapping = Build().Load(Game(romName: "OutRun"));

        mapping.ButtonToInput.ContainsKey("Dpad-Any").ShouldBeFalse();
        mapping.ButtonToInput["Dpad-Up"].ShouldBe(["ButtonDpadUp"]);
    }

    // ---- a provider's remap + natural-map splicing ----

    [Fact]
    public void Load_ProviderRemaps_NaturalMapsRetainTheControllerNotTheRemap()
    {
        // Controller: A→ButtonA. The provider swaps A→ButtonStart. NaturalButtonToInput must
        // reflect the controller as declared ("A is naturally ButtonA"), even though the active
        // ButtonToInput shows the remapped view ("A is now ButtonStart"). This lets
        // VisibilityEvaluator detect that ButtonA's natural physical button is still present in
        // the mapping (via Naturals) after its action has been remapped away.
        _dc.WritePlatform(Platform, """
            <Controllers default="Pad">
              <Controller name="Pad">
                <Mapping name="A" input="ButtonA" />
              </Controller>
            </Controllers>
            """);
        var emulator = new StubRemapProvider((_, baseline) => MappingConfig(
            controller: baseline.Controller,
            mappings: [("A", "ButtonStart")]));

        ResolvedMapping mapping = Build(emulator).Load(Game(romName: "OutRun"));

        mapping.ButtonToInput["A"].ShouldBe(["ButtonStart"]);
        mapping.NaturalButtonToInput["A"].ShouldBe(["ButtonA"]);
        mapping.NaturalInputToButton["ButtonA"].ShouldBe("A");
        mapping.InputToButton.ContainsKey("ButtonA").ShouldBeFalse();
    }

    [Fact]
    public void Load_ProviderDeclines_NothingRemapped_NaturalsEqualActive()
    {
        _dc.WritePlatform(Platform, """
            <Controllers default="Pad">
              <Controller name="Pad">
                <Mapping name="A" input="ButtonA" />
              </Controller>
            </Controllers>
            """);
        var emulator = new StubRemapProvider((_, _) => null);

        ResolvedMapping mapping = Build(emulator).Load(Game(romName: "OutRun"));

        mapping.ButtonToInput.ShouldBe(mapping.NaturalButtonToInput);
        mapping.InputToButton.ShouldBe(mapping.NaturalInputToButton);
    }

    private const string MirroredPad = """
        <Controllers default="Pad">
          <Controller name="Pad" analogToDigital="left">
            <Mapping name="B" input="ButtonA" />
            <Mapping name="Dpad-Up" input="ButtonDpadUp" />
          </Controller>
        </Controllers>
        """;

    [Fact]
    public void Load_ProviderNamesTheDpadToMirror_StickMirrorsThatDpad()
    {
        // a provider can say which Dpad a mirrored stick presses -- RetroArch's names the one the
        // controller started with -- so a swap putting B on the Dpad's up leaves the stick's up
        // with Dpad-Up
        _dc.WritePlatform(Platform, MirroredPad);
        var emulator = new StubRemapProvider((_, baseline) =>
        {
            InputMappingConfig swapped = MappingConfig(
                controller: baseline.Controller,
                analogToDigital: baseline.AnalogToDigital,
                mappings: [("B", "ButtonA"), ("B", "ButtonDpadUp")]);
            swapped.DpadMirrorSource = baseline.Mappings;
            return swapped;
        });

        ResolvedMapping mapping = Build(emulator).Load(Game(romName: "OutRun"));

        mapping.ButtonToInput["B"].ShouldBe(["ButtonA", "ButtonDpadUp"]);
        mapping.ButtonToInput["Dpad-Up"].ShouldBe(["AxisLeftStickUp"]);
        mapping.DerivedButtonToInput["Dpad-Up"].ShouldBe(["AxisLeftStickUp"]);
    }

    [Fact]
    public void Load_ProviderNamingNoDpad_StickMirrorsTheRemappedDpad()
    {
        // one that names none -- MAME's -- has its own mapping mirrored, wherever it put the Dpad
        _dc.WritePlatform(Platform, MirroredPad);
        var emulator = new StubRemapProvider((_, baseline) => MappingConfig(
            controller: baseline.Controller,
            analogToDigital: baseline.AnalogToDigital,
            mappings: [("B", "ButtonA"), ("B", "ButtonDpadUp")]));

        ResolvedMapping mapping = Build(emulator).Load(Game(romName: "OutRun"));

        mapping.ButtonToInput["B"].ShouldBe(["ButtonA", "ButtonDpadUp", "AxisLeftStickUp"]);
        mapping.ButtonToInput.ContainsKey("Dpad-Up").ShouldBeFalse();
    }

    // ---- interaction scenarios ----
    // The cross-cutting cases — multiple features composing through the full pipeline at once.

    [Fact]
    public void Scenario_PerGameSelectsAlternateController_WithA2D_ReplacesTheProviderBehindIt()
    {
        // Game entry selects the non-default "6-Button" controller (which declares A2D=Right)
        // and adds an override mapping, with an emulator-style remap provider behind it in the
        // chain. Verify:
        //   (1) Controller selection threaded through to ResolvedMapping.Controller
        //   (2) A2D inherited from the chosen baseline controller, mirror applied to active map
        //   (3) The provider behind the XML is never consulted: the XML supplies the whole
        //       mapping, so the swap that provider would have made on Y never lands
        _dc.WritePlatform(Platform, """
            <Controllers default="Pad">
              <Controller name="Pad">
                <Mapping name="A" input="ButtonA" />
              </Controller>
              <Controller name="6-Button" analogToDigital="right">
                <Mapping name="A" input="ButtonA" />
                <Mapping name="Y" input="ButtonY" />
                <Mapping name="Up" input="ButtonDpadUp" />
              </Controller>
            </Controllers>
            """);
        _dc.WriteGameMapping(Platform, "OutRun", """
            <Game inheritFrom="6-Button">
              <Mapping name="A" input="ButtonStart" />
            </Game>
            """);
        // Behind the XML: swap Y onto ButtonZ (e.g. simulating a MAME-style cfg overlay).
        bool consulted = false;
        var emulator = new StubRemapProvider((_, baseline) =>
        {
            consulted = true;
            var copy = MappingConfig(
                controller: baseline.Controller,
                analogToDigital: baseline.AnalogToDigital,
                mappings: [.. baseline.Mappings.Select(m =>
                    m.Name == "Y" ? (m.Name, Input: "ButtonZ") : (m.Name, m.Input))]);
            return copy;
        });

        ResolvedMapping mapping = Build(emulator).Load(Game(romName: "OutRun"));

        // (1) controller selection
        mapping.Controller.ShouldBe("6-Button");

        // (2) A2D inherited from 6-Button, mirror applied to active map (Up gains stick generic)
        mapping.AnalogToDigital.ShouldBe(AnalogToDigitalMode.Right);
        mapping.ButtonToInput["Up"].ShouldBe(["ButtonDpadUp", "AxisRightStickUp"]);

        // The per-game override is the active mapping for A
        mapping.ButtonToInput["A"].ShouldBe(["ButtonStart"]);

        // (3) the provider behind the XML never ran, so Y is still where the controller puts it
        consulted.ShouldBeFalse();
        mapping.ButtonToInput["Y"].ShouldBe(["ButtonY"]);
    }

    [Fact]
    public void Scenario_RemapMovesJoystickDirectionsOntoASecondControl_WholeJoystickFollows()
    {
        // The MAME shape, through the real pipeline. A cfg binds each P1_JOYSTICK_* port to the
        // hat OR the matching axis, so every direction drives a Dpad control and a left-stick
        // control at once. JOYSTICK itself cannot be moved by a cfg — MAME has no whole-joystick
        // port — so without the derivation it stays on ButtonDpad and a label written against it
        // reaches only half the controls the player is using.
        _dc.WritePlatform("Arcade", """
            <Controllers default="Cabinet">
              <Controller name="Cabinet">
                <Mapping name="BUTTON1" input="ButtonA" />
                <Control name="JOYSTICK" mappings="JOYSTICK_UP JOYSTICK_DOWN JOYSTICK_LEFT JOYSTICK_RIGHT" />
                <Mapping name="JOYSTICK_UP" input="ButtonDpadUp" />
                <Mapping name="JOYSTICK_DOWN" input="ButtonDpadDown" />
                <Mapping name="JOYSTICK_LEFT" input="ButtonDpadLeft" />
                <Mapping name="JOYSTICK_RIGHT" input="ButtonDpadRight" />
              </Controller>
            </Controllers>
            """);
        // Each direction gains its stick equivalent, exactly as an OR'd JOYCODE sequence does.
        var emulator = new StubRemapProvider((_, baseline) => MappingConfig(
            controller: baseline.Controller,
            analogToDigital: baseline.AnalogToDigital,
            mappings:
            [
                .. baseline.Mappings.Select(m => (m.Name, m.Input)),
                ("JOYSTICK_UP", "AxisLeftStickUp"),
                ("JOYSTICK_DOWN", "AxisLeftStickDown"),
                ("JOYSTICK_LEFT", "AxisLeftStickLeft"),
                ("JOYSTICK_RIGHT", "AxisLeftStickRight"),
            ]));

        ResolvedMapping mapping = Build(emulator)
            .Load(Game(platform: "Arcade", romName: "3on3dunk"));

        // The whole joystick now drives both controls, with the derived one appended -- and,
        // alongside it, each individual direction its siblings currently reach (what lets the
        // labels layer's own collapse pass tell a genuine per-direction disagreement apart from
        // the ordinary case, later).
        mapping.ButtonToInput["JOYSTICK"].ShouldBe([
            "ButtonDpadUp", "AxisLeftStickUp", "ButtonDpadDown", "AxisLeftStickDown",
            "ButtonDpadLeft", "AxisLeftStickLeft", "ButtonDpadRight", "AxisLeftStickRight",
        ]);

        // The directions are untouched by the derivation, and an ordinary button is unaffected.
        mapping.ButtonToInput["JOYSTICK_UP"].ShouldBe(["ButtonDpadUp", "AxisLeftStickUp"]);
        mapping.ButtonToInput["BUTTON1"].ShouldBe(["ButtonA"]);

        // Naturals still record the controller as declared, so remap detection is unaffected.
        mapping.NaturalButtonToInput["JOYSTICK"].ShouldBe(
            ["ButtonDpadUp", "ButtonDpadDown", "ButtonDpadLeft", "ButtonDpadRight"]);
        mapping.NaturalButtonToInput["JOYSTICK_UP"].ShouldBe(["ButtonDpadUp"]);
    }

    [Fact]
    public void Scenario_RemapMovesOnlyOneJoystickDirection_WholeJoystickStaysPut()
    {
        // Only UP reaches the stick. Pushing the stick up moves the player, but the stick as a
        // whole does not, so the whole-joystick binding stays on the Dpad alone.
        _dc.WritePlatform("Arcade", """
            <Controllers default="Cabinet">
              <Controller name="Cabinet">
                <Control name="JOYSTICK" mappings="JOYSTICK_UP JOYSTICK_DOWN JOYSTICK_LEFT JOYSTICK_RIGHT" />
                <Mapping name="JOYSTICK_UP" input="ButtonDpadUp" />
                <Mapping name="JOYSTICK_DOWN" input="ButtonDpadDown" />
                <Mapping name="JOYSTICK_LEFT" input="ButtonDpadLeft" />
                <Mapping name="JOYSTICK_RIGHT" input="ButtonDpadRight" />
              </Controller>
            </Controllers>
            """);
        var emulator = new StubRemapProvider((_, baseline) => MappingConfig(
            controller: baseline.Controller,
            analogToDigital: baseline.AnalogToDigital,
            mappings: [.. baseline.Mappings.Select(m => (m.Name, m.Input)), ("JOYSTICK_UP", "AxisLeftStickUp")]));

        ResolvedMapping mapping = Build(emulator)
            .Load(Game(platform: "Arcade", romName: "3on3dunk"));

        // No new whole is added -- but the directions siblings currently reach still are, same
        // as any other case, including the one that moved onto the stick.
        mapping.ButtonToInput["JOYSTICK"].ShouldBe([
            "ButtonDpadUp", "AxisLeftStickUp", "ButtonDpadDown", "ButtonDpadLeft", "ButtonDpadRight",
        ]);
    }

    [Fact]
    public void Scenario_GameEntryMovesJoystickDirections_TheControlFollowsThem()
    {
        // A game entry moves every direction onto the stick and says nothing about JOYSTICK.
        // JOYSTICK follows them, exactly as it would follow an emulator cfg.
        //
        // The control describes the hardware: this button IS those buttons, a fact about the
        // cabinet rather than a mapping choice. A game entry remaps where a button goes; it
        // cannot change what the stick is made of. So there is nothing here for an override to
        // override, and the control simply re-resolves against wherever its members now point.
        //
        // An earlier rule read the silence of a hand-written file as an instruction to leave the
        // whole alone, on the grounds that its author could have spoken and did not. That meant
        // two files holding identical lines behaved differently by virtue of their directory, with
        // nothing in either saying so — and an author who does want the whole somewhere else can
        // now say it outright, by declaring the control differently.
        _dc.WritePlatform("Arcade", """
            <Controllers default="Cabinet">
              <Controller name="Cabinet">
                <Control name="JOYSTICK" mappings="JOYSTICK_UP JOYSTICK_DOWN JOYSTICK_LEFT JOYSTICK_RIGHT" />
                <Mapping name="JOYSTICK_UP" input="ButtonDpadUp" />
                <Mapping name="JOYSTICK_DOWN" input="ButtonDpadDown" />
                <Mapping name="JOYSTICK_LEFT" input="ButtonDpadLeft" />
                <Mapping name="JOYSTICK_RIGHT" input="ButtonDpadRight" />
              </Controller>
            </Controllers>
            """);
        _dc.WriteGameMapping("Arcade", "handmade", """
            <Game>
              <Mapping name="JOYSTICK_UP" input="AxisLeftStickUp" />
              <Mapping name="JOYSTICK_DOWN" input="AxisLeftStickDown" />
              <Mapping name="JOYSTICK_LEFT" input="AxisLeftStickLeft" />
              <Mapping name="JOYSTICK_RIGHT" input="AxisLeftStickRight" />
            </Game>
            """);

        ResolvedMapping mapping = Build().Load(Game(platform: "Arcade", romName: "handmade"));

        mapping.ButtonToInput["JOYSTICK_UP"].ShouldBe(["AxisLeftStickUp"]);
        mapping.ButtonToInput["JOYSTICK"].ShouldBe(
            ["AxisLeftStickUp", "AxisLeftStickDown", "AxisLeftStickLeft", "AxisLeftStickRight"]);
        // The natural state is resolved against the members as declared, so the control is seen
        // to have moved with them rather than read as reaching the stick all along.
        mapping.NaturalButtonToInput["JOYSTICK"].ShouldBe(
            ["ButtonDpadUp", "ButtonDpadDown", "ButtonDpadLeft", "ButtonDpadRight"]);
        mapping.NaturalInputToButton["ButtonDpadUp"].ShouldBe("JOYSTICK_UP");
    }

    [Fact]
    public void Scenario_WholeJoystickFollowsTheCfg_ReverseLookupAgrees()
    {
        // ButtonToInput and InputToButton are two views of one mapping, and the derivation must
        // leave them agreeing. VisibilityEvaluator asks the reverse map whether an input is
        // driven at all, and InputImageResolver asks it which physical button to draw — so a
        // stick that gained a binding in the forward map but not the reverse would render dim
        // and fall back to a generic image while being fully playable.
        _dc.WritePlatform("Arcade", """
            <Controllers default="Cabinet">
              <Controller name="Cabinet">
                <Control name="JOYSTICK" mappings="JOYSTICK_UP JOYSTICK_DOWN JOYSTICK_LEFT JOYSTICK_RIGHT" />
                <Mapping name="JOYSTICK_UP" input="ButtonDpadUp" />
                <Mapping name="JOYSTICK_DOWN" input="ButtonDpadDown" />
                <Mapping name="JOYSTICK_LEFT" input="ButtonDpadLeft" />
                <Mapping name="JOYSTICK_RIGHT" input="ButtonDpadRight" />
              </Controller>
            </Controllers>
            """);
        var emulator = new StubRemapProvider((_, baseline) => MappingConfig(
            controller: baseline.Controller,
            analogToDigital: baseline.AnalogToDigital,
            mappings:
            [
                .. baseline.Mappings.Select(m => (m.Name, m.Input)),
                ("JOYSTICK_UP", "AxisLeftStickUp"),
                ("JOYSTICK_DOWN", "AxisLeftStickDown"),
                ("JOYSTICK_LEFT", "AxisLeftStickLeft"),
                ("JOYSTICK_RIGHT", "AxisLeftStickRight"),
            ]));

        ResolvedMapping mapping = Build(emulator)
            .Load(Game(platform: "Arcade", romName: "3on3dunk"));

        mapping.ButtonToInput["JOYSTICK"].ShouldBe([
            "ButtonDpadUp", "AxisLeftStickUp", "ButtonDpadDown", "AxisLeftStickDown",
            "ButtonDpadLeft", "AxisLeftStickLeft", "ButtonDpadRight", "AxisLeftStickRight",
        ]);
        // The reverse lookup stays with the button that bound the direction directly. A control
        // appends and never displaces, so JOYSTICK reaching the stick does not take the entry
        // from JOYSTICK_UP, which is what decides the image the player is shown.
        mapping.InputToButton["AxisLeftStickUp"].ShouldBe("JOYSTICK_UP");
    }

    [Fact]
    public void Scenario_DerivedBindingDoesNotDisplaceAButtonAlreadyOnThatControl()
    {
        // The cabinet has a real JOYSTICKLEFT on the stick, so when JOYSTICK derives its way
        // there too, two buttons drive it. Reverse lookup is first-seen-wins and the derived
        // binding is appended, so the button genuinely mapped to the stick keeps it — a name
        // that means "the left stick" outranks one that merely turned out to reach it.
        _dc.WritePlatform("Arcade", """
            <Controllers default="Cabinet">
              <Controller name="Cabinet">
                <Control name="JOYSTICK" mappings="JOYSTICK_UP JOYSTICK_DOWN JOYSTICK_LEFT JOYSTICK_RIGHT" />
                <Mapping name="JOYSTICK_UP" input="ButtonDpadUp" />
                <Mapping name="JOYSTICK_DOWN" input="ButtonDpadDown" />
                <Mapping name="JOYSTICK_LEFT" input="ButtonDpadLeft" />
                <Mapping name="JOYSTICK_RIGHT" input="ButtonDpadRight" />
                <Mapping name="JOYSTICKLEFT" input="AxisLeftStick" />
              </Controller>
            </Controllers>
            """);
        var emulator = new StubRemapProvider((_, baseline) => MappingConfig(
            controller: baseline.Controller,
            analogToDigital: baseline.AnalogToDigital,
            mappings:
            [
                .. baseline.Mappings.Select(m => (m.Name, m.Input)),
                ("JOYSTICK_UP", "AxisLeftStickUp"),
                ("JOYSTICK_DOWN", "AxisLeftStickDown"),
                ("JOYSTICK_LEFT", "AxisLeftStickLeft"),
                ("JOYSTICK_RIGHT", "AxisLeftStickRight"),
            ]));

        ResolvedMapping mapping = Build(emulator)
            .Load(Game(platform: "Arcade", romName: "3on3dunk"));

        mapping.ButtonToInput["JOYSTICK"].ShouldBe([
            "ButtonDpadUp", "AxisLeftStickUp", "ButtonDpadDown", "AxisLeftStickDown",
            "ButtonDpadLeft", "AxisLeftStickLeft", "ButtonDpadRight", "AxisLeftStickRight",
        ]);
        mapping.InputToButton["AxisLeftStick"].ShouldBe("JOYSTICKLEFT");
    }

    [Fact]
    public void Scenario_WholeInputFollowsDirections_WithAnalogToDigitalMirrorAlreadyApplied()
    {
        // Two derivations meeting. AnalogToDigitalMirror runs inside InputMappingResolver, so by
        // the time the whole-input derivation sees either mapping, Dpad-Any is already on the
        // left stick and every direction already carries its stick equivalent — in the reference
        // as well as the current mapping. The derivation must reach the same conclusion the
        // mirror did without restating it, and must still pick up the genuinely new control.
        //
        // Deliberately not MAME's vocabulary: Sega Genesis names its whole input Dpad-Any, and
        // the pairing is discovered from the mapping rather than parsed out of the name, so the
        // derivation has to work here identically.
        _dc.WritePlatform(Platform, """
            <Controllers default="Pad">
              <Controller name="Pad" analogToDigital="left">
                <Control name="Dpad-Any" mappings="Dpad-Up Dpad-Down Dpad-Left Dpad-Right" />
                <Mapping name="Dpad-Up" input="ButtonDpadUp" />
                <Mapping name="Dpad-Down" input="ButtonDpadDown" />
                <Mapping name="Dpad-Left" input="ButtonDpadLeft" />
                <Mapping name="Dpad-Right" input="ButtonDpadRight" />
              </Controller>
            </Controllers>
            """);
        // The config moves every direction onto the right stick as well.
        var emulator = new StubRemapProvider((_, baseline) => MappingConfig(
            controller: baseline.Controller,
            analogToDigital: baseline.AnalogToDigital,
            mappings:
            [
                .. baseline.Mappings.Select(m => (m.Name, m.Input)),
                ("Dpad-Up", "AxisRightStickUp"),
                ("Dpad-Down", "AxisRightStickDown"),
                ("Dpad-Left", "AxisRightStickLeft"),
                ("Dpad-Right", "AxisRightStickRight"),
            ]));

        ResolvedMapping mapping = Build(emulator).Load(Game());

        // AxisLeftStick came from the mirror and is not restated; AxisRightStick is derived --
        // and, alongside all three wholes, every individual direction the siblings currently
        // reach (each direction now carries three targets: its own Dpad part, the mirror's left-
        // stick part, and this remap's right-stick part).
        mapping.ButtonToInput["Dpad-Any"].ShouldBe([
            "ButtonDpadUp", "AxisRightStickUp", "AxisLeftStickUp",
            "ButtonDpadDown", "AxisRightStickDown", "AxisLeftStickDown",
            "ButtonDpadLeft", "AxisRightStickLeft", "AxisLeftStickLeft",
            "ButtonDpadRight", "AxisRightStickRight", "AxisLeftStickRight",
        ]);
    }

    [Fact]
    public void Scenario_GameEntryRemapsAButton_ItIsVisibleAsARemapLikeAnEmulatorsSwap()
    {
        // The same move drew differently depending on which file it came from: an emulator's swap
        // left the controller as declared in the natural snapshot, so the renderer could tell the
        // button had moved, while a per-game <Mapping> was folded into the snapshot and read as the
        // controller's own layout. Now the snapshot is the controller as Controllers.xml declares
        // it whichever file moved the button, and InputImageResolver compares against that.
        _dc.WritePlatform(Platform, """
            <Controllers default="Pad">
              <Controller name="Pad">
                <Mapping name="A" input="ButtonA" />
              </Controller>
            </Controllers>
            """);
        _dc.WriteGameMapping(Platform, "OutRun", """
            <Game>
              <Mapping name="A" input="ButtonStart" />
            </Game>
            """);

        ResolvedMapping mapping = Build().Load(Game(romName: "OutRun"));

        mapping.ButtonToInput["A"].ShouldBe(["ButtonStart"]);
        mapping.NaturalButtonToInput["A"].ShouldBe(["ButtonA"]);
        mapping.NaturalInputToButton["ButtonA"].ShouldBe("A");
        mapping.InputToButton.ContainsKey("ButtonA").ShouldBeFalse();
    }

    [Fact]
    public void Scenario_GameEntryPresent_ReplacesTheEmulatorsRemapAndSupplyOfTheMapping()
    {
        // The 3on3dunk shape: an authored game entry rotates the face buttons, and the
        // emulator's cfg would also OR the joystick onto the axes. The file stands in for what an
        // emulator provider does for an emulator the plugin cannot read, so where one exists it is
        // the whole mapping: the emulator's remap does not stack on it. (Stacking would double-
        // count a swap that both describe.) The provider behind it is never even consulted.
        _dc.WritePlatform("Arcade", """
            <Controllers default="Cabinet">
              <Controller name="Cabinet">
                <Mapping name="BUTTON1" input="ButtonA" />
                <Mapping name="BUTTON2" input="ButtonB" />
                <Control name="JOYSTICK" mappings="JOYSTICK_UP JOYSTICK_DOWN JOYSTICK_LEFT JOYSTICK_RIGHT" />
                <Mapping name="JOYSTICK_UP" input="ButtonDpadUp" />
                <Mapping name="JOYSTICK_DOWN" input="ButtonDpadDown" />
                <Mapping name="JOYSTICK_LEFT" input="ButtonDpadLeft" />
                <Mapping name="JOYSTICK_RIGHT" input="ButtonDpadRight" />
              </Controller>
            </Controllers>
            """);
        _dc.WriteGameMapping("Arcade", "3on3dunk", """
            <Game>
              <Mapping name="BUTTON1" input="ButtonX" />
              <Mapping name="BUTTON2" input="ButtonY" />
            </Game>
            """);
        bool consulted = false;
        var emulator = new StubRemapProvider((_, baseline) =>
        {
            consulted = true;
            return MappingConfig(
                controller: baseline.Controller,
                analogToDigital: baseline.AnalogToDigital,
                mappings:
                [
                    .. baseline.Mappings.Select(m => (m.Name, m.Input)),
                    ("JOYSTICK_UP", "AxisLeftStickUp"),
                    ("JOYSTICK_DOWN", "AxisLeftStickDown"),
                    ("JOYSTICK_LEFT", "AxisLeftStickLeft"),
                    ("JOYSTICK_RIGHT", "AxisLeftStickRight"),
                ]);
        });

        ResolvedMapping mapping = Build(emulator).Load(Game(platform: "Arcade", romName: "3on3dunk"));

        // The authored button rotation is the active mapping, and a remap of it: the natural
        // state is the controller as Controllers.xml declares it, as for an emulator's swap.
        mapping.ButtonToInput["BUTTON1"].ShouldBe(["ButtonX"]);
        mapping.ButtonToInput["BUTTON2"].ShouldBe(["ButtonY"]);
        mapping.NaturalButtonToInput["BUTTON1"].ShouldBe(["ButtonA"]);

        // The emulator's direction move never landed: the joystick still reaches the D-pad alone.
        consulted.ShouldBeFalse();
        mapping.ButtonToInput["JOYSTICK"].ShouldBe([
            "ButtonDpadUp", "ButtonDpadDown", "ButtonDpadLeft", "ButtonDpadRight",
        ]);
    }

    [Fact]
    public void Scenario_CloneWithoutAFileOfItsOwn_ParentsFileDoesNotReplaceItsEmulatorsRemap()
    {
        // A player reconfigures a clone in the emulator and leaves its parent alone, whose file
        // they wrote for the parent. Labels describe the game and a clone inherits them, but a
        // mapping describes the player's setup, which MAME and RetroArch keep per rom: were the
        // parent's file inherited, it would switch the clone's own configuration off.
        _dc.WritePlatform("Arcade", """
            <Controllers default="Cabinet">
              <Controller name="Cabinet">
                <Mapping name="BUTTON1" input="ButtonA" />
                <Mapping name="BUTTON2" input="ButtonB" />
              </Controller>
            </Controllers>
            """);
        _dc.WriteGameMapping("Arcade", "sf2", """
            <Game>
              <Mapping name="BUTTON1" input="ButtonX" />
            </Game>
            """);
        var emulator = new StubRemapProvider((_, baseline) => MappingConfig(
            controller: baseline.Controller,
            analogToDigital: baseline.AnalogToDigital,
            mappings: [("BUTTON1", "ButtonA"), ("BUTTON2", "ButtonY")]));

        ResolvedMapping mapping = Build(emulator)
            .Load(Game(platform: "Arcade", romName: "sf2ce", cloneOf: "sf2"));

        mapping.ButtonToInput["BUTTON2"].ShouldBe(["ButtonY"]);
        mapping.ButtonToInput["BUTTON1"].ShouldBe(["ButtonA"]);
    }

    [Fact]
    public void Scenario_EveryDirectionMovedOffTheDpad_TheControlFollowsOntoTheStick()
    {
        // The other half of the whole-input problem, and the one still open. A config that binds
        // each joystick direction to a stick axis *alone* — no hat, which is what a player on a
        // gamepad would write — moves every direction off the D-pad. JOYSTICK follows onto the
        // stick correctly, but it also keeps its original claim on the D-pad, which nothing
        // drives any more.
        //
        // The player sees "Move" printed on a D-pad that does nothing, beside a correctly
        // labelled stick. A stranded label is worse than a missing one: it actively misdirects.
        _dc.WritePlatform("Arcade", """
            <Controllers default="Cabinet">
              <Controller name="Cabinet">
                <Control name="JOYSTICK" mappings="JOYSTICK_UP JOYSTICK_DOWN JOYSTICK_LEFT JOYSTICK_RIGHT" />
                <Mapping name="JOYSTICK_UP" input="ButtonDpadUp" />
                <Mapping name="JOYSTICK_DOWN" input="ButtonDpadDown" />
                <Mapping name="JOYSTICK_LEFT" input="ButtonDpadLeft" />
                <Mapping name="JOYSTICK_RIGHT" input="ButtonDpadRight" />
              </Controller>
            </Controllers>
            """);
        // Each direction is *replaced*, not added to — the axis only, no hat.
        var emulator = new StubRemapProvider((_, baseline) => MappingConfig(
            controller: baseline.Controller,
            analogToDigital: baseline.AnalogToDigital,
            mappings:
            [
                ("JOYSTICK_UP", "AxisLeftStickUp"),
                ("JOYSTICK_DOWN", "AxisLeftStickDown"),
                ("JOYSTICK_LEFT", "AxisLeftStickLeft"),
                ("JOYSTICK_RIGHT", "AxisLeftStickRight"),
            ]));

        ResolvedMapping mapping = Build(emulator)
            .Load(Game(platform: "Arcade", romName: "mslug"));

        // Following onto the stick is right and already works.
        mapping.ButtonToInput["JOYSTICK"].ShouldBe(
            ["AxisLeftStickUp", "AxisLeftStickDown", "AxisLeftStickLeft", "AxisLeftStickRight"]);

        // Keeping the D-pad is the bug: no direction of it is driven any more.
        mapping.ButtonToInput["JOYSTICK"].ShouldNotContain("ButtonDpad");
    }

    // ---- user-layer override ----

    [Fact]
    public void Load_UserControllerFilePresent_ReplacesTheShippedControllerItNames()
    {
        // Defaults file has Pad with A→ButtonA; User file redefines Pad with A→ButtonB.
        _dc.WritePlatform(Platform, """
            <Controllers default="Pad">
              <Controller name="Pad">
                <Mapping name="A" input="ButtonA" />
              </Controller>
            </Controllers>
            """);
        _dc.WriteUserPlatform(Platform, """
            <Controllers default="Pad">
              <Controller name="Pad">
                <Mapping name="A" input="ButtonB" />
              </Controller>
            </Controllers>
            """);

        ResolvedMapping mapping = Build().Load(Game(romName: "OutRun"));

        // The User controller wins — ButtonB, not the Defaults ButtonA
        mapping.ButtonToInput["A"].ShouldBe(["ButtonB"]);
    }

    [Fact]
    public void Load_UserControllerFileAddingAController_KeepsTheShippedDefault()
    {
        // Defaults file has the default Pad; User file only adds a controller of its own.
        _dc.WritePlatform(Platform, """
            <Controllers default="Pad">
              <Controller name="Pad">
                <Mapping name="A" input="ButtonA" />
              </Controller>
            </Controllers>
            """);
        _dc.WriteUserPlatform(Platform, """
            <Controllers>
              <Controller name="Mouse">
                <Mapping name="Left" input="ButtonB" />
              </Controller>
            </Controllers>
            """);

        ResolvedMapping mapping = Build().Load(Game(romName: "OutRun"));

        // The shipped default still answers; the user's file didn't replace the shipped one
        mapping.ButtonToInput["A"].ShouldBe(["ButtonA"]);
        mapping.ButtonToInput.ContainsKey("Left").ShouldBeFalse();
    }

    [Fact]
    public void Load_UserCopyOfABaseController_IsWhatTheShippedVariantInherits()
    {
        // Shipped 6-Button inherits 3-Button, which mirrors the left stick; the User file redefines
        // 3-Button with A moved and no mirror. Layers are merged before inheritance is resolved, so
        // the shipped 6-Button inherits the user's 3-Button whole.
        _dc.WritePlatform(Platform, """
            <Controllers default="6-Button">
              <Controller name="3-Button" analogToDigital="left">
                <Mapping name="A" input="ButtonA" />
                <Mapping name="Up" input="ButtonDpadUp" />
              </Controller>
              <Controller name="6-Button" inheritFrom="3-Button">
                <Mapping name="X" input="ButtonX" />
              </Controller>
            </Controllers>
            """);
        _dc.WriteUserPlatform(Platform, """
            <Controllers>
              <Controller name="3-Button">
                <Mapping name="A" input="ButtonB" />
                <Mapping name="Up" input="ButtonDpadUp" />
              </Controller>
            </Controllers>
            """);

        ResolvedMapping mapping = Build().Load(Game(romName: "OutRun"));

        // The default 6-Button has the user's A and no mirror beside its own X
        mapping.Controller.ShouldBe("6-Button");
        mapping.AnalogToDigital.ShouldBeNull();
        mapping.ButtonToInput.ShouldBeDictionaryOf(
            ("A", ["ButtonB"]),
            ("Up", ["ButtonDpadUp"]),
            ("X", ["ButtonX"]));
    }

    [Fact]
    public void Load_UserFileForABasePlatform_ReachesThePlatformsInheritingFromIt()
    {
        // Shipped Famicom is a one-line pointer at the NES; the User layer has an NES file changing
        // the pad. The base platform is read from both layers too, so the Famicom gets the change.
        _dc.WritePlatform("Nintendo Entertainment System", """
            <Controllers default="Pad">
              <Controller name="Pad">
                <Mapping name="A" input="ButtonA" />
                <Mapping name="B" input="ButtonB" />
              </Controller>
            </Controllers>
            """);
        _dc.WritePlatform("Nintendo Famicom", """<Controllers inheritFrom="Nintendo Entertainment System" />""");
        _dc.WriteUserPlatform("Nintendo Entertainment System", """
            <Controllers>
              <Controller name="Pad">
                <Mapping name="A" input="ButtonB" />
                <Mapping name="B" input="ButtonA" />
              </Controller>
            </Controllers>
            """);

        ResolvedMapping mapping = Build().Load(Game(platform: "Nintendo Famicom", romName: "Super Mario Bros."));

        // The Famicom's pad is the NES pad as the user changed it
        mapping.Controller.ShouldBe("Pad");
        mapping.ButtonToInput.ShouldBeDictionaryOf(
            ("A", ["ButtonB"]),
            ("B", ["ButtonA"]));
    }

    [Fact]
    public void Load_UserControllerInheritingNothingThatExists_IsReportedAgainstTheUsersFile()
    {
        // Shipped Famicom is a one-line pointer at the NES; the User NES file adds a controller
        // whose inheritFrom is misspelt. Loading a Famicom game reaches it through the pointer.
        _dc.WritePlatform("Nintendo Entertainment System", """
            <Controllers default="Pad">
              <Controller name="Pad">
                <Mapping name="A" input="ButtonA" />
              </Controller>
            </Controllers>
            """);
        _dc.WritePlatform("Nintendo Famicom", """<Controllers inheritFrom="Nintendo Entertainment System" />""");
        _dc.WriteUserPlatform("Nintendo Entertainment System", """
            <Controllers>
              <Controller name="Turbo" inheritFrom="Pda">
                <Mapping name="B" input="ButtonB" />
              </Controller>
            </Controllers>
            """);
        var logger = new ErrorRecordingLogger();

        Build(logger: logger).Load(Game(platform: "Nintendo Famicom", romName: "Super Mario Bros."));

        // The error names the user's NES file, where the controller is, not the Famicom's
        string usersFile = _dc.Lfs.User.FullPath(Path.Combine("Platforms", "Nintendo Entertainment System", "Controllers.xml"));
        logger.Errors.ShouldHaveSingleItem().ShouldContain($"'Turbo' in {usersFile}");
    }

    [Fact]
    public void Load_UserFileWithAnEmptyRootInheritFrom_DropsTheShippedPointer()
    {
        // Shipped Sega CD points at Sega Genesis; the User Sega CD file inherits from nothing. The
        // reader has to keep the empty value apart from an absent one for the loader to see it.
        _dc.WritePlatform("Sega CD", """<Controllers inheritFrom="Sega Genesis" />""");
        _dc.WritePlatform(Platform, """
            <Controllers default="Pad">
              <Controller name="Pad">
                <Mapping name="A" input="ButtonA" />
              </Controller>
            </Controllers>
            """);
        _dc.WriteUserPlatform("Sega CD", """
            <Controllers inheritFrom="">
              <Controller name="Mouse">
                <Mapping name="Left" input="ButtonB" />
              </Controller>
            </Controllers>
            """);

        ResolvedMapping mapping = Build().Load(Game(platform: "Sega CD", romName: "Sonic CD"));

        // Only the user's own controller is left to answer
        mapping.ButtonToInput["Left"].ShouldBe(["ButtonB"]);
        mapping.ButtonToInput.ContainsKey("A").ShouldBeFalse();
    }

    [Fact]
    public void Load_PaddedDefaultAndInheritFrom_StillNameTheirControllers()
    {
        // A default and a controller's inheritFrom written with stray spaces: the reader trims
        // them, and the loader then matches them against the controllers' names
        _dc.WritePlatform(Platform, """
            <Controllers default=" 6-Button ">
              <Controller name="3-Button">
                <Mapping name="A" input="ButtonA" />
              </Controller>
              <Controller name="6-Button" inheritFrom=" 3-Button ">
                <Mapping name="X" input="ButtonX" />
              </Controller>
            </Controllers>
            """);

        ResolvedMapping mapping = Build().Load(Game(romName: "OutRun"));

        // 6-Button is the default, and has 3-Button's A beside its own X
        mapping.ButtonToInput["A"].ShouldBe(["ButtonA"]);
        mapping.ButtonToInput["X"].ShouldBe(["ButtonX"]);
    }

    [Fact]
    public void Load_PaddedControllerNames_AreStillNamedByTheDefaultAndInheritFrom()
    {
        // The controllers' own names written with stray spaces, and the default and inheritFrom
        // naming them without: the reader trims the names too, so the two sides match
        _dc.WritePlatform(Platform, """
            <Controllers default="6-Button">
              <Controller name=" 3-Button ">
                <Mapping name="A" input="ButtonA" />
              </Controller>
              <Controller name=" 6-Button " inheritFrom="3-Button">
                <Mapping name="X" input="ButtonX" />
              </Controller>
            </Controllers>
            """);
        var logger = new ErrorRecordingLogger();

        ResolvedMapping mapping = Build(logger: logger).Load(Game(romName: "OutRun"));

        // 6-Button is the default, and has 3-Button's A beside its own X, with nothing logged
        mapping.Controller.ShouldBe("6-Button");
        mapping.ButtonToInput["A"].ShouldBe(["ButtonA"]);
        mapping.ButtonToInput["X"].ShouldBe(["ButtonX"]);
        logger.Errors.ShouldBeEmpty();
    }

    [Fact]
    public void Load_UserGameEntry_ReplacesTheShippedEntry()
    {
        // Defaults game entry has A→ButtonA; User game entry remaps A→ButtonB.
        _dc.WritePlatform(Platform, """
            <Controllers default="Pad">
              <Controller name="Pad">
                <Mapping name="A" input="ButtonA" />
              </Controller>
            </Controllers>
            """);
        _dc.WriteGameMapping(Platform, "OutRun", """
            <Game>
              <Mapping name="A" input="ButtonA" />
            </Game>
            """);
        _dc.WriteUserGameMapping(Platform, "OutRun", """
            <Game>
              <Mapping name="A" input="ButtonB" />
            </Game>
            """);

        ResolvedMapping mapping = Build().Load(Game(romName: "OutRun"));

        // The User entry wins — ButtonB, not the Defaults entry's ButtonA
        mapping.ButtonToInput["A"].ShouldBe(["ButtonB"]);
    }

    [Fact]
    public void Load_UserGameEntryOnAControllerTheUserRedefines_RemapsTheUsersController()
    {
        // Defaults Pad has A→ButtonA and B→ButtonB; the User file redefines Pad with A→ButtonX and
        // adds a game on it that drops B. The game is read against the merged Pad, not the
        // shipped one.
        _dc.WritePlatform(Platform, """
            <Controllers default="Pad">
              <Controller name="Pad">
                <Mapping name="A" input="ButtonA" />
                <Mapping name="B" input="ButtonB" />
              </Controller>
            </Controllers>
            """);
        _dc.WriteUserPlatform(Platform, """
            <Controllers>
              <Controller name="Pad">
                <Mapping name="A" input="ButtonX" />
                <Mapping name="B" input="ButtonB" />
              </Controller>
              <Game romName="OutRun" inheritFrom="Pad">
                <Unmap name="B" />
              </Game>
            </Controllers>
            """);

        ResolvedMapping mapping = Build().Load(Game(romName: "OutRun"));

        // The user's Pad is the natural state and the game's unmap is laid over it
        mapping.NaturalButtonToInput["A"].ShouldBe(["ButtonX"]);
        mapping.ButtonToInput["A"].ShouldBe(["ButtonX"]);
        mapping.NaturalButtonToInput["B"].ShouldBe(["ButtonB"]);
        mapping.ButtonToInput.ContainsKey("B").ShouldBeFalse();
    }

    // ---- stubs and helpers ----

    /// <summary>Always returns the supplied config (or null) with nothing remapped — used to occupy
    /// the middle provider slot without dragging in the RetroArch plugin internals.</summary>
    private sealed class StubMappingProvider(InputMappingConfig? returns) : IInputMappingProvider
    {
        public bool IsEnabled(GlobalConfig config) => true;

        public ProvidedMapping? Load(GameInfo game, PlatformControllersConfig? platform) =>
            returns == null ? null : ProvidedMapping.Unchanged(returns);
    }

}
