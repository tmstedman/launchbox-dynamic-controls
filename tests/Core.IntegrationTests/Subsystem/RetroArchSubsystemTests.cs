using DynamicControls.Config;
using DynamicControls.Composition;
using DynamicControls.InputMapping;
using DynamicControls.Plugins.RetroArch;
using static DynamicControls.Core.TestHelpers.InputMapping.InputMappingFixtures;

namespace DynamicControls.Core.IntegrationTests.Subsystem;

/// <summary>
/// Verifies the RetroArch input-mapping plugin with its real internal wiring intact:
/// <see cref="RetroArchCoreInfo"/> + <see cref="RetroArchCoreLoader"/>
/// + <see cref="RetroArchCfgLoader"/> / <see cref="RetroArchRemapLoader"/>
/// + <see cref="RetroArchVariantResolver"/>, <see cref="RetroArchCfgSwapResolver"/>
/// / <see cref="RetroArchRemapSwapResolver"/> + <see cref="RetroArchOverridesResolver"/>
/// + <see cref="RetroArchSwapApplier"/> all assembled exactly as
/// <c>RetroArchProviderFactory.Create</c> assembles them, driven through
/// <see cref="RetroArchMappingProvider.Load"/>. Each test stages a realistic RetroArch install in an
/// in-memory <see cref="MockFileSystem"/> (retroarch.cfg + info + per-core xml + cfg/rmp cascade
/// files) and asserts on the returned <see cref="InputMappingConfig"/>; where only the resolved
/// mapping shows the answer (the natural snapshot, a control's reach, the Dpad mirror), the whole
/// <see cref="InputMappingService"/> runs with the provider in it and the test asserts on its
/// <see cref="ResolvedMapping"/>. Focuses on emergent
/// behaviours that unit tests for individual collaborators can't catch — display-name resolution
/// driving the config subfolder, cfg/rmp variant override priority, the game-level swap-detection
/// trust boundary, swap-application order, and portable-vs-APPDATA cfg root selection.
/// </summary>
public class RetroArchSubsystemTests
{
    private const string Platform = "Sega Genesis";
    private const string CoreDll = "genesis_plus_gx_libretro";
    private const string CoreDisplayName = "Genesis Plus GX";
    private const string Rom = "OutRun";
    private const string N64Platform = "Nintendo 64";
    private const string N64CoreDll = "mupen64plus_next_libretro";
    private const string N64CoreDisplayName = "Mupen64Plus-Next";

    private static readonly string RootDir = Path.DirectorySeparatorChar + "dc";
    private static readonly string RetroArchDir = Path.Combine(RootDir, "Emulators", "retroarch");
    private static readonly string RetroArchExe = Path.Combine(RetroArchDir, "retroarch.exe");
    private static readonly string RomDir = Path.Combine(RootDir, "Games", Platform);
    private static readonly string AppDataRoot = Path.Combine(RootDir, "AppData");

    private readonly MockDynamicControlsFilesystem _dc = new(RootDir);
    private readonly NullLogger _logger = new();
    private readonly FakeApplicationData _appData = new(AppDataRoot);

    // ---- factory ----

    /// <summary>Uses the production factory so the wiring under test is the wiring the rest of
    /// the system uses. The factory's optional <see cref="IApplicationData"/> parameter lets the
    /// non-portable cascade resolve into <see cref="MockFileSystem"/> instead of the host's
    /// actual APPDATA.</summary>
    private RetroArchMappingProvider Build() =>
        RetroArchProviderFactory.Create(_dc.Lfs, _dc.Fs, _logger, _appData);

    /// <summary>Runs RetroArch's provider and takes the mapping the player has: the controller
    /// it picked with their swaps applied, which is what reaches the screen. The natural state
    /// the provider also reports is asserted through <see cref="Service"/>, where it is spliced
    /// into the resolved mapping.</summary>
    private InputMappingConfig? Resolve(GameInfo game, PlatformControllersConfig? platform) =>
        Build().Load(game, platform)?.Current;

    /// <summary>The whole mapping service with RetroArch's provider in it, for what only the
    /// resolved mapping shows: the natural snapshot, a control's reach, the Dpad mirror. It reads
    /// Controllers.xml itself, so the platform has to be staged on the filesystem.</summary>
    private InputMappingService Service()
    {
        return InputMappingFactory.Create(
            _dc.Lfs, _dc.Fs, _logger,
            config: new GlobalConfig { EnableRetroArch = true },
            providers: [Build()]);
    }

    // ---- staging helpers ----

    private void StageCoreInfo(string coreDll, string displayName) =>
        _dc.WriteFile(
            Path.Combine(RetroArchDir, "info", $"{coreDll}.info"),
            $"corename = \"{displayName}\"\ndisplay_name = whatever");

    /// <summary>Writes the per-core XML at <c>{rootDir}/RetroArch/{display}.xml</c>. Each
    /// <paramref name="variants"/> pair becomes a <c>&lt;Controller&gt;</c> entry, so a test that
    /// selects a variant can declare the pair it exercises and keep the id→name link visible at the
    /// call site. With no pairs given, declares the two Genesis fixtures (6-Button id=513,
    /// 3-Button id=257) as backdrop for tests that don't select a variant.</summary>
    private void StageCoreXml(params (string Name, string Id)[] variants) =>
        StageCoreXml(CoreDisplayName, variants);

