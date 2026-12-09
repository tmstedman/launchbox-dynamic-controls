# Architecture

The shape of the codebase, how data flows through it, and the decisions that hold it together.

## What it does

DynamicControls is a plugin for [LaunchBox](https://www.launchbox-app.com/) that displays a controller overlay when a game launches. The overlay shows the player's physical controller with the buttons they actually need labeled — Brake / Accelerate for a racing game, Punch / Kick for a fighter — derived from whichever ROM is being launched and whichever emulator and controller are configured to run it.

The interesting work is in producing the right labels in the right positions for any combination of platform, controller, emulator, and game, given that:

- Different controllers have different physical button layouts (Xbox vs. PlayStation vs. arcade stick)
- Different emulators map controllers differently (MAME has its own input scheme; RetroArch has core-specific configs; per-emulator XML mapping files override defaults)
- Different games supply their own labels (per-game label XML, MAME `controls.xml`)
- Labels need to land in slots that match the visible controller image, which itself depends on the user's chosen template

So the input is `(game, controller, emulator, template)` and the output is a `ControllerOverlayModel` — an image path plus a list of positioned labels and per-input image renders. The work in between is the pipeline this document describes.

## Project layout

```
src/
  Core/                          # platform-agnostic logic (net6.0, no WPF, no Windows deps)
    Composition/                 # factories that wire concrete services together
    Config/                      # plugin-wide config (GlobalConfig)
    InputMapping/                # platform-specific controller button → generic input name
    Labels/                      # raw label text per generic input
    Templates/                   # the visible controller image + layout
    Rendering/                   # the final pass - calculates positions + image paths + opacity, per-input/label
    Plugins/
      ControlsXml/               # BYOAC controls.xml label source (gated on the launched emulator)
      Mame/                      # MAME-specific data sources (cfg JOYCODE remaps)
      RetroArch/                 # RetroArch-specific data sources
    Static/                      # per-game static image override under User/Static/ (the cheapest path)
    Infrastructure/              # shared infrastructure utilities e.g. IFileSystem, ILogger, etc.
    ControllerOverlayService.cs  # top-level orchestrator
    ControllerOverlayModel.cs    # the output shape
    GameInfo.cs                  # the input shape
  LaunchBox/                     # a thin-wrapper that integrates with the Windows-only WPF shell; minimal logic
                                 # subscribes to LaunchBox events and forwards to Core
tests/
  Core.Tests/                    # unit tests (no fixture files, no I/O)
  Core.IntegrationTests/         # subsystem tests (real wiring within one subsystem)
                                 # and end-to-end tests (full pipeline against Fixtures/)
docs/                            # this file lives here
```

The hard boundary is `Core/` ↔ `LaunchBox/`. Anything that needs WPF, references LaunchBox SDK assemblies, or only runs on Windows lives in `LaunchBox/`. `Core/` is a plain `net6.0` library — runnable, testable, and renderable anywhere a runtime exists. That split is what lets the whole pipeline below run on non-Windows machines with no LaunchBox installed (see end-to-end tests).

## The pipeline

A single call sequence on game launch. Steps 2–5 are each a **subsystem** — one phase of the work with a single `*Service` entry point, taking resolved types in and out. Subsystems don't share state; one subsystem's output is the next one's input. Step 1 short-circuits the pipeline rather than forming a link in that chain, so it isn't one — see [Subsystems as the unit of work and the unit of test](#subsystems-as-the-unit-of-work-and-the-unit-of-test). That independence is what holds the codebase together — each subsystem can change and be tested on its own, and is also the natural unit for integration testing, since wiring one subsystem up with real internals reaches a far wider scenario range than an end-to-end test can economically cover (see [conventions.md](conventions.md) for the three test tiers).

Top-down:

```
LaunchBox event
  → DynamicControlsPlugin
    → ControllerOverlayService.Resolve(GameInfo)
        1. StaticImageResolver.Find(game)          ─── early exit if hit
        2. InputMappingService.Load(game)          → ResolvedMapping
        3. InputLabelsService.Load(game, mapping)  → ResolvedLabels
        4. TemplateService.Load(templateName)      → Template
        5. InputRenderingService.Render(...)       → RenderResult
        6. assemble ControllerOverlayModel
  → DynamicControlsViewModel updates → WPF redraws
```

Steps 2–5 are the real work and what the rest of this document covers. Each step's contract is "input shape → output shape" and the steps don't share state — one step's output is the next one's input.

### 1. Static image fast path

Some users supply per-game pre-rendered overlays as raw images. `StaticImageResolver.Find(GameInfo)` looks for `User/Static/{platform}/{rom}.png` (or `.jpg`); if it hits, the rest of the pipeline is skipped and that image is returned directly. Cheap, and lets users override the dynamic output for specific games. This is the one user-facing data path with no `Defaults/` counterpart — shipping a static image would defeat the dynamic overlay.

Namespace: `src/Core/Static/`. Entry point: `StaticImageResolver` — a `*Resolver` rather than a `*Service` because it is a file lookup, not a subsystem. Its result *replaces* the pipeline instead of feeding the next step, and it has no internals for a subsystem test to wire up, which is also why it needs no factory in `Composition/`. See [Subsystems as the unit of work and the unit of test](#subsystems-as-the-unit-of-work-and-the-unit-of-test).

### 2. Input mapping resolution

`InputMappingService.Load(GameInfo)` produces a `ResolvedMapping`. The job: take "platform button names" (e.g. `Cross`, `Square` for PlayStation) and produce a map to "generic input names" (e.g. `ButtonA`, `ButtonB`) that the rest of the codebase reasons about.

The resolution chain, highest priority first. Each link is an `IInputMappingProvider`, and **the first to answer supplies the whole mapping** — the controller and any remap of it — so providers do not stack:

1. **Per-game entry** — a `<Game launchBoxId= romName=>` in the platform's `Controllers.xml`, found by its LaunchBox ID, else its ROM name. The entry's `inheritFrom` picks the controller, or the platform default when it names none, and its `<Mapping>`/`<Unmap>`/`<Control>` entries overlay that controller. An entry with a `launchBoxId` covers every ROM LaunchBox files under that ID; one with only `romName` covers that ROM.
2. **RetroArch** — the core config and per-content overrides pick the controller, and the game's cfg and remap file apply the player's button swaps to it.
3. **MAME** — lays the JOYCODE assignments read from the emulator's `cfg/` files onto the platform's default controller.
4. **Platform default** — the controller selected from `Platforms/{platform}/Controllers.xml`.

A provider returns a `ProvidedMapping`: the controller as `Controllers.xml` declares it (`Natural`) and the mapping the player has (`Current`). They differ when the provider knows of a remap, and the service resolves both so the renderer can tell a button that has moved from one in its usual place — whichever provider moved it.

A per-game entry replaces an emulator's controller choice and swaps rather than layering onto them. The entry stands in for what the RetroArch and MAME providers do for an emulator the plugin cannot read, and stacking the two would double-count a swap both describe. `PerGameMappingProvider` logs at debug that the entry supplies the whole mapping, so a cfg or rmp it hides isn't a silent mystery; it doesn't ask the emulator providers whether one exists, since running them would put back the dependency on their files that the replacement removes. An entry that names no controller is read against the platform default, never the pad RetroArch selected, because its button names come from some controller's vocabulary and another pad may not have them. A clone doesn't inherit its parent's entry, unlike its labels: labels describe the game, which a clone shares, while a mapping describes the player's setup, which MAME and RetroArch keep per ROM, so the parent's entry would switch off a configuration written for the clone. For the same reason a ROM name is matched whole, without the region-tag fallback labels have. The shipped files include no game entries; they are for a user's own setup.

A game entry is a separate element from `<Controller>` though written the same way, because its mappings mean something different: a controller's are what its buttons naturally do, while a game's are a remap of the controller it inherits from, so a button it moves is drawn as the physical button the player presses.

On Arcade the replacement covers port naming too. The `TYPE:tag:mask` names a MAME cfg supplies — every port's alias (`ResolvedMapping.ButtonAliases`) and the qualified buttons of a repeated type's earlier ports — come from `MameMappingProvider`, which is not asked once the entry answers. A game with an entry therefore has only the bare port types its `Controllers.xml` declares plus those the entry maps itself, and a label written in the qualified form no longer matches it.

(All paths resolve through the `Defaults/`+`User/` layering — see [Config layering](#config-layering).)

After the base mapping is built, the service applies `AnalogToDigital` mirroring — if the configured controller has a Dpad and a left stick, the Dpad input drives both, so the rendered overlay shows labels on both at once. When a provider has swapped buttons, the stick mirrors whichever Dpad the provider names (`InputMappingConfig.DpadMirrorSource`), else the current one. RetroArch's names the Dpad as it was before its swaps, because RetroArch works out the stick's Dpad presses from the stick itself, after any remap: swapping the Dpad's up and down swaps the Dpad's labels but not the stick's.

Last, after whichever provider's remap, `ControlResolver` resolves the `<Control>` declarations in the platform's `Controllers.xml` — a platform button that stands for several others, like `Dpad-Any` for the four directions. They are the selected controller's, with a game entry's own laid over them by name. It reaches whatever its members currently reach.

Running last is the whole point of the indirection. An emulator config binds directions one at a time and has no way to name a control as a unit, so a button that *does* name one has to be re-read against wherever its members actually ended up. Writing the generic inputs into the control instead would fix them at the moment the file was written — measured over the ROM pack, that costs thousands of games a label, the stick losing its text wherever a cfg had moved the directions beneath it. A per-game entry is applied before the control resolves too, for the same reason: a control says something about the physical controller, so it should describe whatever that controller's buttons ended up driving.

A control is **appended, never displacing**. A button that drives an input directly outranks one that merely stands for buttons reaching it, so the direct binding keeps the reverse lookup and decides which image the player is shown. The natural snapshot is resolved the same way against its own members, so `InputImageResolver` compares a control's natural reach with its current one as it does any other button's.

This replaced `WholeInputDeriver`, which did the same job for a fixed set of names Core knew — `ButtonDpad`, `AxisLeftStick`, `AxisRightStick` — discovering the whole-and-parts pairing from the natural mapping. Saying it in the platform's own file makes the relationship data, and lets a platform declare whatever its hardware actually has (the N64's `C-Any`, the Gamecube's `L-Any`/`R-Any`).

`ResolvedMapping` carries two reverse-direction snapshots (`NaturalButtonToInput`, `NaturalInputToButton`) of the controller as declared, before any remap, so the renderer can later detect when a button has been remapped — by a game's Controllers.xml entry or an emulator's swaps alike — and choose the right artwork.

Namespace: `src/Core/InputMapping/`. Entry point: `InputMappingService`. Emulator-specific providers are pluggable — see [Plugin architecture](#plugin-architecture).

### 3. Label resolution

`InputLabelsService.Load(GameInfo, ResolvedMapping)` produces a `ResolvedLabels`. The job: produce display text per *generic* input name (`ButtonA → "Brake"`), having merged per-game labels with platform defaults and translated through the mapping.

Each `IInputLabelsLoader` is tried in order. The first one with non-empty data for this ROM wins:

1. **Per-game entry** in `Platforms/{platform}/Labels.xml` — one file per platform holding a `<Game>` element per title. Looked up by `launchBoxId`, then by case-insensitive `romName`, then by a normalised `romName` — `RomNameUtils.NormalizeRomName` strips `(...)` and `[...]` groups from both sides, so region and revision tags don't cost a match. The `User\` file's entries are tried before the shipped ones at each step, and replace every shipped entry sharing either key
2. **MAME controls.xml** (only if the emulator is MAME) — has labels for thousands of arcade games

If no loader has game labels, the `<Defaults>` block of `Platforms/{platform}/Labels.xml` is used on its own — the pause/start labels common to the platform.

Every entry in that `<Defaults>` block is inheritable. When a game *does* have its own labels, defaults are merged in for any set of platform buttons the game didn't name, so Start = "Pause" applies to every Genesis game even if the game only specifies racing labels. The game's entries, the User `<Defaults>` and the shipped `<Defaults>` are layered in that order; whether two entries name the same buttons is decided by the set they name — in any order, and with a MAME port's `TYPE:tag:mask` read as the port it names — so a later layer is overridden however an earlier one spells the buttons. Clone-of ROMs inherit their parent's labels. The final dictionary is keyed by generic input name (`ButtonA`, `AxisLeftStickUp`).

A game whose controls change with the vehicle, view or mode can declare `<ControlSet name>`s inside its `<Game>`. Each is resolved the same way, over the platform's `<Defaults>` but not over the game's own direct `<Input>`s, which stay its default — one picture of all its controls — and the sets ride on that default's `ResolvedLabels.ControlSets`. An entry with sets is the game's answer even with no default of its own: the default then falls back to the platform's `<Defaults>` rather than to the next loader, so one game's default and sets never come from two sources.

The `IsGameSpecific` flag tells the renderer "the game contributed at least one of its own label entries." This flips the meaning of `showIf="auto"` on a template — see below. `GameLabelled` says which inputs those entries spoke for, since a game's labels always have the platform's defaults merged beneath them; `<Condition match="game-label">` reads it.

A composite control's own label is reconciled against its parts' by `WholeLabelCollapser`, during rendering rather than here — see [Rendering](#5-rendering). It works in both directions: a direct whole-only mapping with no per-direction breakdown copies the whole's text onto all four directions; 2, 3, or 4 directions that already agree on identical text (with the rest genuinely blank) copy that shared text back onto the whole's own key. Individual entries are never removed. This is what lets `Layout.xml` express "some directions are labelled, merge them" via `<Condition match="agree">` without the template needing to special-case "whole-only" versus "all-four-agree" — both leave the same signal on the whole's key.

Only the second direction fires on shipped data. The first needs a platform button bound straight at a generic whole, and since every shipped platform declares its composites with `<Control>` over the parts instead, a label reaches the four directions first and the whole is written from them. It stays supported for a `User\` override that does bind a whole directly.

There is no fixed table of composites in Core any more. This pass takes them from the active template's `<Whole>` declarations, which is also why it runs here rather than during label resolution: a template has been chosen by now, and the template is what knows which of its inputs are composites. The mapping side takes the same kind of relation from the platform's `<Control>` declarations. Neither needs a name the engine knows in advance.

Namespace: `src/Core/Labels/`. Entry point: `InputLabelsService`. Emulator-specific loaders are pluggable — see [Plugin architecture](#plugin-architecture).

### 4. Template resolution

`TemplateService.Load(templateName)` produces an immutable `Template`, cached for the process lifetime per template name. The template is the visible controller (`Xbox Series X`, `Sega Genesis 3-Button`, etc.).

`TemplateService` leans on three pieces:

1. **`TemplateLoader`** parses `Templates/{templateName}/Layout.xml` into a raw `LayoutDocument` — a tree of `InputNode`, `ContainerNode`, `OneOfNode`, `ConditionNode`. Pure XML deserialisation.

2. **`LayoutResolver`** transforms the raw config into `ResolvedLayout` — the same tree but resolved: relative coordinates → absolute canvas positions, image filenames derived from input names, overlay paths resolved via `TemplateImageResolver`, style chains flattened, `showIf` strings parsed to enum, a Container's `vAlign` shifting its origin by its own fixed slot count before slots are laid out, collapsing-Container metadata stamped. It also precomputes two lookups off the resolved tree so the renderer can run without re-walking it: `CollapseInfo`, for render-time slot adjustments, and `FixedImageInputs`, the inputs any render draws with `fixedImage`. Whole-control visibility fan-out needs no precomputing: the `<Whole>` declarations in `<Head>` resolve to a name-to-parts dictionary carried on `ResolvedLayout`, and the render reads it by name.

3. **`TemplateImageResolver`** finds the base image (`BaseImage.png`) and resolves each image filename to a *pair* of candidates: a **styled** path (`Templates/{template}/{platform}/{controller}/{file}`, else `Templates/{template}/{platform}/{file}`, else none) and a **generic** path (`Templates/{template}/{file}`, else the shared `Templates/{file}`). It doesn't pick between them — that is a render-time decision taken from the input's mapping state, see [Rendering](#5-rendering).

The result, a `Template`, holds the resolved layout, the image source, and the base image dimensions. Cached because templates rarely change and re-parsing them on every game launch would be wasteful.

Namespace: `src/Core/Templates/`. Entry point: `TemplateService`. The raw `LayoutDocument` (DTOs) → `ResolvedLayout` (immutable domain) transition is the canonical example of the three-layer type model from [conventions.md](conventions.md).

### 5. Rendering

`InputRenderingService.Render(Template, ResolvedMapping, ResolvedLabels)` produces a `RenderResult` — flat lists of `RenderedLabel` and `RenderedImage`, each with absolute canvas positions, opacity, blur radius, and the input name they belong to.

The internal flow is two passes:

**Layout filtering** (`LayoutFilter`) walks the template's resolved element tree applying visibility rules:

- `InputDefinition` → always considered; its own image is filtered by `showIf` against the label/mapping context
- `Container` → always rendered once reached; it never decides its own inclusion (unlike the `<Group>` it replaced), so an explicit wrapping `ConditionElement` is what drops a whole cluster. Members still handle their own individual visibility via `showIf`
- `OneOf` → only the first alternative with a visible render is rendered; the rest are dropped
- `ConditionElement` → rendered only when its explicit check passes against the named inputs' label/mapping state — a direct dictionary lookup, not a fold-in over its own descendants, so it can gate on a name its children never render themselves. A name the template declared as a `<Whole>` expands to its parts first; `atLeast` says how many must match (default: all), and `match="agree"` additionally requires that the matching ones all carry *the same* label text and the rest carry none
- `LabelElement` (a loose `<Label>` found somewhere other than as a direct child of its own `<Input>`, most usefully under a `<Condition>`) → since it can only be reached by having already recursed through every wrapping `Condition`/`Group`/`OneOf` above it, no further check happens here; it's added to whichever `InputDefinition` was ambient when `LayoutFilter` reached it (tracked during its own walk — see `Templates/LayoutResolver`'s matching `BuildContext.CurrentInputName`, used to resolve the same ambient identity at template-load time, one layer earlier) and rendered on equal footing with that Input's own static `Labels`. A label carrying its own `inputs=` names its owner instead, and is matched to the first of those names that rendered once the walk is over — ownership there depends on what this game drew, so it cannot be settled while walking. There is no `RenderElement` — an Input's own image is described directly by its own attributes, not a separate child that could ever appear loose.

`showIf` modes: `label` (show when this input has a label), `mapping` (show when a platform button drives it), `auto` (label-mode if the game contributed its own labels, else mapping-mode), or omitted (always).

Then the filter computes per-input Y-offset adjustments for collapsing Groups: members whose images are all zero-opacity vacate their slot, shifting subsequent members up by the group's gap. The collapse-info dictionary (built by `CollapseGroupBuilder`) keys this lookup by reference identity, deduplicating per-group. If the group's `vAlign` isn't `top`, every member also gets a uniform correction here: `LayoutResolver` anchored `bottom`/`center` against the group's *fixed* slot count when the template was resolved, but a vacated slot means fewer are actually left, so the same `vAlign` shift is re-derived against the count that's actually left and the difference folded into the running offset before the vacate adjustments are added on top — keeping the anchor pinned to the declared `y` regardless of how many slots collapse away.

**Image and label rendering** (`InputImageRenderer`, `InputLabelRenderer`) then walks the filtered layout per input, resolves image paths through the mapping-aware `InputImageResolver`, and emits the final `RenderedImage` / `RenderedLabel` records carrying positions, sources, opacity, and the input name. The `InputName` metadata lets end-to-end tests assert that the right label landed on the right input slot.

Last, **`LabelLineSplitter`** turns a label written on several lines (`&#10;` in `Labels.xml`) into one `RenderedLabel` per line, `RenderingDefaults.LabelLineHeight` apart and centred as a block on where the label would sit on one line. The pause theme and the preview tool therefore never lay out more than one line, so where each line goes doesn't depend on the font they draw it in. A line break at either end is dropped first, since not every label source trims one. Each line records the whole label in `LineOf`, and `FullText` reads it (falling back to `Text` for a one-line label) for readers that want what the label says rather than how it is drawn — the label dump tool, and the E2E `ShouldHaveLabel` assertion.

`InputImageResolver` is where the styled/generic pair from step 4 gets decided, by classifying the input against the mapping:

- **Unmapped** — no platform button drives this input. An identity render falls back to the generic image (platform-styled art for a button the controller doesn't have would mislead); a `useImage` render still honours the styled variant, because it's borrowing another input's asset rather than claiming one of its own.
- **MappedDefault** — a platform button drives the input and it's that button's natural target. The platform button's own file wins (`B.png` before `ButtonA.png`), falling back to the generic.
- **Remapped** — a platform button drives the input, but that button naturally targets something else. The image follows the *physical* button, so the player sees what they're actually pressing. A button with no platform picture of its own (a d-pad direction has none) shows the generic picture of what it normally drives instead — the left arrow, not the A glyph of the position it landed in — but only on a platform with a picture of at least one of its own buttons (a `{platform}` folder holding only a combined picture doesn't count). That art pictures the emulated controller, so a position shows what the game receives there, a trigger included. A platform with none (Arcade) pictures the player's own pad, where the position's own generic is the right picture, and a cfg's button numbering says nothing about what its buttons look like. A `fixedImage` render whose button (for a composite, a button driving one of its parts) usually drives another fixed input (`ResolvedLayout.FixedImageInputs`) is resolved against the natural snapshot instead, so it draws what it would with nothing moved — the direction lists' rows, whose icon is all that says which way to press, keep their arrows through a swap among themselves. A button from an unfixed position still shows its own picture. Every remap is Remapped, whichever provider made it: an emulator's swap and a per-game `<Mapping>` both move a button away from where the declared controller puts it.

Before any of these, a declared `<Whole>` that two or more platform buttons drive between them looks for the platform's picture of those buttons together (`CombinedImage`: `{platform}/{buttons, sorted by name and space-joined}.png`, so swapping two buttons between the parts names the same file). It exists because the covering button the classification would otherwise pick can be a wider control — `C-Any` reaches all four C directions, so it covers the left-right pair too — and its picture is of more than the row stands for. A file that isn't there falls through to the three cases unchanged. When the image finally chosen is the generic and the generic isn't on disk, `InputImageResolver` logs it (`ResolvedImagePaths.GenericExists`); the resolver itself can't, since a probe for a platform file that isn't there misses its generic too.

Namespace: `src/Core/Rendering/`. Entry point: `InputRenderingService`. The render pass only ever sees resolved types — it doesn't know about platforms or emulators (see [Renderer doesn't know about platforms or emulators](#renderer-doesnt-know-about-platforms-or-emulators)).

### 6. Assembling the model

`ControllerOverlayService` packages the `RenderResult` into a `ControllerOverlayModel` along with the canvas dimensions (from the template's base image, defaulting to constants in `RenderingDefaults` when none exists). The WPF view-model in `LaunchBox/` consumes this model and the WPF view renders the image and labels at the positions the model specifies.

Each control set is rendered the same way, with the same mapping and template, into a model of its own on the default's `ControlSets`; a set that fails to draw is logged and left empty under its name, and so is the default of a game with sets, so neither costs the other. The view model keeps the sets that drew anything as its pages, leaving the default out, and the pause screen opens on the first set each launch; a game without sets, or none of whose sets drew, shows its default. `ControllerOverlayModel.HasGameLabels` says whether a default carries labels of the game's own, a summary of its sets a client may offer beside them, or only the platform's, which an entry with sets and no default of its own falls back to; it is read from the resolved labels, so an input the template has no place for still counts. The Preview tool reads it to draw a game's default beside its sets only when the game wrote one; the pause screen doesn't read it. Left and Right, Page Up and Page Down, an XInput pad's D-pad Left and Right and its bumpers step through the pages, wrapping at either end, and the canvas's bottom-left corner names the set on screen and its position; a game with one set that drew shows its name alone, with nothing to step to. The inputs are polled, because Big Box reads its own controller and hands the theme no key events (a `PreviewKeyDown` handler on the theme root never fired, though it listened for handled events too). The theme has no code-behind, so it switches the polling on with an attached property (`dc:ControlSetInput.Enabled`): LaunchBox builds the theme afresh for each pause, so the poll runs from the root's `Loaded` to its `Unloaded`, on a `DispatcherTimer`, and only when there is another set to step to. One theme is polled at a time: one that loads while another polls takes over, and the earlier one's unload leaves it polling. The WPF handlers only forward to `ControlSetInput`'s `ThemeLoaded`/`ThemeUnloaded`, and the timer sits behind `IPollTimer`, so what each event does is tested without WPF. Big Box hides the theme and then unloads it as the game resumes; nothing steps while the theme is hidden, so one shown but never unloaded can't turn pages from keys pressed in the game. An error in the theme's handlers or the poll is logged and stops the poll for that pause rather than reaching Big Box. The keyboard is read with `GetAsyncKeyState`, which needs no focus, and pads with XInput (Xbox controllers and what presents as one; a PlayStation or DirectInput pad isn't seen), only those connected as the pause screen opens, since asking after an empty slot is slow on some Windows versions. A press steps on its edge, read across every source at once, so a press two of them report (a pad whose D-pad a mapper also sends as arrow keys) turns one page; a button already held as the screen opens doesn't, and the page is kept between pauses until the next launch. Nothing is taken from the menu, which for these inputs does nothing, being vertical. What each source found as the screen opened, and the first press from each, are logged, so one test on a real install shows what is read. The Preview tool draws every set that drew (`ControllerOverlayModel.DrawnControlSets`, the one definition both follow), marked as the pause screen marks them: two or more each numbered on a page of its own, with a contact sheet of them, the default not among them, as the game's own file (`{rom}.png`), and a game's only set, named alone, as that file itself. Beside either goes the default, as `{rom}.default.png`, when the game wrote one.

## Plugin architecture

`Labels/` and `InputMapping/` both delegate part of their resolution to a pluggable, ordered list of contributors. Each emulator-specific source lives under `Plugins/{Emulator}/` and implements one or both of two interfaces:

- `IInputLabelsLoader` — given `GameInfo`, returns labels for the ROM or null if it doesn't recognise it
- `IInputMappingProvider` — given `GameInfo` and the platform's controllers, returns the controller in play and any remap of it (a `ProvidedMapping`), or null

The owning service tries contributors in priority order until one returns data. Every contributor also answers `IsEnabled(GlobalConfig)`, so a user can switch a whole emulator integration off (`EnableMame`, `EnableRetroArch`) without the service knowing what a config flag is. Adding a new emulator is a folder under `Plugins/`, an implementation of the relevant interface, and a registration line in the corresponding factory — no service code changes.

### `Plugins/ControlsXml/`

Reads the BYOAC `controls.xml` database to supply labels for thousands of arcade ROMs. It sits in its own folder rather than under `Mame/` because the database is emulator-agnostic data; the source gates *itself* on the launched emulator being MAME, and is not tied to the `EnableMame` flag.

### `Plugins/Mame/`

Reads the per-game MAME `cfg/` files to detect JOYCODE remaps, contributed as an `IInputMappingProvider` that lays them onto the platform's default controller. Only active when the configured emulator is MAME and `EnableMame` is set.

### `Plugins/RetroArch/`

Reads the RetroArch cfg cascade and per-game `.rmp` remaps to detect game-specific controller variant overrides and button swaps, contributed as one `IInputMappingProvider`: the controller it picks is the natural state and the swaps are applied to a copy of it. Only active when the configured emulator is RetroArch.

A remap can send a button to another button or to one of the eight stick directions (RetroArch's ids 16–23, after the sixteen buttons). Either way the platform button at the target appears at the button too, so a Nintendo 64 remap sending L3 to the right stick's down shows C-Down at the left stick's click. A remap file can remap a stick's own directions too (`input_player1_stk_r_y+`), so an inverted stick swaps its directions' labels. Remapping either end takes that axis from the core whole, so an end the file leaves alone presses nothing. The stick a mirrored platform reads as its Dpad (`analogToDigital`) is the exception: RetroArch reads it as nothing to its remapper, so remaps of it are skipped. A cfg's stick-axis bindings aren't read.

**What the plugin resolves vs. what it trusts** — `Controllers.xml` is treated as already incorporating all non-game-specific configuration: the joypad driver choice, core-level cfg overrides, and core-level remaps. The plugin only resolves game-specific overrides on top of that base. Button swaps are not re-derived from non-game-specific layers because resolving them requires knowing the physical controller's button layout via RetroArch's autoconfig — a per-hardware mapping the plugin cannot reliably reconstruct. Which controller type is active (`input_libretro_device_p1`) is the exception: it is an explicit discrete choice with no hardware dependency, so it is read from the full remap cascade (game → content-dir → core → common, first match wins).

## Other namespaces

The remaining namespaces under `Core/` aren't pipeline subsystems — they support the ones that are.

### `Composition/`

The wiring layer. One factory per top-level subsystem (`TemplateFactory`, `InputLabelsFactory`, `InputMappingFactory`, `InputRenderingFactory`, `ControllerOverlayFactory`) plus `ConfigLoader`. `ControllerOverlayFactory.Create(rootDir)` is the top — it builds the `LayeredFileSystem`, loads the merged `GlobalConfig`, and threads both into the per-subsystem factories. This is where the dependency graph lives — anything that needs a `new`, lives here.

### `Config/`

Plugin-wide configuration (`GlobalConfig`) deserialised from `GlobalConfig.xml` at startup — default template name, debug logging, and which plugin sources (MAME, RetroArch) are enabled. Loaded by `ConfigLoader` (in `Composition/`), which merges the `User/` file over the `Defaults/` one field-by-field (see [Config layering](#config-layering)). Read by `DynamicControlsPlugin` to configure the resolver.

### `Infrastructure/`

Cross-cutting utilities: `IFileSystem` (testable filesystem abstraction), `LayeredFileSystem` (the `Defaults/`+`User/` two-tier path resolver that wraps `IFileSystem` — see [Config layering](#config-layering)), `IApplicationData` (abstracts `%APPDATA%` lookup), `ILogger`, `ImageHeader` (PNG/JPEG header parser for image dimension reads without WPF), `FileUtils`, `RomNameUtils` (ROM-name normalisation, used for the fuzzy label lookup). Implementations are injected via the `Composition/` factories.

## Key design decisions

### Three-layer type model

Raw config DTOs → resolved domain types → built domain types. Each layer is immutable once the next is constructed. The boundary is enforced by type — raw configs are mutable `Node`/`Config` records; resolved types are immutable records exposing `IReadOnlyList` / `IReadOnlyDictionary`. See [conventions.md](conventions.md) for the full pattern. This is the most important design decision in the codebase because it forces every subsystem to make its raw→resolved boundary explicit.

### Cache once, read forever

Templates are loaded once per process and cached per template name. `ResolvedMapping` is constructed per game launch but reused across the render pass. `CollapseInfo` is precomputed at template-load time and reused on every render; whole-control visibility fan-out is a direct name lookup into the template's own resolved `<Whole>` table, with nothing further to precompute. The result: a game launch's overlay costs about as much as rendering, not loading.

The cache is process-scoped, not LRU — we're assuming a single LaunchBox session uses a small handful of templates. Template edits require restarting LaunchBox; we don't watch the filesystem.

### Plugin sources as composable loaders

`IInputLabelsLoader` and `IInputMappingProvider` are interfaces with an ordered list of implementations. The service tries each in priority order until one has data. Adding a new emulator's data source means adding a loader and registering it in the factory — no service code changes. This is how MAME, RetroArch, and per-game entries coexist.

### Visibility as a pipeline, not a flag

Each render decision asks "should this be visible *now*" with explicit modes (`label`, `mapped`, `auto`, `always`) rather than mutating opacity through a single global flag. `showIf="auto"` switching its meaning based on whether the game has its own labels is the trick that lets the same template work for both a game with labels and one without — the same `<Input>` shows the controller button shape when there's no label, and dims out (deferring to the label) when there is. It also lets `MameControlsXmlSource` act as a button mask for Arcade games: because controls.xml supplies game-specific labels, `auto` resolves to `HasLabel` — only buttons the game actually uses are active. For platforms with custom images but no per-game labels (e.g. Sega Genesis default), `auto` resolves to `IsMapped` — all mapped buttons are active.

### Collapsing stacks as opt-in

`<Container>` is normally a vertical layout of always-visible elements. Adding `collapse="true"` switches it into a mode where invisible (zero-opacity) members vacate their slot and subsequent members shift up. This produces a clean look when only some inputs from a cluster (e.g. arcade buttons) have labels — instead of seeing five labelled spots interspersed with empty space, you see the labelled spots tightly stacked. The data structure for this (`CollapseInfo`) is keyed by reference identity to handle the case where the same `OneOf` slot contains multiple `InputDefinition` alternatives.

### Explicit conditions over implicit descendant fold-in

`<Group>` — the type `<Container>` replaced — decided its own visibility from `AnyVisible`: "does anything inside me have a visible render", which only ever asks about the subtree's *own* inputs. That's fine until a subtree's visibility legitimately depends on an input it doesn't render at all: "show these per-direction icons only once *the whole control's* label agrees with them", where the whole isn't one of the icons being drawn.

`<Condition>` breaks that coupling by naming the inputs to check independently of its children, by direct dictionary lookup. `<Container>` then dropped the implicit half entirely, so a cluster's inclusion is now always a stated fact in the template rather than something derived from what it happens to hold. Two alternatives containing the same inputs and differing only in *when* they apply — one merged directional label against four separate ones — cannot be told apart by content at all, so there was never a fold-in that could have chosen between them.

What a `<Condition>` can say grew with the templates that needed it. `atLeast` replaced the original `any`/`all` pair once "two or more of these four" turned out to be the real question (`any` is `atLeast="1"`; the default, every name, is `all`). `match="agree"` was added because counting cannot separate four directions that each say something different from four that all say the same thing — both have four labels, and they are drawn completely differently. `match="game-label"` followed once a platform default on the DS right stick drew faded face buttons beside every game: `label` cannot tell an inherited default from a label the game wrote. And a `<Whole>` name expands to its parts, so the common case states the control rather than listing its directions.

### Coordinate origins as a stack

Coordinates in `Layout.xml` can be absolute (`x="100"`) or relative (`x="+5"`, `x="-10"`). `Coordinate.Resolve(origin)` applies the origin if relative, ignores it if absolute. The `LayoutResolver` threads the current origin (canvas → input → render) through the build context, so authors can write coordinates relative to the enclosing container without manually tracking absolute positions. The resolved layout has only absolute doubles — the relativity is a compile-time concept that doesn't survive into the rendered output.

### Subsystems as the unit of work and the unit of test

A subsystem is one phase of the pipeline — `InputMapping/`, `Labels/`, `Templates/`, `Rendering/` — with one `*Service` entry point and resolved-type input and output. Subsystems don't share state: one subsystem's output is the next one's input, so each can be thought about, changed, and tested on its own.

**Three signals travel together, and a new candidate should earn all three**: a `*Service` entry point, a factory in `Composition/`, and a subsystem-tier test. Two things sit outside deliberately:

- **`Static/` is not a subsystem.** It short-circuits the pipeline rather than forming a link in it — on a hit its result replaces everything downstream, on a miss it contributes nothing to what follows. `StaticImageResolver` has no domain collaborators, so a subsystem test of it would be identical to its unit test. It has none of the three signals, and shouldn't.
- **`ControllerOverlayService` is not a subsystem** either, despite the suffix. It is the orchestrator that runs them.

The test tiers follow this split:

- **Unit tests** (`tests/Core.Tests/`) — one class at a time, collaborators substituted
- **Subsystem tests** (`tests/Core.IntegrationTests/Subsystem/`) — one subsystem wired up for real; scenario data lives inline next to the assertions, so each test covers a focused case without a new fixture tree
- **End-to-end tests** (`tests/Core.IntegrationTests/EndToEnd/`) — the full pipeline against an on-disk `Fixtures/` tree, proving the wiring against real data
- **Shipped-data tests** (`tests/Core.IntegrationTests/ShippedData/`) — no pipeline: a file from `assets/` itself is under test, read from disk, for the facts that used to live in code and must not drift now they are data

Roughly: subsystem tests are where you cover lots of scenarios, E2E tests are where you prove the wiring works against real data, and unit tests are where you pin edge cases for individual classes.

### Renderer doesn't know about platforms or emulators

The render pass takes `Template`, `ResolvedMapping` and `ResolvedLabels`. It doesn't know whether labels came from MAME, RetroArch, or a static XML; it doesn't know which controller is plugged in. All platform/emulator-specific knowledge has been baked into the resolved types by step 3. This keeps the renderer testable in isolation (see `Core.Tests/Templates/`) and lets contributors add new platforms without touching rendering code.

### Config layering

Plugin data is split into two trees under the root: `Defaults/` (shipped, replaced wholesale on every update) and `User/` (the user's own files, never touched by an update). Loaders resolve through `LayeredFileSystem`, which prefers a `User/` copy and falls back to the shipped one, so a loader never needs to know which layer a file came from. That indirection is what keeps customizations update-safe without a migration step — the updater only ever writes `Defaults/`.

`Templates/`, `Logs/`, and the RetroArch emulator config tree live at the root and bypass layering — templates ship fixed, logs are output, and RetroArch's own configs are read from the emulator install, not the plugin data folder.

Most files shadow wholesale. `GlobalConfig.xml`, `Platforms/{platform}/Labels.xml` and `Platforms/{platform}/Controllers.xml` merge instead, and a couple of loaders address one layer directly rather than taking the usual resolution. Which files merge, at what granularity, and what a release zip may write are specified in [config-layering.md](config-layering.md).

## Extension points

If you want to contribute, these are the most likely entry points and the conventions for each.

### Add a new emulator's data source

Add a folder under `src/Core/Plugins/{Emulator}/`. Implement `IInputLabelsLoader` (for labels) and/or `IInputMappingProvider` (for mappings). Register in the relevant factory (`InputLabelsFactory`, `InputMappingFactory`). The loader receives `GameInfo`; it should return null for ROMs it doesn't recognise rather than throw.

### Add a new platform

Place a `Defaults/Platforms/{platform}/Controllers.xml` with the controllers that exist for that platform. The one the root names, `<Controllers default="…">`, is used when nothing selects a variant (falling back to the first in document order if it names none); users can override per-game with a `<Game>` entry in the same file. Game labels and the platform's inheritable defaults share one file, `Platforms/{platform}/Labels.xml`. A variant that extends another can `inheritFrom` it rather than restating its mappings, and a control that works as a unit (a stick, a D-pad, a C-cluster) gets an `<Control>` naming the buttons it is made of — see [templates.md](templates.md) for the full rules on both. Shipped data goes under `Defaults/`; a user can shadow any of it from `User/` (see [Config layering](#config-layering)). No code changes are required — the resolution is platform-agnostic.

### Add a new template

Make a folder under `Templates/{templateName}/`. Drop a `BaseImage.png` for the controller's chassis. Write `Layout.xml` describing the slots — see [layout-xml-schema.md](layout-xml-schema.md) for the schema. Per-input images can live alongside (`ButtonA.png`) or in platform-specific subfolders (`Templates/{template}/{platform}/ButtonA.png`) for a platform-specific look. The template is loaded by name; nothing needs to be registered in code.

### Add a new layout container

Create a `*Node` raw DTO under `Templates/LayoutDocument.cs`, a resolved `ILayoutElement` type under `Templates/LayoutElements.cs`, parsing in `TemplateLoader`, and a `Build*` method in `LayoutResolver`. Update `LayoutFilter`, `VisibilityEvaluator`, and `CollapseGroupBuilder` to handle the new type. The existing `<Container>`, `<OneOf>`, `<Condition>` types are good templates for the pattern.

### Add a new render condition

Add an entry to `ShowIfCondition`, the `ParseShowIf` switch in `LayoutResolver`, and the visibility logic in `VisibilityEvaluator`. Document the new mode in the `<Input>`/`showIf` schema. The renderer is the only consumer.

## What's outside the scope of this document

- The Windows/WPF plugin shell (`src/LaunchBox/`) — small enough to read directly
- Build/test pipeline — see the root README
- Code style and conventions — see [conventions.md](conventions.md)
- Per-class API documentation — XML doc comments are authoritative; this document is for the "why" and the data flow only
