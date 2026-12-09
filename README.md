# Dynamic Controls

[![CI](https://github.com/tmstedman/launchbox-dynamic-controls/actions/workflows/ci.yml/badge.svg?branch=master)](https://github.com/tmstedman/launchbox-dynamic-controls/actions/workflows/ci.yml)
[![Unit coverage](https://img.shields.io/endpoint?url=https://gist.githubusercontent.com/tmstedman/50c7b51e44254e976e548f232d259cfc/raw/unit-coverage.json)](https://github.com/tmstedman/launchbox-dynamic-controls/actions/workflows/ci.yml)
[![Integration coverage](https://img.shields.io/endpoint?url=https://gist.githubusercontent.com/tmstedman/50c7b51e44254e976e548f232d259cfc/raw/integration-coverage.json)](https://github.com/tmstedman/launchbox-dynamic-controls/actions/workflows/ci.yml)

<table>
  <tr>
    <td width="33%"><img src="docs/images/Screenshot%20SFII%20CE.png" alt="Dynamic Controls overlay on Street Fighter 2: Champion Edition" width="100%"></td>
    <td width="33%"><img src="docs/images/Screenshot%20Jak%20II.png" alt="Dynamic Controls overlay on Jak II" width="100%"></td>
    <td width="33%"><img src="docs/images/Screenshot%20Super%20Mario%2064.png" alt="Dynamic Controls overlay on Super Mario 64" width="100%"></td>
  </tr>
</table>

A controller button overlay plugin for LaunchBox and Big Box. Instead of a static image per game, it generates the pause-screen overlay dynamically from configuration - picking the right button art and labels automatically per platform, controller variant, and game.

## Requirements

- **LaunchBox / Big Box 13.3 or newer** on **Windows**, with the pause-screen feature enabled. 13.3 is the release where LaunchBox moved to .NET 6, which the plugin targets - it cannot load on anything older.

## Installation

1. Download `launchbox-dynamic-controls-ALL-<version>.zip` from the [Releases page](https://github.com/tmstedman/launchbox-dynamic-controls/releases).
2. Extract it into your LaunchBox folder (wherever `LaunchBox.exe` lives).
3. In LaunchBox / Big Box's **pause-screen settings**, set the pause theme to **Dynamic Controls**.
4. Restart LaunchBox / Big Box.

> **Updating?** Re-extract over your existing install. Your customizations live under `Data\Dynamic Controls\User\`, and no release zip contains a single file you authored - only the shipped `Defaults\` and `Templates\` folders are overwritten. (The zips do refresh the `README.txt` guides inside the `User\` subfolders, so don't keep notes of your own in those files.)

Individual component zips (plugin, assets, pause theme) are also on the Releases page if you need to update one piece at a time.

> **Update the plugin and the pause theme together.** The theme uses code in the plugin to step through a game's control sets, so a theme newer than the plugin fails to load and the pause screen doesn't show. A plugin newer than the theme still works, but shows only the first control set of a game that has them, with no way to step to the others.

## Configuration

All data lives under `…\LaunchBox\Data\Dynamic Controls\`, split into two layers:

- **`Defaults\`** - shipped files, replaced wholesale on every update.
- **`User\`** - your files, never touched by updates.

**Editing `Defaults\` is encouraged, with one proviso: contribute the change back.** If a button is mapped to the wrong slot, a platform is missing, or a game has no labels, fix it in `Defaults\` - the file you test is then byte-identical to the file you submit. Then [open a pull request](#contributing) with it. Once merged it ships in the next release, so the update that would have overwritten your edit now *delivers* it - to you and to everyone else - and you stop having to maintain it. An edit that only ever lives on your machine is one you lose on the next update. (If you do test from `User\`, delete that copy once your fix ships - otherwise it keeps shadowing the shipped file and later corrections never reach you.)

**Keep changes that are specific to your own setup in `User\`** - your emulator's button assignments, a personal label preference, a per-game remap nobody else wants. Place a copy of the shipped file at the same relative path under `User\` and it takes precedence automatically, permanently. Neither layer is quicker to work in - the only question is whether the change would help anyone but you. Three files are merged rather than replaced, because each one holds many independent settings:

- **`GlobalConfig.xml`** - rather than copying the whole file, include only the settings you want to change; the rest keep their defaults.
- **`Platforms\{Platform}\Labels.xml`** - your entries are merged over the shipped ones game by game, so labelling one game doesn't cost you the shipped labels for every other game on that platform.
- **`Platforms\{Platform}\Controllers.xml`** - your controllers are merged over the shipped ones by name, and your `<Game>` entries over the shipped ones by game, so redefining one controller keeps the platform's others. A controller you redefine is what the shipped variants inheriting from it inherit too.

### `GlobalConfig.xml`

Create `User\GlobalConfig.xml` to change global settings:

```xml
<Config>
    <DefaultTemplate>Xbox Series X</DefaultTemplate>
    <Debug>false</Debug>
    <EnableMame>true</EnableMame>
    <EnableRetroArch>true</EnableRetroArch>
</Config>
```

| Setting | Default | Meaning |
|---|---|---|
| `DefaultTemplate` | `Xbox Series X` | Controller artwork to draw - a folder name under `Templates\`. |
| `Debug` | `false` | `true` writes a verbose `Logs\debug.log` on every launch. |
| `EnableMame` | `true` | `true` reads your MAME `.cfg` files to pick up game-specific JOYCODE button assignments. |
| `EnableRetroArch` | `true` | `true` reads RetroArch config and remap files so the overlay reflects your game-specific button remaps and active controller type. |

## Input mappings

The plugin works in terms of **platform button names** - the names printed on the original hardware (`A`, `B`, `C` for Sega Genesis; `A`, `B`, `X`, `Y`, `L`, `R` for Super Nintendo; and so on). These are *not* the names of buttons on your Xbox or PlayStation controller.

`Defaults\Platforms\{Platform}\Controllers.xml` maps each platform button name to a generic input that the controller template knows about. For example, for Sega Genesis:

```xml
<!-- Defaults\Platforms\Sega Genesis\Controllers.xml (excerpt) -->
<Mapping name="A" input="ButtonX" />
<Mapping name="B" input="ButtonA" />
<Mapping name="C" input="ButtonB" />
```

Generic input names (`ButtonA`, `ButtonB`, `ButtonX`, `ButtonY`, `ButtonLeftShoulder`, `ButtonDpad`, `AxisLeftStick`, …) are the shared vocabulary that connects every part of the plugin. The full list is in [`docs/templates.md`](docs/templates.md#generic-input-names). Controllers.xml maps platform buttons *to* them; RetroArch and MAME integration resolves *to* them; and the controller template defines a slot *for* each one, with a corresponding button image and position. So the Genesis `B` button maps to `ButtonA`, which the template renders at the A-button position — but using the platform-specific `B.png` artwork from the `Sega Genesis` subfolder, so the player sees the original hardware button label rather than the Xbox one. If no platform-specific image exists, it falls back to the generic `ButtonA.png`. This file ships for ~50 platforms.

A control that works as a unit — a stick, a D-pad, a C-button cluster — also gets an `<Control>`, naming the buttons it is made of:

```xml
<!-- Defaults\Platforms\Nintendo 64\Controllers.xml (excerpt) -->
<Control name="C-Any" mappings="C-Up C-Down C-Left C-Right" />
<Mapping name="C-Up"    input="AxisRightStickUp" />
<Mapping name="C-Down"  input="AxisRightStickDown" />
<Mapping name="C-Left"  input="AxisRightStickLeft" />
<Mapping name="C-Right" input="AxisRightStickRight" />
```

`C-Any` reaches whatever those four reach, so a label written against it describes the cluster as a whole — "Camera" on the C-buttons rather than four copies of it. It is resolved *after* your emulator's own configuration is read, which is what keeps that label correct when the emulator has moved the individual directions somewhere else.

A platform with more than one controller variant lists each as its own `<Controller name="…">`, and names the one used when nothing selects another on the root element: `<Controllers default="6-Button">`. A name that matches no controller is logged and ignored; with no `default` at all, the first controller in the file is used. A variant that extends another says `inheritFrom="3-Button"` and lists only what differs: its own `<Mapping>`s replace the inherited ones of the same name, and `<Unmap name="…"/>` drops an inherited button or `<Control>` it doesn't have. `analogToDigital="left"` (or `"right"`) on a controller makes the d-pad's directions drive that stick too; it is inherited along `inheritFrom`, and `analogToDigital="none"` switches an inherited one off, as Saturn's 3D Control Pad does for its own stick.

The overlay can only be accurate if this mapping matches what your emulator is actually doing. The shipped files assume the emulator's default generic button assignments for each platform - if your emulator is configured differently, copy the controller you use from the relevant `Platforms\{Platform}\Controllers.xml` into `User\Platforms\{Platform}\Controllers.xml` and edit it to match your configuration. A controller you don't copy keeps its shipped definition. A variant that `inheritFrom`s another holds only what it adds, so copy the controllers it inherits from as well if those are what you need to change.

### Game-specific overrides

Some games remap buttons or use a different controller variant. The plugin resolves this from the following sources:

1. **XML** (highest priority) - add a `<Game>` entry to `User\Platforms\{Platform}\Controllers.xml` for any emulator not covered below, or to explicitly override automatic detection:

```xml
<!-- User\Platforms\Sega Genesis\Controllers.xml -->
<Controllers>
    <Game launchBoxId="1234" romName="Aladdin (USA)" inheritFrom="3-Button">
        <Mapping name="A" input="ButtonRightShoulder" />
        <Unmap name="C" />
    </Game>
</Controllers>
```

An entry is found by `launchBoxId` first, then by `romName` (the ROM file name without its extension, ignoring case); either attribute alone is enough, and yours are searched before any shipped one. An entry with a `launchBoxId` applies to every ROM LaunchBox files under that ID, whatever its name; give only `romName` to limit it to one ROM. `analogToDigital` on a `<Game>` works as on a controller: absent takes the controller's, and `"none"` switches the mirror off for that game. It is written like a `<Controller>`, and your file is merged over the shipped one, so the entry is all it needs to hold.

`<Mapping>` replaces whatever generic input that platform button had; `<Unmap>` removes a button the game doesn't use, putting nothing in its place; a `<Control>` declares a button standing for several, as on a controller, replacing the controller's of the same name. Buttons you don't mention keep their baseline assignment. Repeating `<Mapping>` with the same `name` and different `input` values drives several controller slots from one platform button. A button you remap is drawn like one an emulator has swapped: with the picture of the physical button the player presses.

A game with an entry is read from that entry alone: RetroArch's and MAME's configuration is not consulted for it, so the entry stands in for what they would have said. With `Debug` on, `Logs\debug.log` notes this each time such a game is loaded. Name the controller with `inheritFrom="..."`; an entry that doesn't is read against the platform's default controller, never the one RetroArch selected, since its button names may not exist on another pad.

On Arcade this also means the entry, and any label for that game, must use bare MAME port names (`P1_BUTTON1`, `COIN1`). The longer `TYPE:tag:mask` form of a port name (`COIN1:mainpcb:IN0:128`, or `OTHER:STROBE1:2` for an earlier copy of a repeated port) is read from the game's MAME cfg, which is not consulted once the game has an entry, so a label naming a port that way stops matching. The cfg is also what adds the ports Arcade's `Controllers.xml` doesn't declare (`START2`, `COIN2`, `SERVICE`, `P1_BUTTON9` and up, another player's ports), so for a game with an entry those exist only if the entry maps them itself.

2. **RetroArch** (`EnableRetroArch=true`) - reads your RetroArch `.cfg` and remap files automatically to detect the active controller type and any per-game button swaps.
3. **MAME** (`EnableMame=true`) - reads your MAME `.cfg` files to pick up per-game JOYCODE button assignments.

## Labels

Labels tell the plugin what each button does in a specific game. All labels for a platform live in a single file: `User\Platforms\{Platform}\Labels.xml`. Each game gets a `<Game>` element; a `<Defaults>` block sets labels that apply to every game on that platform and is merged in whenever a game's own labels don't define that button.

```xml
<!-- User\Platforms\Sega Genesis\Labels.xml -->
<Labels>
    <Defaults>
        <Input name="Start">Pause</Input>
    </Defaults>

    <Game launchBoxId="1234" romName="Sonic the Hedgehog (USA)">
        <Input name="A">Jump</Input>
        <Input name="B">Spin Dash</Input>
    </Game>
</Labels>
```

The `launchBoxId` attribute is the LaunchBox Games Database ID for the title and is the primary lookup key — using it means the entry is found regardless of your ROM's filename. The `romName` attribute is a fallback for games without a database ID: it's matched case-insensitively against your ROM's filename, and if that misses, both sides are retried with `(...)` and `[...]` groups stripped — so a `romName` of `Sonic the Hedgehog (USA, Europe)` still matches a ROM file named `Sonic the Hedgehog (World)`. Either attribute alone is enough, and your entries are searched before the shipped ones; yours replaces every shipped entry sharing its `launchBoxId` or `romName`. The `name` attribute is the button as printed on the original hardware — the same names used in Controllers.xml — and the element's text is what the button does. A label too long for one line can be split across several with `&#10;`, as in `<Input name="P1_JOYSTICK">Punch&#10;Block</Input>`; the lines are centred on where a one-line label would sit.

A space-separated `name` describes an action performed by pressing several buttons together, for example `<Input name="BUTTON1 BUTTON2">Power Move</Input>`. It labels whichever control your configuration binds to all of those buttons at once, and takes precedence over their individual labels there. If nothing on your controller fires them together, it simply doesn't appear.

A `name` that means a whole control — MAME's `JOYSTICK`, or a platform's `Dpad-Any` — follows your emulator's configuration onto every control it ends up driving, and stops labelling any control it has left. If a config binds the joystick directions to the D-pad and the analogue stick at once, a single `<Input name="JOYSTICK">Move</Input>` labels both, because both move you; if it binds them to the stick alone, the label moves to the stick and leaves the D-pad blank, because pressing the D-pad no longer does anything.

The two halves need different amounts of evidence. A control is only labelled once *all four* directions reach it — binding just up to the stick doesn't make the stick move you. A control stops being labelled only when *every* direction has left it, so a two-way joystick, which never drove more than left and right, keeps its label.

### Control sets

Some games change their controls with the vehicle, view or mode. A `<Game>` can hold a `<ControlSet>` for each, labelling every button as it works in that context:

```xml
<!-- User\Platforms\Super Nintendo Entertainment System\Labels.xml -->
<Game launchBoxId="2418" romName="Pilotwings">
    <Input name="Dpad-Left">Turn Left</Input>
    <Input name="Dpad-Right">Turn Right</Input>
    <ControlSet name="Rocket Belt">
        <Input name="Dpad-Left">Turn Left</Input>
        <Input name="Dpad-Right">Turn Right</Input>
        <Input name="A">Fast Jets Throttle</Input>
        <Input name="B">Slow Jets Throttle</Input>
    </ControlSet>
</Game>
```

The `<Input>`s directly under `<Game>` are the game's default: one picture of its controls, which for a game with sets is a summary of them all. The pause screen shows it only for a game without sets, so a game with sets can leave it out when it has no summary to give. A set takes nothing from the default, so a set repeats the labels it shares with it, but the platform's `<Defaults>` still apply beneath every set. A set needs a `name`, unique within the game. In `User\`, an entry replaces the shipped one whole, its sets included, so copy every set you want to keep: one you leave out is removed.

A game with sets shows its sets and not its default. A game launch starts on the first set, and the pause screen opens on whichever one you last left it on. Step to the next set with Right, Page Down, the D-pad's Right or the right bumper, and back with Left, Page Up, the D-pad's Left or the left bumper; it wraps round at either end, and the bottom-left corner shows which set is on screen and its name ("3 / 5 Rocket Belt"). The plugin reads the keyboard and any Xbox (XInput) controller itself while the pause screen is up, since Big Box passes the theme no input: a PlayStation or other DirectInput pad isn't read unless something like Steam Input presents it as an Xbox one. A game with one set shows its name alone, with nothing to step to, and a game without sets shows nothing there; neither reads any input.

### MAME controls.xml support

The plugin automatically reads a `controls.xml` database to display what each button does in each game. `controls.xml` is not distributed with the plugin: download the BYOAC MAME controls database and place it at `Data\Dynamic Controls\controls.xml`.

## Platform button images

Templates support platform-specific hardware button art: when a platform subfolder exists inside the template folder, the overlay substitutes those images for the generic ones automatically. The shipped `Xbox Series X` template covers over 40 platforms. See [`docs/templates.md`](docs/templates.md) for the image resolution rules and how to add images for additional platforms or controller variants.

## Troubleshooting

- **No overlay appears.** Confirm `Data\Dynamic Controls\` exists at the right path (not under `Plugins\`), that `DefaultTemplate` names a real folder under `Templates\`, and that the pause screen is enabled in LaunchBox.
- **Plugin doesn't load.** Both `DynamicControls.LaunchBox.dll` and `DynamicControls.Core.dll` must be present in `Plugins\DynamicControls.LaunchBox\`.
- **Windows or antivirus flags the download.** Right-click the zip → **Properties** → tick **Unblock** → **OK**, then re-extract.
- **Dig deeper.** Create `User\GlobalConfig.xml` with `<Config><Debug>true</Debug></Config>` and check `Logs\debug.log` after the next launch.

## Known limitations

- **Per-game input mappings match on LaunchBox ID or exact ROM filename.** A `<Game>` entry in `Controllers.xml` with no `launchBoxId` is matched against the ROM filename without its extension (ignoring case only), so regional variants require their own entry. So does a clone: unlike its labels, it doesn't inherit its parent's entry, so a clone you reconfigure in RetroArch or MAME keeps that configuration even when its parent has one. The clone still inherits its parent's labels, so a label for a button only the parent's entry supplies (a port Arcade's `Controllers.xml` doesn't declare, or a button of a controller the entry selects) may not be shown for the clone until it has an entry of its own.
- **DirectInput users in RetroArch do not get button swap detection.** XInput controllers get full game-level swap detection; DirectInput controllers get controller variant and remap file support but no swap detection through cfg files.
- **DirectInput users in MAME do get button swap detection.** However, it is not reliable since DirectInput devices do not adhere to a standard layout.
- **RetroArch button swap detection covers game-level remaps only.** Swaps configured in global, core, or core-remap files are not applied — only game-level remap files are checked. If you configure button swaps at those levels the overlay may not reflect them.
- **RetroArch's "Analog to Digital Type" setting isn't read, and neither are stick axes rebound in a cfg.** On a platform whose `Controllers.xml` mirrors the d-pad onto a stick (`analogToDigital`), the overlay assumes RetroArch reads that stick as the d-pad, as it does by default for the left stick, and ignores a remap of it, as RetroArch does. If you change the setting, the overlay still shows the stick as the d-pad. A cfg that binds a stick direction to another axis (`input_player1_l_x_plus_axis`) isn't read; a remap file's stick entries are.
- **RetroArch controller variant detection requires a core definition file.** The plugin can only detect the active controller variant for RetroArch cores that have a shipped `Emulators/RetroArch/{CoreDisplayName}.xml`. Six ship today - Genesis Plus GX, Beetle PSX, Beetle Saturn, Flycast, PCSX-ReARMed and Atari800 - so controller variant detection is a no-op for any other core unless you add one.

## Contributing

The data files that ship with the plugin - button mappings, labels, templates, and emulator definitions - are the most impactful area for contributions. No C# knowledge required for any of these.

- **Game labels** (`Defaults\Platforms\{Platform}\Labels.xml`) - what each button does in specific games, keyed by platform button name. Add a `<Game>` entry for any game that doesn't have one. Include the LaunchBox Games Database ID as the `launchBoxId` attribute so the entry is found regardless of ROM filename.
- **Default input mappings** (`Defaults\Platforms\{Platform}\Controllers.xml`) - how platform buttons map to generic controller slots. Covers ~50 platforms; corrections and new platforms welcome. When adding a new platform, follow the conventions used in the existing files.
- **Platform button images** - PNGs under `Templates\Xbox Series X\{Platform}\`. Styled images for any platform not yet covered in the template, or additional controller variants for existing ones. Images must be styled consistently with the existing platform images.
- **RetroArch device-type IDs** (`Defaults\Emulators\RetroArch\{CoreDisplayName}.xml`) - maps RetroArch's `input_libretro_device` IDs to controller variant names, so the plugin can detect which variant is active. Six cores ship today; every additional core helps.

Open a pull request or issue at [github.com/tmstedman/launchbox-dynamic-controls](https://github.com/tmstedman/launchbox-dynamic-controls).

## Development

Built in two layers: `src/Core` (`net6.0`, platform-neutral logic) and `src/LaunchBox` (`net6.0-windows`, the LaunchBox/WPF host). Tests run with `dotnet test`. See [`docs/architecture.md`](docs/architecture.md) for architecture, [`docs/conventions.md`](docs/conventions.md) for conventions, and [`.github/workflows/ci.yml`](.github/workflows/ci.yml) for the CI build.

## Acknowledgements

The Dynamic Controls pause theme is based on [Pause Shift](https://forums.launchbox-app.com/files/file/3229-pauseshift/) by Faeran.

## License

Licensed under the [MIT License](LICENSE).