    private void StageCoreXml(string displayName, params (string Name, string Id)[] variants)
    {
        string controllers = string.Join("\n    ", Array.ConvertAll(
            variants, v => $"""<Controller name="{v.Name}"><Retropad id="{v.Id}" /></Controller>"""));

        _dc.WriteRetroArchCore(displayName,
            $"""
            <RetroArchCore>
              <Controllers>
                {controllers}
              </Controllers>
            </RetroArchCore>
            """);
    }

    /// <summary>Writes <c>retroarch.cfg</c> next to the exe. The file's mere presence is what
    /// switches <see cref="RetroArchCfgLoader"/> into portable mode (cfg root = exe dir, not
    /// APPDATA); its content seeds the cfg cascade's global level (only <c>input_joypad_driver</c>
    /// is read from it).</summary>
    private void StageRetroArchCfg(string body = "") =>
        _dc.WriteFile(Path.Combine(RetroArchDir, "retroarch.cfg"), body);

    private string CfgPath(string filename, string root) =>
        Path.Combine(root, "config", CoreDisplayName, filename);

    private void StageGameCfg(string body, string? root = null) =>
        _dc.WriteFile(CfgPath(Rom + ".cfg", root ?? RetroArchDir), body);

    private void StageCoreCfg(string body, string? root = null) =>
        _dc.WriteFile(CfgPath(CoreDisplayName + ".cfg", root ?? RetroArchDir), body);

    private void StageContentDirCfg(string body, string? root = null) =>
        _dc.WriteFile(CfgPath(Platform + ".cfg", root ?? RetroArchDir), body);

    /// <summary>Writes the game-level .rmp under <c>{retroArchDir}/config/remaps/{display}/{rom}.rmp</c>.
    /// Creating any file here also ensures the remaps directory exists, which
    /// <see cref="RetroArchRemapLoader"/> checks before walking layers.</summary>
    private void StageGameRmp(string body, string displayName = CoreDisplayName) =>
        _dc.WriteFile(
            Path.Combine(RetroArchDir, "config", "remaps", displayName, Rom + ".rmp"),
            body);

    // ---- cfg/rmp body builders ----
    // Named so the meaningful tokens (which variant, which slot, which coreId) show at the call
    // site instead of a raw key string the reader has to parse.

    /// <summary>The <c>input_libretro_device_p1</c> line both cfg and rmp use to select a variant.</summary>
    private static string SelectDevice(string id) => $"input_libretro_device_p1 = \"{id}\"";

    /// <summary>A cfg button binding (<c>input_player1_{slot}_btn</c>). A non-canonical
    /// <paramref name="coreId"/> is what the swap resolver reads as a remap.</summary>
    private static string CfgSwap(string slot, string coreId) =>
        $"input_player1_{slot}_btn = \"{coreId}\"";

    /// <summary>An rmp button binding (<c>input_player1_btn_{slot}</c> — note the rmp key order
    /// differs from cfg's).</summary>
    private static string RmpSwap(string slot, string coreId) =>
        $"input_player1_btn_{slot} = \"{coreId}\"";

    /// <summary>An rmp stick binding (<c>input_player1_stk_{direction}</c>), the direction by
    /// RetroArch's own name for it: <c>r_y+</c> is the right stick's down.</summary>
    private static string RmpStick(string direction, string coreId) =>
        $"input_player1_stk_{direction} = \"{coreId}\"";

    private static PlatformControllersConfig GenesisPlatform() => PlatformConfig(
        ControllerDef(
            name: "6-Button",
            isDefault: true,
            analogToDigital: AnalogToDigitalMode.Left,
            mappings:
            [
                ("X", "ButtonLeftShoulder"), ("Y", "ButtonY"), ("Z", "ButtonRightShoulder"),
                ("A", "ButtonX"), ("B", "ButtonA"), ("C", "ButtonB"),
            ]),
        ControllerDef(
            name: "3-Button",
            analogToDigital: AnalogToDigitalMode.Left,
            mappings: [
                ("A", "ButtonX"), ("B", "ButtonA"), ("C", "ButtonB")
            ]));

    /// <summary>The Nintendo 64 pad as Controllers.xml declares it: its C buttons on the right
    /// stick, and C-Any, the cluster, standing for all four.</summary>
    private const string N64ControllersXml = """
        <Controllers default="Pad">
          <Controller name="Pad">
            <Mapping name="B" input="ButtonA" />
            <Mapping name="A" input="ButtonB" />
            <Control name="C-Any" mappings="C-Up C-Down C-Left C-Right" />
            <Mapping name="C-Up" input="AxisRightStickUp" />
            <Mapping name="C-Down" input="AxisRightStickDown" />
            <Mapping name="C-Left" input="AxisRightStickLeft" />
            <Mapping name="C-Right" input="AxisRightStickRight" />
          </Controller>
        </Controllers>
        """;

    /// <summary>A Nintendo 64 pad for the plugin alone: its stick on the left stick, its C buttons
    /// on the right.</summary>
    private static PlatformControllersConfig N64Pad() => PlatformConfig(
        ControllerDef(
            name: "Pad",
            isDefault: true,
            mappings:
            [
                ("B", "ButtonA"), ("A", "ButtonB"),
                ("Stick-Right", "AxisLeftStickRight"),
                ("C-Up", "AxisRightStickUp"), ("C-Down", "AxisRightStickDown"),
                ("C-Left", "AxisRightStickLeft"), ("C-Right", "AxisRightStickRight"),
            ]));

