# sbox-blam-mount

Mount the classic Halo games directly inside [s&box](https://sbox.game) from your Steam copy of **Halo: The Master Chief Collection**. Maps, models, shaders, effects, sounds, and weapons are read straight from MCC's `.map` files at runtime with no pre-extraction or redistributed assets.

## Progress

**Halo: Combat Evolved**, **Halo 2 (classic)**, **Halo 3**, **Halo 3: ODST** and **Halo: Reach** all mount as separate entries (`haloce`, `halo2`, `halo3`, `halo3odst`, `haloreach`) in s&box's mount list, with MCC's own map names and pictures in the map pickers. Only the Steam version of MCC is supported.

| Game | Mount | Status | Maps | Shaders | Models | Effects | Audio | Weapons | Vehicles | NPCs |
|---|---|:---:|:---:|:---:|:---:|:---:|:---:|:---:|:---:|:---:|
| **Halo: Combat Evolved** | `haloce` | ![In Progress](https://img.shields.io/badge/In%20Progress-d29922?style=flat-square) | ✅ | ✅ | ✅ | ✅ | ✅ | ✅ *(10)* | ✅ *(6)* | ⬜ |
| **Halo 2** *(Classic)* | `halo2` | ![In Progress](https://img.shields.io/badge/In%20Progress-d29922?style=flat-square) | ✅ | ✅ | ✅ | ✅ | ✅ | 🚧 *(WIP)* | 🚧 *(WIP)* | ⬜ |
| **Halo 3** | `halo3` | ![In Progress](https://img.shields.io/badge/In%20Progress-d29922?style=flat-square) | ✅ | ✅ | ✅ | ✅ | ✅ | 🚧 *(27 WIP)* | 🚧 *(WIP)* | ⬜ |
| **Halo 3: ODST** | `halo3odst` | ![In Progress](https://img.shields.io/badge/In%20Progress-d29922?style=flat-square) | 🚧 *(WIP)* | 🚧 *(WIP)* | 🚧 *(WIP)* | 🚧 *(WIP)* | 🚧 *(WIP)* | 🚧 *(WIP)* | 🚧 *(WIP)* | ⬜ |
| **Halo: Reach** | `haloreach` | ![In Progress](https://img.shields.io/badge/In%20Progress-d29922?style=flat-square) | 🚧 *(WIP)* | ⬜ | 🚧 *(WIP)* | ⬜ | 🚧 *(WIP)* | 🚧 *(WIP)* | 🚧 *(WIP)* | ⬜ |
| **Halo 4** | — | ![Planned](https://img.shields.io/badge/Planned-6e7681?style=flat-square) | ⬜ | ⬜ | ⬜ | ⬜ | ⬜ | ⬜ | ⬜ | ⬜ |
| **Halo 2: Anniversary** | — | ![Planned](https://img.shields.io/badge/Planned-6e7681?style=flat-square) | ⬜ | ⬜ | ⬜ | ⬜ | ⬜ | ⬜ | ⬜ | ⬜ |
| **Destiny 2** | — | ![Planned](https://img.shields.io/badge/Planned-6e7681?style=flat-square) | ⬜ | ⬜ | ⬜ | ⬜ | ⬜ | ⬜ | ⬜ | ⬜ |
| **Marathon** | — | ![Planned](https://img.shields.io/badge/Planned-6e7681?style=flat-square) | ⬜ | ⬜ | ⬜ | ⬜ | ⬜ | ⬜ | ⬜ | ⬜ |

<sub>✅ Supported &nbsp;·&nbsp; 🚧 Work in progress &nbsp;·&nbsp; ⬜ Not started yet</sub>

<details>
<summary><strong>Detailed per-game breakdown</strong></summary>

- **Halo: Combat Evolved (`mount://haloce/`)**
  - **Maps**: all 29 maps with collision, spawn points, fog, weather, decals, grass, sky, and object shadows.
  - **Shaders**: environment, model, glass, water, transparent, plasma, meters, active camouflage, and MCC weapon skins.
  - **Models & Objects**: skinned models, animations, LODs, ragdolls, first-person view models, scenery, vehicles, weapons, machines, bipeds, lights, lightning, and flags.
  - **Effects & Audio**: particles, particle systems, contrails, decals, lens flares, light volumes, all sound tags, and level ambience.
  - **Sandbox Weapons**: 10 multiplayer weapons in the spawn menu with Halo combat rules, first-person animations, and HUD.
  - **Sandbox vehicles** are available under Entities. Drive the Warthog, Rocket Warthog, Scorpion or Ghost, fly the Banshee, or operate the Shade Turret.

- **Halo 2 (`mount://halo2/`)**
  - **Maps**: all campaign and multiplayer maps with collision, spawn points, atmospheric/planar/patchy fog, weather, water, decals, decorators, and sky.
  - **Shaders**: all 95 opaque templates, transparent, plasma, water, overlays/emblems, shields, active camouflage, and bloom.
  - **Models & Objects**: skinned models, animations, ragdolls, first-person view models (including dual wield), first-person bodies, scenery, vehicles, weapons, machines, bipeds, crates with physics, multiplayer items, and lights.
  - **Effects & Audio**: particles, contrails, lens flares, light volumes, sun glare, all sound tags, looping sounds, and level ambience.
  - **Sandbox Weapons**: work in progress (early multiplayer weapon prefabs; not fully working yet).
  - **Sandbox vehicles** are a work in progress. Entities includes both Warthogs, the Ghost, Spectre, Scorpion, Wraith, Banshee and both AP turrets.

- **Halo 3 (`mount://halo3/`)**
  - **Maps**: all campaign and multiplayer maps with collision, spawn points, atmospheric/patchy fog, weather, water, decals, decorators, and sky.
  - **Shaders**: render methods (shader, terrain, foliage, decal, halogram, custom, water) with baked SH lightmaps, object shadows, auto exposure, tone curve, bloom, per-object motion blur, and screen effects. s&box's own point and spot lights light Halo 3 materials, and s&box objects placed in a level pick up its baked lighting through a light probe volume.
  - **Models & Objects**: skinned models, animations, variants, attachments, change colours, scenery, vehicles, weapons, equipment, machines, bipeds, crates, and multiplayer items.
  - **Effects & Audio**: particles, particle systems, distortion, lens flares, light volumes, effect lights, all sound tags, looping sounds, and level ambience.
  - **Level scripts**: multiplayer maps run their own HaloScript, translated to C# and compiled at map load, on a clock shared by every machine in a networked session (campaign scripts are not supported yet).
  - **Sandbox weapons** include 27 equippable multiplayer weapons. The mount reads Halo 3's magazines, charging, heat, projectiles, damage effects, reticles, and animation timings from the installed maps. The Missile Pod, Flamethrower, Machine Gun Turret and Plasma Cannon use a third-person camera. The other 23 have first-person views. Enable `halo_map_items 1` for pickups at supported map placements.
  - **Sandbox vehicles** are a work in progress. Spawn 14 vehicles and turrets under Entities, including the Mongoose, Chopper, Hornet and Elephant. Enable `halo_map_items 1` to drive supported vehicles where the map places them.
  - **Dual wielding** works with the Magnum, Plasma Pistol, Mauler, SMG, Spiker and both Plasma Rifles. With two compatible weapons in your inventory, press mouse 4 to equip or put away the second one. Secondary attack fires the left weapon. Reload works on both hands. Melee and grenade throws put the second weapon away.
  - **Grenades** use the existing `halo_grenades 1` setting. Press G to cycle available types and middle mouse to throw. Frag, Plasma, Spike and Firebomb pickups appear under Items. You start with two frags.
  - **Tag data**: weapons, projectiles, damage effects, equipment, bipeds, and weapon/unit HUDs (chud) as JSON (`game.json`, `hud.json`, `tags/<tag path>.<class>.json`) in the same shape as the other games' documents.

- **Halo 3: ODST (`mount://halo3odst/`)** runs on the Halo 3 pipeline with ODST's own tag layouts. Work in progress.
  - **Maps**: the 11 campaign levels (Mombasa Streets hub, the scene and linear levels, and both cinematics) with MCC's names and pictures. Firefight is zone sets inside these levels.
  - **Sandbox weapons** come from Mombasa Streets (`h100`): the M7S SMG and M6C/SOCOM plus the Halo 3 weapons ODST's levels place, with the multiplayer ODST's first-person arms. Vehicles, grenades, Halo 3's equipment and the campaign health pack are in the spawn menu too.

- **Halo: Reach (`mount://haloreach/`)** runs on the same Gen3 pipeline. Early work in progress: Reach's models, textures, animations and sounds load; its scenarios, level geometry, objects, effects and shaders come as their readers land, and until then maps open empty and models are flat grey.
  - **Maps**: the 20 multiplayer maps (Noble, Defiant and Anniversary packs and Forge World included), the 10 firefight maps and the 12 campaign missions, with MCC's names and pictures. `forge_halo - *.map` copies in the maps folder are never read.
  - **Sandbox weapons** will come from Forge World (`forge_halo`), which holds every multiplayer weapon, vehicle, grenade and armor ability, with matg's Spartan and its first-person arms.

</details>

## What the mounts provide

- **Maps** (`maps/<map>.scene`): full level geometry, collision, lighting, sky, water, fog, weather, placed objects, and spawn points.
- **Models** (`<tag path>.vmdl`): skinned meshes, variants/body groups, animations, ragdolls/physics models, and first-person weapon view models.
- **Textures & Fonts** (`<tag path>.vtex`): 2D, cubemap, 3D, array, and sprite textures, plus game fonts.
- **Sounds** (`<tag path>.sound`): randomized sound events and looping ambience decoded directly from MCC's audio banks.
- **Effects & Prefabs** (`<tag path>.prefab`): standalone effects, object attachments, and projectiles simulated by the mount's runtime.
- **Sandbox weapons** (`entities/weapons/<name>.prefab`) appear in the spawn menu under each game. Halo 2 and Halo 3 weapons are works in progress. Primary attack fires, secondary attack cycles available zoom levels, reload refills the magazine, and mouse 5 performs a melee attack.
- **Tag data as JSON** (`game.json`, `hud.json`, `maps/<map>.json`, `tags/...`, `anims/...`): structured gameplay, HUD, scenario, and animation data for game code.

## Building & running

### Requirements

- [.NET 11 SDK](https://dotnet.microsoft.com/download/dotnet/11.0)
- **s&box** installed via Steam, on the **staging** branch (Steam → s&box → Properties → Betas). The mount follows staging's Borealis renderer and .NET 11 runtime, so it doesn't build or load on the default branch until that branch gets them.
- **Halo: The Master Chief Collection** installed via Steam (with the games you want to mount installed)

### Build and deploy

Close s&box and its editor, which lock the mount's DLL, then run `build.bat`. It finds s&box through Steam, builds the mount and copies it to `<sbox>\mounts\blam\`. If s&box isn't found, pass its folder:

```sh
build.bat "D:\path\to\sbox"
```

Or build with `dotnet`:

```sh
dotnet build src/Sandbox.Mounting.Blam -c Release -p:DeployToSbox=true -p:SboxDir="D:\path\to\sbox"
```

Start s&box and enable Halo: Combat Evolved, Halo 2, Halo 3, Halo 3: ODST or Halo: Reach in the mount list. The build cooks the mount's shaders into `.shader_c` files with s&box's `ShaderCompiler`, which s&box loads as they are; cooked shaders are tied to the s&box version, so run `build.bat` again after every s&box update.

A Debug build (without `-c Release`) adds developer console variables: `halo_perf`, `halo3_postfx_debug`, `halo3_shadow_debug`, `halo3_particles_by_system`, `halo3_particles_single_pass` and `halo_hold`.

### Tests

`tools/Blam.Tests` compiles the engine-free `Blam/` sources with no s&box reference, so a `Blam/` file that reaches for s&box breaks its build.

- **Tier 1** needs nothing installed and runs in seconds: HaloScript translation and compilation, the audio decoders and FSB5 banks, on synthetic inputs.

  ```sh
  dotnet test tools/Blam.Tests -m:1 --disable-build-servers -p:UseSharedCompilation=false
  ```

- **Tier 2** reads every map of the installed Halo CE, Halo 2 and Halo 3 and compares hashes of what the readers decode with `tools/Blam.Tests/Golden/mcc.txt`. It's heavy, so it skips unless `BLAM_MCC_TESTS=1`; it runs one map at a time on two threads. `BLAM_MAPS=a10,ascension` limits it to some maps, `BLAM_REGENERATE_GOLDEN=1` rewrites their golden lines.

  ```sh
  BLAM_MCC_TESTS=1 dotnet test tools/Blam.Tests --filter Category=Mcc
  ```

### Settings

Saved console variables: `halo_decals` (bullet holes and scorch marks), `halo_camera_shake`, `halo_scope_blur` (scope blur radius scale, 0 turns it off), and `halo_crosshair_scale`. Halo 3's motion blur follows s&box's own motion blur setting.

## Repository layout

- `src/Sandbox.Mounting.Blam/Blam/` — standalone Blam format readers (`Halo1/`, `Halo2/`, `Gen3/` (Halo 3, ODST and Reach), `Audio/` decoders, `Unreal/` pak reader for MCC weapon skins, `HaloScript/` translator and script runtime, `Visibility/` builder of the levels' network visibility maps) with no s&box dependency.
- `src/Sandbox.Mounting.Blam/Halo1/`, `Halo2/`, `Gen3/` — the s&box mounts that convert tags into scenes, models, materials, textures, effects, and sounds.
- `src/Sandbox.Mounting.Blam/*.cs` — shared mount code: MCC install and map discovery, Borealis helpers, per-material parameter textures, ordered stage draws, and the levels' generated network visibility.
- `src/Sandbox.Mounting.Blam/Gameplay/` — Sandbox weapons, combat simulation, HUD, and player pose components for Halo CE, Halo 2 and Halo 3.
- `src/Sandbox.Mounting.Blam/Assets/shaders/` — custom shaders for Halo CE, Halo 2, and Halo 3 rendering.
- `tools/Blam.Tests/` — headless xUnit tests of `Blam/`: synthetic tier 1, opt-in tier 2 against the installed MCC.
- `tools/GameplayCodeGen/` — build-time wrapper around s&box's code generator so `[Sync]` and `[Rpc]` work in `Gameplay/`.
- `tools/write-shader-variants.ps1` — writes the shader variants (a shader with a define of its own) during the build, which then cooks every shader into a `.shader_c` in the s&box install.

## Credits

This project builds on years of Halo modding community research and documentation.

## License

MIT — see [LICENSE](LICENSE). Halo and Halo: The Master Chief Collection are trademarks of Microsoft Corporation. This project is not affiliated with or endorsed by Microsoft, Halo Studios, or Facepunch Studios.
