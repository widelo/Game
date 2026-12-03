# Third-party assets and licences

This file inventories every third-party asset in the Unity project under `Assets/`, with its source and licence as far as the files on disk prove. No asset may ship in a paid build until its row has a licence that allows commercial standalone use and a receipt or public licence link.

Sizes are `du -sh` of the folder as of 2026-11-23. Paths are relative to `Assets/`. `UNKNOWN` means no file on disk states it; a guess appears only in Notes and is marked "likely". None of the packs below contains a licence file, readme, PDF or URL shortcut; the only evidence for most rows is the folder name and the file names.

| Folder | Size | What it is | Source | Licence | Evidence | Receipt | Status |
|---|---|---|---|---|---|---|---|
| `Audio/Resources/Footsteps/` | 184K (all of `Audio/`) | Eight mono footstep WAVs (`Hard/step_00..07.wav`), processed from the source pack | Kenney, "50 RPG sound effects", OpenGameArt page and zip URL recorded in the file | CC0 1.0 Universal | `Audio/Resources/Footsteps/SOURCES.txt` (quotes the zip's `license.txt`, gives the zip sha256, retrieval date 2026-11-23) | Not needed | Cleared |
| `Art/Resources/Jumpscare/jumpscare.png`, `Art/Icon/icon.png` | 3.6M (all of `Art/`) | Jumpscare image rendered by `Assets/Editor/JumpscareArt.cs` from the stalker monster model; the app icon is a 512 px crop of it | Derived from `Models/WatcherV2.obj` (first choice) or `Models/basicmonster.obj` | UNKNOWN: follows the licence of the model it was rendered from | `Assets/Editor/JumpscareArt.cs` (lines 1, 37) and `Assets/Editor/SceneBootstrap.cs` (lines 85-89) | Needs whatever the model row needs | Unknown |
| `CobleGames/` | 161M | "hospital bed" prefab, FBX mesh, material and three TGA textures (`bed lp_Bed_*`) | UNKNOWN. Publisher name appears only as the folder name "CobleGames" | UNKNOWN | File names only; no licence, readme or URL on disk. Referenced in `docs/EXTENDING.md` line 95 | Asset Store invoice or download page from whoever imported it, or the publisher's licence page | Unknown |
| `GeniusCrate_Games/` | 7.1M | "Chair_sofa_set(interior)": chair prefab, FBX, material, five PNG maps | UNKNOWN. Publisher name appears only as the folder name "GeniusCrate_Games" | UNKNOWN | File names only. Referenced in `docs/EXTENDING.md` line 109 | Asset Store invoice or download page, or the publisher's licence page | Unknown |
| `Nollie Inward Game Assets/` | 45M | "Padlock": LOD0-3 and collider FBX, material, four TGA textures, prefab | UNKNOWN. Publisher name appears only as the folder name | UNKNOWN | File names only; no licence on disk. Not mentioned in repo docs | Asset Store invoice or download page, or the publisher's licence page | Unknown |
| `PolyKebap/` | 73K | "LED Light Essentials Pack": LED base FBX, three materials, `LED_Light_3` prefab | UNKNOWN. Publisher name appears only as the folder name "PolyKebap" | UNKNOWN | File names only. Referenced in `docs/EXTENDING.md` line 115 | Asset Store invoice or download page, or the publisher's licence page | Unknown |
| `Qookie Games/` | 32K | "Balloons Free": one PNG texture (`balloon_1.png`) and a material | UNKNOWN. Publisher name appears only as the folder name | UNKNOWN. The word "Free" in the folder name is not a licence statement | File names only | Download page showing the licence terms, or Asset Store receipt | Unknown |
| `TextureHaven/` | 66M | `floor_4k/`: 4K PBR maps (AO, displacement, normal, spec/smoothness) and a material for `floor_tiles_06` | UNKNOWN. Folder and file names suggest Poly Haven (formerly Texture Haven), but nothing on disk says so or names a page | UNKNOWN. Not recorded as CC0 anywhere | File names only. The task rule applies: CC0 only if a file or folder says so, and none does | The asset's Poly Haven page showing CC0 (note the slug `floor_tiles_06`), saved as a file or URL next to the folder | Unknown |
| `Starter Assets/` | 106K | Unity first- and third-person controller scripts, input glue, mobile input, URP wizard (10 C# files; no art in this folder) | UNKNOWN on disk. Namespace `StarterAssets` in `Runtime/FirstPersonController/Scripts/FirstPersonController.cs`; files carry no header or licence | UNKNOWN | The `.cs` files only; no licence file | Unity Asset Store or Unity package page showing the terms of "Starter Assets" | Unknown |
| `TutorialInfo/` (with `Readme.asset`, `InputSystem_Actions.inputactions`) | 76K | Unity project-template welcome readme window and its icons and stylesheets; the template's default input actions | The Unity project template (`Readme.asset` title is "URP Empty Template") | UNKNOWN on disk | `Readme.asset` title field; `TutorialInfo/` scripts. No licence file | The template's licence page, or delete `TutorialInfo/` and `Readme.asset` before release | Unknown |
| `Models/WatcherV2.obj`, `Models/basicmonster.obj`, `Models/Creeper.obj` (and empty `Models/Monster`) | 664K | Stalker and placeholder monster meshes; `WatcherV2.obj` is the first-choice enemy model | UNKNOWN. Each file's header says it was exported from Blender 5.2.2 LTS, which does not identify the author | UNKNOWN | OBJ headers; `Assets/Editor/SceneBootstrap.cs` lines 85-89. `README.md` line 160 calls the monster model a placeholder | Statement from the teammate who made or downloaded each model, with the source link if downloaded | Unknown |
| `Models/SciFiGunLight.FBX` | 72K | Sci-fi gun mesh | UNKNOWN. The FBX embeds the original path `...\SpaceMarine\SpaceMarineAsset\Assets\LowPolySciFiSoldier\Model\GunTwo.FBX`, which shows it came from a third-party "LowPolySciFiSoldier" pack | UNKNOWN | Embedded path string inside the FBX | Name of the pack and its store page or licence, and the receipt | Unknown |
| `Prefabs/Elevator.blend` | 332K (all of `Prefabs/`) | Blender source file for an elevator | UNKNOWN | UNKNOWN | The file only; nothing inside the folder records origin | Statement from the teammate who made or downloaded it | Unknown |
| `SpawnRoom.unitypackage` | 67M | Exported Unity package. Its path list contains the Coble bed, GeniusCrate chair, PolyKebap LED light, Qookie balloon, Starter Assets, TutorialInfo, `Materials/Hospital Floor`, `White`, `Window` and `Prefabs/Floor` | Same sources as the rows above | Same as the rows above | `SpawnRoom.unitypackage` path list (read-only extraction of the pathname entries) | Covered by the receipts for those rows | Unknown |

Notes

- The publisher names (CobleGames, GeniusCrate_Games, Nollie Inward, PolyKebap, Qookie Games) are likely Asset Store or similar marketplace publishers, but this is a guess from the folder names. Marketplace terms differ, and some free packs forbid redistribution of the source files. The built game is not the same as redistributing the raw asset files, but the terms must be read.
- `Models/*.obj` are likely team-made (Blender exports with a generic `Cube` object), but nothing on disk proves it.
- Reviewed with no third-party content evident, so not given rows: `RoomFolder/` (two prefabs and three materials), `Materials/` (one screenshot PNG dated 2026-10-22), `StalkerAI/` (one `.asset` settings file). Our own code folders are out of scope. If any of these turn out to use an external texture, add a row.
- `SpawnRoom.unitypackage` is a 67M duplicate of assets already in the project; consider keeping it out of the repository and the build.

## Unity packages

Source: `Packages/manifest.json`. Every dependency is a `com.unity.*` package from the Unity registry, so they fall under the Unity Companion License / Unity terms. There are no scoped registries, git URLs or local-path packages in the manifest, so there is no non-Unity package to list separately. This was read from the manifest only; the per-package `LICENSE.md` files were not checked.

| Package group | Entries | Version(s) |
|---|---|---|
| Feature packages | `ai.navigation`, `cinemachine`, `collab-proxy`, `ide.rider`, `ide.visualstudio`, `inputsystem`, `render-pipelines.universal`, `test-framework`, `timeline`, `ugui`, `visualscripting` | 2.0.14, 3.1.4, 2.13.6, 3.0.38, 2.0.26, 1.20.0, 17.6.0, 1.8.0, 6.6.0, 2.6.0, 1.9.12 |
| Built-in engine modules | 36 entries named `com.unity.modules.*` | 1.0.0 |
| Non-Unity packages | none | none |

Status: Cleared in principle under Unity's terms, subject to the project's Unity edition and licence terms being in order at release time (confirm the Unity licence tier or plan used to build the game).

## To do before a paid release

- [ ] `Art/Resources/Jumpscare/jumpscare.png`: resolve the licence of the monster model it was rendered from, then re-render from a cleared model if needed.
- [ ] `CobleGames/`: obtain the Asset Store invoice or download page and the licence text; confirm commercial standalone use is allowed.
- [ ] `GeniusCrate_Games/`: obtain the invoice or download page and the licence text; confirm commercial standalone use is allowed.
- [ ] `Nollie Inward Game Assets/`: find the source (not named anywhere on disk), the invoice or download page and the licence text.
- [ ] `PolyKebap/`: obtain the invoice or download page and the licence text.
- [ ] `Qookie Games/`: obtain the download page and licence text; confirm "Free" covers commercial use.
- [ ] `TextureHaven/`: save the Poly Haven page for `floor_tiles_06` showing CC0 (or the real source and licence if it is not Poly Haven), and record it in a `SOURCES.txt` beside the folder.
- [ ] `Starter Assets/`: confirm the source page and licence of the "Starter Assets" package, or replace the controller with our own.
- [ ] `TutorialInfo/`, `Readme.asset`, `InputSystem_Actions.inputactions`: confirm the Unity template terms, or delete the tutorial files and keep only what the game uses.
- [ ] `Models/WatcherV2.obj`, `basicmonster.obj`, `Creeper.obj`: each author states who made it (or the download link and licence).
- [ ] `Models/SciFiGunLight.FBX`: identify the "LowPolySciFiSoldier" pack it came from, and get its licence and receipt, or replace it.
- [ ] `Prefabs/Elevator.blend`: record who made it or where it came from.
- [ ] `SpawnRoom.unitypackage`: clear the rows above, then remove the duplicate from the repository.
- [ ] Unity packages: confirm the Unity licence tier used for the release build.