    /// <summary>Stages an N64 install with the given game remap and resolves it against
    /// <see cref="N64Pad"/>.</summary>
    private InputMappingConfig ResolveN64(string rmp)
    {
        StageRetroArchCfg();
        StageCoreInfo(coreDll: N64CoreDll, displayName: N64CoreDisplayName);
        StageGameRmp(rmp, N64CoreDisplayName);

        InputMappingConfig? result = Resolve(
            Game(platform: N64Platform, emulatorPath: RetroArchExe, romDirectory: RomDir, retroArchCore: N64CoreDll),
            N64Pad());
        result.ShouldNotBeNull();
        return result;
    }

    // ---- gating ----

    [Fact]
    public void Load_NoPerCoreXml_ReturnsNull_SoChainFallsThrough()
    {
        // Without {rootDir}/RetroArch/{display}.xml, the plugin has no variant catalog and
        // returns null — InputMappingService's provider chain then falls through to the platform
        // default.
        StageRetroArchCfg();
        StageCoreInfo(
            coreDll: CoreDll,
            displayName: CoreDisplayName);
        StageGameCfg(SelectDevice("513"));

        InputMappingConfig? result = Resolve(
            Game(
                emulatorPath: RetroArchExe,
                romDirectory: RomDir,
                retroArchCore: CoreDll),
            GenesisPlatform());

        result.ShouldBeNull();
    }

    [Fact]
    public void NoPerCoreXml_ButAGameRemap_StillAppliesTheSwap()
    {
        // The companion to the test above, which has a cfg naming a variant and nothing else to
        // say -- so RetroArch contributes nothing and the chain falls through. Here it has a
        // remap, which is worth saying whether or not a variant catalog exists: exchanging two
        // buttons means the same on any controller. Reading the per-core xml used to gate both,
        // so one missing file discarded the remap too -- and the plugin ships no xml for any
        // single-controller core, snes9x and the rest included, so none of them ever applied one.
        //
        // Stated here rather than only end-to-end because the premise is a file that must NOT
        // exist. On disk that is invisible: someone adding the core's xml later would silence
        // this with no test turning red. Simply not calling StageCoreXml says it outright.
        StageRetroArchCfg();
        StageCoreInfo(
            coreDll: CoreDll,
            displayName: CoreDisplayName);
        StageGameRmp(RmpSwap("b", "1"));

        InputMappingConfig? result = Resolve(
            Game(
                emulatorPath: RetroArchExe,
                romDirectory: RomDir,
                retroArchCore: CoreDll),
            GenesisPlatform());

        // With no variant to select the provider takes the platform default -- the same mapping
        // PlatformDefaultMappingProvider would have supplied had RetroArch declined -- and applies
        // the remap to it. The baseline has B driving ButtonA; the remap
        // rebinds that slot to the core's button 1, which is Genesis A, so ButtonA now carries
        // A and B drives nothing. Before the fix none of this happened and B stayed put.
        result.ShouldNotBeNull();
        result.Controller.ShouldBe("6-Button");
        result.Mappings.ShouldContainEntry("A", "ButtonA");
        result.Mappings.ShouldNotContainEntry("B", "ButtonA");
    }

    [Fact]
    public void Load_NonRetroArchEmulatorPath_ReturnsNull()
    {
        // Even when every RetroArch artifact is in place, the gate trips when the emulator
        // executable isn't RetroArch — e.g. a Genesis game launched through Kega Fusion.
        StageRetroArchCfg();
        StageCoreInfo(
            coreDll: CoreDll,
            displayName: CoreDisplayName);
        StageCoreXml(
            ("6-Button", "513"),
            ("3-Button", "257"));
        StageGameCfg(SelectDevice("513"));

        InputMappingConfig? result = Resolve(
            Game(
                emulatorPath: Path.Combine(RetroArchDir, "kega-fusion.exe"),
                romDirectory: RomDir,
                retroArchCore: CoreDll),
            GenesisPlatform());

        result.ShouldBeNull();
    }

    [Fact]
    public void Load_PerCoreXmlPresentButNoCfgOrRmp_ReturnsNull()
    {
        // No cfg files anywhere and no remaps directory: cfgResolver and remapResolver both
        // return null, so the provider has nothing to contribute.
        StageRetroArchCfg();
        StageCoreInfo(
            coreDll: CoreDll,
            displayName: CoreDisplayName);
        StageCoreXml(
            ("6-Button", "513"),
            ("3-Button", "257"));

        InputMappingConfig? result = Resolve(
            Game(
                emulatorPath: RetroArchExe,
                romDirectory: RomDir,
                retroArchCore: CoreDll),
            GenesisPlatform());

        result.ShouldBeNull();
    }

    // ---- variant resolution ----

    [Fact]
    public void Load_CfgPicksVariant_NoRmp_VariantFlowsToControllerName()
    {
        // input_libretro_device_p1 = 257 → 3-Button (the per-core xml's id=257 variant).
        // Without any rmp data, cfg's variant wins; the active mapping comes from the platform's
        // 3-Button controller, not the default 6-Button.
        StageRetroArchCfg();
        StageCoreInfo(
            coreDll: CoreDll,
            displayName: CoreDisplayName);
        StageCoreXml(("3-Button", "257"));
        StageGameCfg(SelectDevice("257"));

        InputMappingConfig? result = Resolve(
            Game(
                emulatorPath: RetroArchExe,
                romDirectory: RomDir,
                retroArchCore: CoreDll),
            GenesisPlatform());

        result.ShouldNotBeNull();
        result.Controller.ShouldBe("3-Button");
        result.Mappings.ShouldContainEntry("A", "ButtonX");
        result.Mappings.ShouldNotContain(m => m.Name == "X"); // 6-Button-only mapping
    }

    [Fact]
    public void Load_CfgPicksAVariantNamedWithStraySpaces_StillFindsTheController()
    {
        // The per-core xml names the id=257 variant " 3-Button "; the platform's controller is
        // "3-Button", as Controllers.xml's reader trims names. The core's name is trimmed too, so
        // the two still match.
        StageRetroArchCfg();
        StageCoreInfo(
            coreDll: CoreDll,
            displayName: CoreDisplayName);
        StageCoreXml((" 3-Button ", "257"));
        StageGameCfg(SelectDevice("257"));

        InputMappingConfig? result = Resolve(
            Game(
                emulatorPath: RetroArchExe,
                romDirectory: RomDir,
                retroArchCore: CoreDll),
            GenesisPlatform());

        result.ShouldNotBeNull();
        result.Controller.ShouldBe("3-Button");
    }

    [Fact]
    public void Load_CfgAndRmpBothPickVariants_RmpVariantWins()
    {
        // Per CLAUDE.md: rmp wins over cfg for variant selection. cfg picks 3-Button (257) but
        // rmp picks 6-Button (513); the provider resolves to 6-Button.
        StageRetroArchCfg();
        StageCoreInfo(
            coreDll: CoreDll,
            displayName: CoreDisplayName);
        StageCoreXml(
            ("6-Button", "513"),
            ("3-Button", "257"));
        StageGameCfg(SelectDevice("257"));
        StageGameRmp(SelectDevice("513"));

        InputMappingConfig? result = Resolve(
            Game(
                emulatorPath: RetroArchExe,
                romDirectory: RomDir,
                retroArchCore: CoreDll),
            GenesisPlatform());

        result.ShouldNotBeNull();
        result.Controller.ShouldBe("6-Button");
    }

    [Fact]
    public void Load_CfgVariantInCoreLevelOnly_CascadeWalkPicksItUp()
    {
        // Game-level cfg has no variant override; core-level cfg sets it. The variant resolver
        // walks Game → ContentDir → Core → Global and picks up the core-level entry.
        StageRetroArchCfg();
        StageCoreInfo(
            coreDll: CoreDll,
            displayName: CoreDisplayName);
        StageCoreXml(("3-Button", "257"));
        StageCoreCfg(SelectDevice("257"));
        // Canonical, no-op swap — just so a game-level cfg file exists in the cascade.
        StageGameCfg(CfgSwap("a", "1"));

        InputMappingConfig? result = Resolve(
            Game(
                emulatorPath: RetroArchExe,
                romDirectory: RomDir,
                retroArchCore: CoreDll),
            GenesisPlatform());

        result.ShouldNotBeNull();
        result.Controller.ShouldBe("3-Button");
    }

    [Fact]
    public void Load_NoVariantSelected_FallsBackToPlatformDefault()
    {
        // Game-level cfg has only a swap, no variant override. With no variant chosen, the base
        // is the platform default (6-Button). Swap is still applied on top.
        StageRetroArchCfg();
        StageCoreInfo(
            coreDll: CoreDll,
            displayName: CoreDisplayName);
        StageCoreXml(
            ("6-Button", "513"),
            ("3-Button", "257"));
        // Swap: slot "a" canonical btn is 1; set it to 0 (slot "b") → b↔a swap detected.
        StageGameCfg(CfgSwap("a", "0"));

        InputMappingConfig? result = Resolve(
            Game(
                emulatorPath: RetroArchExe,
                romDirectory: RomDir,
                retroArchCore: CoreDll),
            GenesisPlatform());

        result.ShouldNotBeNull();
        result.Controller.ShouldBe("6-Button");
    }

    // ---- swap composition and trust boundary ----

    [Fact]
    public void Load_GameLevelCfgSwap_Applied_ContentDirCfgSwap_Ignored()
    {
        // trust boundary: only the game-level cfg contributes swaps; non-game-level
        // entries are assumed already baked into Controllers.xml. Stage two different swaps and
        // verify only the game-level one shows up.
        StageRetroArchCfg();
        StageCoreInfo(
            coreDll: CoreDll,
            displayName: CoreDisplayName);
        StageCoreXml(
            ("6-Button", "513"),
            ("3-Button", "257"));
        // Game-level: slot "y" → coreId 1 (canonical for "y") then change to 9 (slot "x") so we
        // get a y↔x swap.
        StageGameCfg(CfgSwap("y", "3"));  // y's btn now 3 → slot "x"
        // ContentDir-level: would be a b↔a swap if applied.
        StageContentDirCfg(CfgSwap("b", "1"));

        InputMappingConfig? result = Resolve(
            Game(
                emulatorPath: RetroArchExe,
                romDirectory: RomDir,
                retroArchCore: CoreDll),
            GenesisPlatform());

        result.ShouldNotBeNull();
        // game-level applied: slot y now drives slot-x's coreId. Baseline had "A" at ButtonX —
        // that entry leaves; Y's name is duplicated onto ButtonX (Y's original ButtonY survives).
        result.Mappings.ShouldNotContainEntry("A", "ButtonX");
        result.Mappings.ShouldContainEntry("Y", "ButtonX");
        result.Mappings.ShouldContainEntry("Y", "ButtonY");
        // ignored contentDir-level swap would have moved B off ButtonA; verify it didn't.
        result.Mappings.ShouldContainEntry("B", "ButtonA");
        result.Mappings.ShouldContainEntry("C", "ButtonB");
    }

    [Fact]
    public void Load_CfgSwapAndRmpSwap_Compose_RmpWinsOnConflict()
    {
        // cfg swap is applied first (it's the natural baseline rmp operates on), then rmp swap
        // overlays on top. Stage both swapping the same slot; rmp's coreId target wins.
        StageRetroArchCfg();
        StageCoreInfo(
            coreDll: CoreDll,
            displayName: CoreDisplayName);
        StageCoreXml(
            ("6-Button", "513"),
            ("3-Button", "257"));
        // cfg: y → slot "x" (coreId 9 in slot terms; physical btn 3 detected as non-canonical).
        StageGameCfg(CfgSwap("y", "3"));
        // rmp: y → slot "b" (coreId 0).
        StageGameRmp(RmpSwap("y", "0"));

        InputMappingConfig? result = Resolve(
            Game(
                emulatorPath: RetroArchExe,
                romDirectory: RomDir,
                retroArchCore: CoreDll),
            GenesisPlatform());

        result.ShouldNotBeNull();
        // cfg applies first (swaps[y] = slot-x). State after cfg:
        //   A removed; { Name = "Y", Input = "ButtonX" } added.
        // rmp applies on top (swaps[y] = slot-b). It removes the slot-y source (ButtonX) again,
        // displacing cfg's "Y at ButtonX" addition, and re-adds with B's name (from ButtonA).
        // Final at ButtonX: B (rmp's contribution), not Y (cfg's contribution that got overridden).
        result.Mappings.ShouldContainEntry("B", "ButtonX");
        result.Mappings.ShouldNotContainEntry("Y", "ButtonX");
        result.Mappings.ShouldNotContainEntry("A", "ButtonX");
    }

    // ---- the natural state is the controller as declared ----

    [Fact]
    public void Scenario_RemapIsVisibleAsARemap_NotBakedIntoTheNaturalState()
    {
        // The provider hands back the controller as declared (Natural) apart from the swapped
        // mapping (Current), so a swap stays visible as a remap rather than becoming the natural
        // state, where nothing downstream could tell a remapped button from an untouched one.
        //
        // InputImageResolver reads exactly that difference to decide whether the artwork should
        // follow the action or the physical button being pressed.
        StageRetroArchCfg();
        StageCoreInfo(coreDll: CoreDll, displayName: CoreDisplayName);
        StageCoreXml(("6-Button", "513"), ("3-Button", "257"));
        StageGameRmp(RmpSwap("y", "0"));   // slot y -> slot b, moving B's name onto ButtonX

        // The service reads Controllers.xml itself rather than being handed one, so the same
        // controller the other tests pass in has to exist on the staged filesystem here.
        _dc.WritePlatform(Platform, """
            <Controllers default="6-Button">
              <Controller name="6-Button" analogToDigital="left">
                <Mapping name="X" input="ButtonLeftShoulder" />
                <Mapping name="Y" input="ButtonY" />
                <Mapping name="Z" input="ButtonRightShoulder" />
                <Mapping name="A" input="ButtonX" />
                <Mapping name="B" input="ButtonA" />
                <Mapping name="C" input="ButtonB" />
              </Controller>
            </Controllers>
            """);

        ResolvedMapping mapping = Service().Load(Game(
            emulatorPath: RetroArchExe,
            romDirectory: RomDir,
            retroArchCore: CoreDll));

        // The snapshot holds the controller as Controllers.xml declares it, before the remap.
        mapping.NaturalButtonToInput["A"].ShouldBe(["ButtonX"]);

        // The live mapping holds the remap: A has left ButtonX and B now drives it too.
        mapping.ButtonToInput.ContainsKey("A").ShouldBeFalse();
        mapping.ButtonToInput["B"].ShouldContain("ButtonX");

        // The two disagreeing is what makes the remap detectable at all.
        mapping.NaturalButtonToInput.ShouldNotBe(mapping.ButtonToInput);
    }

    // ---- a game entry against RetroArch's controller choice ----

    /// <summary>Stages a RetroArch Genesis game whose cfg selects the 3-Button pad, and the
    /// platform's Controllers.xml declaring both pads. A per-game override, if a test wants one,
    /// is written before <see cref="LoadGenesisGame"/> runs the whole service, whose provider order
    /// is the production one (game entry first).</summary>
    private void StageGenesisGameOnThreeButtonPad()
    {
        StageRetroArchCfg();
        StageCoreInfo(coreDll: CoreDll, displayName: CoreDisplayName);
        StageCoreXml(("6-Button", "513"), ("3-Button", "257"));
        StageGameCfg(SelectDevice("257"));
        _dc.WritePlatform(Platform, """
            <Controllers default="6-Button">
              <Controller name="6-Button" analogToDigital="left">
                <Mapping name="X" input="ButtonLeftShoulder" />
                <Mapping name="Y" input="ButtonY" />
                <Mapping name="Z" input="ButtonRightShoulder" />
                <Mapping name="A" input="ButtonX" />
                <Mapping name="B" input="ButtonA" />
                <Mapping name="C" input="ButtonB" />
              </Controller>
              <Controller name="3-Button" analogToDigital="left">
                <Mapping name="A" input="ButtonX" />
                <Mapping name="B" input="ButtonA" />
                <Mapping name="C" input="ButtonB" />
              </Controller>
            </Controllers>
            """);
    }

    private ResolvedMapping LoadGenesisGame() => Service().Load(Game(
        emulatorPath: RetroArchExe,
        romDirectory: RomDir,
        retroArchCore: CoreDll));

    [Fact]
    public void Scenario_NoGameEntry_TheCfgsControllerChoiceReachesTheMapping()
    {
        // The control for the test below: with no game entry the cfg's 3-Button choice is the
        // controller, so a different answer there is the entry's doing and not a broken fixture.
        StageGenesisGameOnThreeButtonPad();

        ResolvedMapping mapping = LoadGenesisGame();

        mapping.Controller.ShouldBe("3-Button");
        mapping.ButtonToInput.ContainsKey("X").ShouldBeFalse();   // a 6-Button-only button
    }

    [Fact]
    public void Scenario_GameEntryNamingNoController_ShadowsTheCfgsControllerChoice()
    {
        // A game entry that names no controller is read against the platform default, never the
        // pad RetroArch selected: the entry's button names come from some controller's vocabulary,
        // and the selected pad may not have them. The per-game provider is first in the chain
        // and returns a complete mapping, so RetroArch's provider is never asked, and a remap-only
        // entry reads against the 6-Button default even though the cfg selected the 3-Button pad.
        // An entry that wants another pad says so with inheritFrom="...".
        StageGenesisGameOnThreeButtonPad();
        _dc.WriteGameMapping(Platform, Rom, """
            <Game>
              <Mapping name="A" input="ButtonY" />
            </Game>
            """);

        ResolvedMapping mapping = LoadGenesisGame();

        mapping.Controller.ShouldBe("6-Button");
        mapping.ButtonToInput.ContainsKey("X").ShouldBeTrue();    // the default pad's buttons are back
        mapping.ButtonToInput["A"].ShouldBe(["ButtonY"]);          // and the XML's remap applied to it
    }

    [Fact]
    public void Scenario_GameEntryPresent_TheRmpsSwapsNeverReachTheMapping()
    {
        // The other half of the XML standing in for RetroArch: its swaps are dropped along with
        // its controller choice, rather than stacked on the file's own remap. The rmp moves B
        // onto ButtonX, taking A off it; the file names a controller and remaps only C.
        StageGenesisGameOnThreeButtonPad();
        StageGameRmp(RmpSwap("y", "0"));
        _dc.WriteGameMapping(Platform, Rom, """
            <Game inheritFrom="3-Button">
              <Mapping name="C" input="ButtonY" />
            </Game>
            """);

        ResolvedMapping mapping = LoadGenesisGame();

        mapping.ButtonToInput["A"].ShouldBe(["ButtonX"]);
        mapping.ButtonToInput["B"].ShouldBe(["ButtonA"]);
        mapping.ButtonToInput["C"].ShouldBe(["ButtonY"]);
    }

    // ---- the sticks ----

    [Fact]
    public void Load_ButtonSentToTheMirroredStick_PressesNothing()
    {
        // B sent to the left stick's up (id 19) on a Genesis whose left stick stands in for the
        // Dpad. RetroArch builds that stick's Dpad presses from the physical stick, never from the
        // remapper's output, and a Dpad-only core reads no stick, so B does nothing in the game.
        StageRetroArchCfg();
        StageCoreInfo(coreDll: CoreDll, displayName: CoreDisplayName);
        StageGameRmp(RmpSwap("b", "19"));

        InputMappingConfig? result = Resolve(
            Game(emulatorPath: RetroArchExe, romDirectory: RomDir, retroArchCore: CoreDll),
            GenesisPlatform());

        result.ShouldNotBeNull();
        result.Mappings.ShouldNotContain(e => e.Input == "ButtonA");
    }

    [Fact]
    public void Scenario_ButtonRemappedOntoAStickDirection_PressesThatDirectionsButton()
    {
        // input_player1_btn_l3 = "22": L3 sends the right stick's down, which an N64 core reads
        // as C-Down. A remap target past the sixteen buttons is a stick direction.
        StageRetroArchCfg();
        StageCoreInfo(coreDll: N64CoreDll, displayName: N64CoreDisplayName);
        StageGameRmp(RmpSwap("l3", "22"), N64CoreDisplayName);
        _dc.WritePlatform(N64Platform, N64ControllersXml);

        ResolvedMapping mapping = Service().Load(Game(
            platform: N64Platform,
            emulatorPath: RetroArchExe,
            romDirectory: RomDir,
            retroArchCore: N64CoreDll));

        // C-Down presses at the left-stick click as well as on the stick
        mapping.ButtonToInput["C-Down"].ShouldBe(["AxisRightStickDown", "ButtonLeftStick"], ignoreOrder: true);
        // C-Any, the cluster, reaches it too, through C-Down and so derived
        mapping.DerivedButtonToInput["C-Any"].ShouldContain("ButtonLeftStick");
        // and the snapshot keeps C-Down on the stick alone, so the move shows as a remap
        mapping.NaturalButtonToInput["C-Down"].ShouldBe(["AxisRightStickDown"]);
    }

    [Fact]
    public void Scenario_DpadSwap_MirroredStickKeepsTheDpadItStartedWith()
    {
        // The Dpad's up and down swapped in a remap file, on a Genesis whose left stick stands in
        // for the Dpad. RetroArch works out the stick's Dpad presses from the stick itself, after
        // any remap, so the stick still presses the Dpad the controller started with.
        StageRetroArchCfg();
        StageCoreInfo(coreDll: CoreDll, displayName: CoreDisplayName);
        StageGameRmp($"{RmpSwap("up", "5")}\n{RmpSwap("down", "4")}");
        _dc.WritePlatform(Platform, """
            <Controllers default="3-Button">
              <Controller name="3-Button" analogToDigital="left">
                <Mapping name="B" input="ButtonA" />
                <Mapping name="Dpad-Up" input="ButtonDpadUp" />
                <Mapping name="Dpad-Down" input="ButtonDpadDown" />
              </Controller>
            </Controllers>
            """);

        ResolvedMapping mapping = Service().Load(Game(
            emulatorPath: RetroArchExe,
            romDirectory: RomDir,
            retroArchCore: CoreDll));

        // the Dpad's own positions swap
        mapping.ButtonToInput["Dpad-Up"].ShouldContain("ButtonDpadDown");
        mapping.ButtonToInput["Dpad-Down"].ShouldContain("ButtonDpadUp");
        // the stick's don't, and stay derived, so a binding of its own would still outrank them
        mapping.DerivedButtonToInput["Dpad-Up"].ShouldBe(["AxisLeftStickUp"]);
        mapping.DerivedButtonToInput["Dpad-Down"].ShouldBe(["AxisLeftStickDown"]);
    }

    [Fact]
    public void Load_StickRemap_InvertedStickSwapsTheButtonsOnIt()
    {
        // the right stick's y axis inverted: down (r_y+) pushes up (23), up (r_y-) pushes down (22)
        InputMappingConfig result = ResolveN64(rmp: $"{RmpStick("r_y+", "23")}\n{RmpStick("r_y-", "22")}");

        result.Mappings.ShouldContainEntry("C-Up", "AxisRightStickDown");
        result.Mappings.ShouldContainEntry("C-Down", "AxisRightStickUp");
        result.Mappings.ShouldNotContainEntry("C-Up", "AxisRightStickUp");
    }

    [Fact]
    public void Load_OneEndOfAStickAxisSwitchedOff_TakesTheWholeAxisAway()
    {
        // RetroArch takes the axis from the core once either end is remapped and gives back only
        // the ends that are, so switching the right stick's left off leaves its right dead too
        InputMappingConfig result = ResolveN64(rmp: RmpStick("r_x-", "-1"));

        result.Mappings.ShouldNotContain(e => e.Input == "AxisRightStickLeft");
        result.Mappings.ShouldNotContain(e => e.Input == "AxisRightStickRight");
        // the other axis is untouched
        result.Mappings.ShouldContainEntry("C-Up", "AxisRightStickUp");
    }

    [Fact]
    public void Load_OneEndOfAStickAxisSentToAButton_TheOtherEndPressesNothing()
    {
        // the right stick's down sent to RetroPad B (id 0), whose position the N64's B holds
        InputMappingConfig result = ResolveN64(rmp: RmpStick("r_y+", "0"));

        result.Mappings.ShouldContainEntry("B", "AxisRightStickDown");
        result.Mappings.ShouldNotContain(e => e.Input == "AxisRightStickUp");
    }

    [Fact]
    public void Load_StickDirectionRemappedToAButton_PressesThatButton()
    {
        // the left stick's right sent to RetroPad B (id 0), whose position the N64's B holds
        InputMappingConfig result = ResolveN64(rmp: RmpStick("l_x+", "0"));

        result.Mappings.ShouldContainEntry("B", "AxisLeftStickRight");
        result.Mappings.ShouldNotContainEntry("Stick-Right", "AxisLeftStickRight");
    }

    [Theory]
    [InlineData(AnalogToDigitalMode.Left, "l_x+", "AxisLeftStickRight")]
    [InlineData(AnalogToDigitalMode.Right, "r_x+", "AxisRightStickRight")]
    public void Load_RemapOfTheStickStandingInForTheDpad_IsIgnored(
        AnalogToDigitalMode mode, string direction, string stickRight)
    {
        // RetroArch reads a stick taken for the Dpad as nothing to its remapper, so remapping one
        // of its directions does nothing in the game
        StageRetroArchCfg();
        StageCoreInfo(coreDll: CoreDll, displayName: CoreDisplayName);
        StageGameRmp(RmpStick(direction, "0"));

        InputMappingConfig? result = Resolve(
            Game(emulatorPath: RetroArchExe, romDirectory: RomDir, retroArchCore: CoreDll),
            PlatformConfig(ControllerDef(
                name: "3-Button",
                isDefault: true,
                analogToDigital: mode,
                mappings: [("B", "ButtonA"), ("Dpad-Right", "ButtonDpadRight")])));

        result.ShouldNotBeNull();
        result.Mappings.ShouldNotContain(e => e.Input == stickRight);
    }

    [Fact]
    public void Load_RemapOfTheOtherStick_OnAMirroredController_Applies()
    {
        // a pad mirroring its Dpad onto the left stick that also binds the right stick (the
        // Virtual Boy's right pad): only the mirrored stick is out of the remapper's reach
        StageRetroArchCfg();
        StageCoreInfo(coreDll: CoreDll, displayName: CoreDisplayName);
        StageGameRmp(RmpStick("r_x+", "0"));

        InputMappingConfig? result = Resolve(
            Game(emulatorPath: RetroArchExe, romDirectory: RomDir, retroArchCore: CoreDll),
            PlatformConfig(ControllerDef(
                name: "Pad",
                isDefault: true,
                analogToDigital: AnalogToDigitalMode.Left,
                mappings: [("B", "ButtonA"), ("R-Right", "AxisRightStickRight")])));

        result.ShouldNotBeNull();
        result.Mappings.ShouldContainEntry("B", "AxisRightStickRight");
        result.Mappings.ShouldNotContainEntry("R-Right", "AxisRightStickRight");
    }

    // ---- root-directory detection ----

    [Fact]
    public void Load_NonPortableMode_ResolvesCfgFromAppDataPath()
    {
        // No retroarch.cfg next to the exe → RetroArchCfgLoader treats this as a non-portable
        // install and reads from {appData}/RetroArch/. Stage the cfg there and verify the
        // variant pick still flows through. The remap loader still walks {retroArchDir}/config
        // — that boundary doesn't change.
        StageCoreInfo(
            coreDll: CoreDll,
            displayName: CoreDisplayName);
        StageCoreXml(("3-Button", "257"));
        StageGameCfg(SelectDevice("257"), root: Path.Combine(AppDataRoot, "RetroArch"));

        InputMappingConfig? result = Resolve(
            Game(
                emulatorPath: RetroArchExe,
                romDirectory: RomDir,
                retroArchCore: CoreDll),
            GenesisPlatform());

        result.ShouldNotBeNull();
        result.Controller.ShouldBe("3-Button");
    }

    [Fact]
    public void Load_CoreInfoDisplayName_DrivesConfigSubfolderAndPerCoreXml()
    {
        // RetroArchCoreInfo reads `corename = "..."` from the info file; that display name (not
        // the DLL name) is then used both for the {rootDir}/RetroArch/{name}.xml lookup AND
        // for the config/{name}/{rom}.cfg lookup. Stage everything under "Genesis Plus GX" (not
        // "genesis_plus_gx_libretro") and verify the cfg's variant override resolves end-to-end.
        StageRetroArchCfg();
        StageCoreInfo(
            coreDll: CoreDll,
            displayName: CoreDisplayName);
        StageCoreXml(("3-Button", "257"));
        StageGameCfg(SelectDevice("257"));

        InputMappingConfig? result = Resolve(
            Game(
                emulatorPath: RetroArchExe,
                romDirectory: RomDir,
                retroArchCore: CoreDll),
            GenesisPlatform());

        result.ShouldNotBeNull();
        result.Controller.ShouldBe("3-Button");
    }

    // ---- interaction scenario ----

    [Fact]
    public void Scenario_PortableMode_DisplayName_CfgCascadeVariant_AndGameRmpSwap()
    {
        // Multi-feature composition: portable installation, core display name resolved via .info,
        // variant override sitting at the *core* cfg level (cascade walk has to reach it),
        // game-level cfg adds a swap, game-level rmp adds another swap on top.
        StageRetroArchCfg();
        StageCoreInfo(
            coreDll: CoreDll,
            displayName: CoreDisplayName);
        StageCoreXml(("6-Button", "513"));
        // Variant override is at the core-level cfg, not game-level — cascade walk has to find it.
        StageCoreCfg(SelectDevice("513"));
        // Game-level cfg: y→slot-x swap (physical btn 3).
        StageGameCfg(CfgSwap("y", "3"));
        // Game-level rmp: b→slot-a (coreId 8).
        StageGameRmp(RmpSwap("b", "8"));

        InputMappingConfig? result = Resolve(
            Game(
                emulatorPath: RetroArchExe,
                romDirectory: RomDir,
                retroArchCore: CoreDll),
            GenesisPlatform());

        result.ShouldNotBeNull();
        // (1) variant resolved from core-level cfg, threaded to controller name
        result.Controller.ShouldBe("6-Button");
        // (2) cfg swap effect (y → slot-x): "A" leaves ButtonX; "Y" is duplicated onto ButtonX
        result.Mappings.ShouldNotContainEntry("A", "ButtonX");
        result.Mappings.ShouldContainEntry("Y", "ButtonX");
        // (3) rmp swap effect (b → slot-a): "B" leaves ButtonA; "C" is duplicated onto ButtonA
        result.Mappings.ShouldNotContainEntry("B", "ButtonA");
        result.Mappings.ShouldContainEntry("C", "ButtonA");
    }

    // ---- user-layer override ----

    [Fact]
    public void Load_UserCoreFilePresent_WinsOverDefaultsFile()
    {
        // Defaults maps device id=513 to "6-Button"; User maps the same id to "3-Button".
        // GenesisPlatform() knows both names, so whichever file wins determines the controller.
        // (Id 1 = RETRO_DEVICE_JOYPAD default and is treated as no-override; use 513 instead.)
        StageRetroArchCfg();
        StageCoreInfo(CoreDll, CoreDisplayName);
        _dc.WriteRetroArchCore(CoreDisplayName, """
            <RetroArchCore>
              <Controllers>
                <Controller name="6-Button"><Retropad id="513" /></Controller>
              </Controllers>
            </RetroArchCore>
            """);
        _dc.WriteUserRetroArchCore(CoreDisplayName, """
            <RetroArchCore>
              <Controllers>
                <Controller name="3-Button"><Retropad id="513" /></Controller>
              </Controllers>
            </RetroArchCore>
            """);
        StageGameCfg(SelectDevice("513"));

        InputMappingConfig? result = Resolve(
            Game(emulatorPath: RetroArchExe, romDirectory: RomDir, retroArchCore: CoreDll),
            GenesisPlatform());

        // The User core file wins — "3-Button", not the Defaults "6-Button"
        result.ShouldNotBeNull();
        result.Controller.ShouldBe("3-Button");
    }

    // ---- stubs ----

    private sealed class FakeApplicationData(string path) : IApplicationData
    {
        public string Path { get; } = path;
    }
}
