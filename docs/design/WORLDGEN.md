# World generation (GEN) - research and roadmap placement

December 5, 2026. Status: research and proposal. Nothing here is built or
tested in game. Owner direction: lan-mail REF
20261205-1914-industrial-frontier-phase-6-done-pr-51-r, messages 0010 ("put it
further down the road map, your call for where") and 0012 (skyboxes, travel
between systems, realistic star types, multi-star systems).

The owner's idea: generate planets and star systems offline, once, with slow
high-quality methods, and ship the same curated set to every player. This
document checks that idea against what SE2 can load today, what the data
weighs, how it fits DESIGN.md, and where it belongs on the roadmap.

Evidence labels used below: **local** means measured from the installed game
(Steam build 26536832, game 4.0.0.3169) by reading file names, sizes, image
headers, definition field names and the public XML documentation that ships
next to the assemblies. No game file was copied into this repository, nothing
was decompiled, and the game was not launched. **public** means a cited web
source. **inferred** means a reasoned guess that a spike must confirm.

## 1. Summary

- SE2's planets are data, not code. Each planet is a set of cube-map rasters
  (height, biome, material) plus JSON definitions that reference each other
  by GUID. The format is the SE1 idea, scaled up: 8192 x 8192 faces for main
  planets and 4096 x 4096 for moons (local).
- **Planet modding is not available yet.** Keen says planet modding is "not
  fully supported at this stage" and will come in future updates, with no date
  (public). The content Mod SDK covers sky environments, blocks, characters,
  tools, voxel materials, particles and audio, not planets. Keen's plugin
  toolkit only *reads* planets at runtime. The retail install does ship the
  pipeline that compiles planet rasters (local), so the format is real and
  worth targeting, but there is no supported way to add a planet today. GEN
  therefore starts with spikes and offline tooling, and waits on Keen for
  shipping.
- A vanilla main planet is about 2.3 to 2.5 GB of maps; a moon is about 1.0 to
  1.2 GB (local). Planet data is roughly 20 GB of the 55 GB install. A
  generated system will be gigabytes. It cannot ride in the plugin zip.
- Recommended distribution: once Keen enables planet modding, the planets
  ship as a **content mod** on Steam Workshop and mod.io, which the EULA names
  for user content. The plugin ships as today, on GitHub; the EULA forbids
  plugins on Workshop and mod.io. A small **system manifest** (JSON, no
  rasters) ties the two together and is versioned with the ledger. Shipping
  planet data beside the plugin (our own files, loaded at runtime) is a
  fallback only if a spike shows it works and Keen's planet modding stays
  out of reach.
- Recommended pipeline: a hybrid. Authored system specs, classic noise and
  erosion as the base, optional ML refinement only with models whose weights
  and training data allow it, then hand curation. Treat the generated rasters
  as the source of truth (hashed, stored outside git), not the seed.
- Never edit a shipped planet in place. Keen keeps every planet version side by
  side (VS1_5 through VS4_0 folders, local), so old saves keep working. We do
  the same: new body versions get new GUIDs, old ones stay in the pack.
- Placement: a parallel content track, `GEN`. Cheap spikes may run any time
  after R01. The first generated body (one moon in the existing system) ships
  alongside R10 Expansion, if Keen's planet modding exists by then. The first
  new system, with its skybox and the
  inter-system travel model, ships with R13 Discovery. R14 integrates both.
- SE2 appears to model one sun and one global skybox (local, from public type
  metadata). Skyboxes are already moddable through the content SDK (public).
  Multi-star systems are therefore mostly cosmetic, plus simulated generator
  inputs, at first. Inter-system travel should start abstract: a
  system you are not in is an off-map region in the ledger.

## 2. Findings

### 2.1 How SE2 stores planets (local)

The vanilla content project lives in `GameData/Vanilla`. Its project file
declares a project GUID, dependencies, definition sets and fields for a mod ID
and a publishing service. Mod projects appear to use the same project format.

Planet content is split in two places:

- `Content/Procedural/<version>/Planets/<Name>/` holds the generator data:
  - `Maps/Heightmaps`: six cube faces (up, down, front, back, left, right) as
    16-bit greyscale PNG, plus one compiled cube-map asset (`.scm`). The `.scm`
    is what the engine streams in tiles; the PNGs are the authoring source.
  - `Maps/Biomes`: six 8-bit greyscale faces plus a compiled cube map. Each
    grey value is a biome key.
  - `Maps/Materialmaps`: six 8-bit greyscale faces (some planets add 2K
    variants) plus a compiled cube map. Each grey value is a material key.
  - `Maps/Overlay`: large DDS textures for the colour and normal/AO look of the
    planet seen from orbit.
  - `Voxels`, `Biomes`, `Flora`, `Encounters`, `Data`: JSON definitions.
- `Content/Environment/Planets/<Name>/` holds the look: atmosphere, clouds,
  detail brushes, rocks, flora models and their textures.

Definitions are JSON documents with a type tag and a GUID. Types that matter
for generation, described in our own words:

| Definition | What it carries |
| --- | --- |
| Planet generator | Name, the height cube map, the six face maps, a hill range as a fraction of the radius, a default voxel material, a detail cube map |
| Material map | One grey key and the rules that place voxel materials for it |
| Biome and biome map | Surface and underground biomes keyed by the biome map |
| Procedural ore spawn data | Ore material, probability, deposit size range, depth range in the biome, min and max deposit counts |
| Planet configurator | A radius and a seed, set where the planet is spawned |
| Composite planet shape | Stamped voxel shapes (overhangs, caves) placed on the surface |
| Planet version | Behaviour flags tied to one generator version |
| Prefab, composite and binding | The server and client entity templates that make the planet an object in the world |

Two facts drive the design:

1. **Ore is procedural on top of the maps.** Ore placement is rule-based from
   material and biome keys plus spawn data, not painted voxel by voxel. Our
   generator can still control *where* ore is likely by painting the keys, and
   the plugin's region registry can name specific deposits.
2. **Planet versions are immutable.** VS4_0 Verdure has no maps of its own; it
   reuses the VS2_0 rasters with new biomes and encounters. Old versions stay
   installed. Saves pin a version.

Moons (Caligo, Geomeles, Palatine) and other bodies (Byblos, a brown dwarf,
two asteroid rings) are in the install. Byblos already has full map data.

### 2.2 Sizes (local)

| Body | Height face | PNG sources | Compiled cube maps | Overlay DDS | Maps total |
| --- | --- | --- | --- | --- | --- |
| Verdure (VS2_0) | 8192, 16-bit | 0.56 GB | 0.76 GB | 1.0 GB | 2.3 GB |
| Kemik (VS2_0) | 8192, 16-bit | 0.63 GB | 0.87 GB | 1.0 GB | 2.5 GB |
| Byblos (VS3_0) | 8192, 16-bit | 0.49 GB | 0.69 GB | 0.25 GB | 1.5 GB |
| Caligo moon (VS2_2) | 4096, 16-bit | 0.23 GB | 0.23 GB | 0.64 GB | 1.1 GB |
| Palatine moon (VS2_2) | 4096, 16-bit | 0.14 GB | 0.20 GB | 0.64 GB | 1.0 GB |

Look assets are extra: Verdure's flora models and textures are 4.5 GB and its
detail assets 0.23 GB. A generated body that reuses vanilla materials, flora
and detail sets by GUID avoids most of that. The publisher has an
asset-stripping step (local, type names only), so a published mod may not
need the PNG sources. Rough budget for a generated body that reuses vanilla
look assets: 0.4 to 1.5 GB per moon and 1.5 to 2.5 GB per main planet
(inferred). A four-body system is 3 to 7 GB.

The skyboxes are single DDS cube maps: the default starfield is 4096 per face
(about 129 MB) and a second one 2048 per face (local).

### 2.3 Can a mod or plugin add planets? (public and local)

Public sources:

- Keen's VS2 launch post (2025-12-01) and the official FAQ: planet modding is
  "not fully supported at this stage" and will come in future updates. No
  date. ([VS2 post](https://2.spaceengineersgame.com/space-engineers-2-vs2-planets-survival-foundations-live-now/),
  [FAQ](https://2.spaceengineersgame.com/faq/))
- The VS1.5 modding post (2025-06-24) calls the Mod SDK a "first phase": sky
  environments, blocks and armour, character models, tools, voxel materials,
  animation, particles and audio, published to Steam Workshop through the Mod
  HUB. The official guide list has no planet, world or system guide.
  ([VS1.5 post](https://2.spaceengineersgame.com/space-engineers-2-alpha-vertical-slice-1-5-modding/),
  [modding guides](https://2.spaceengineersgame.com/modding-guides/))
- The Prototypes announcement (2026-11-30) targets a code ModAPI for "the
  coming months" and does not mention planets.
  ([announcement](https://2.spaceengineersgame.com/space-engineers-2-prototypes-make-the-game-your-own/))
- Keen's plugin toolkit ([Se2PrototypeHubandSkill](https://github.com/KeenSoftwareHouse/Se2PrototypeHubandSkill),
  MIT) has a planets and star-map section in `references/api-cookbook.md`.
  It covers runtime reads only: sampling material, biome and height at a
  point, the planet radii, the biome list (ocean is a fixed key), ocean level,
  ore-deposit queries, and a hook on the star map's sector selection. Its
  skill file says plugins change the game at runtime only and must not modify
  game files or content. Nothing covers creating planets.
- A forum question about custom planets and systems has no answer
  ([thread](https://support.keenswh.com/spaceengineers2/pc/topic/49160-question-about-modding)).
- The Almagest system, as Keen describes it: Verdure (slightly smaller than
  Earth, more than ten biomes) with the moon Palatine; Kemik (Mars-like) with
  the moon Caligo; the Viridian Halo and Cryon rings plus three asteroid
  fields; the brown dwarf Delfos at the centre; the star Almagest outside the
  playable area. Byblos, the water world, is still on the roadmap as "Water
  and Byblos", though its data is already in the install (local).
  ([Palatine post](https://2.spaceengineersgame.com/space-engineers-2-verdures-moon-palatine/),
  [Kemik post](https://2.spaceengineersgame.com/space-engineers-2-planet-kemik-almagest-system/),
  [Steam page](https://store.steampowered.com/app/1133870/Space_Engineers_2/))
- No Keen statement on multiple star systems or procedural systems was
  found. Keen talks about new sectors within Almagest. The jump drive goes
  only to unlocked sectors, and fast travel runs between stations.
  ([diary 2025-06-26](https://blog.marekrosa.org/2025/06/mareks-dev-diary-june-26-2025/),
  [diary 2025-10-23](https://2.spaceengineersgame.com/mareks-dev-diary-october-23-2025/))

SE1 precedent: planet generator definitions in an `.sbc` file plus six cube
faces per planet in a data folder, with the material map's red, green and
blue channels carrying material rules, biomes and ore. Custom planets shipped
as ordinary Workshop mods that carried their own heightmaps. SE2 keeps the
cube-face idea but splits the material map into separate single-channel
biome and material maps, adds compiled streaming cube maps, and raises the
resolution from SE1's (community-reported) 2048 faces to 4096 and 8192.
([Procedural Ore Generator](https://github.com/asrbic/Procedural_Ore_Generator),
[SEUT Planet Editor](https://semref.atlassian.net/wiki/spaces/reference/pages/58294277/SEUT+Planet+Editor))

Our reading:

| Route | Status | Notes |
| --- | --- | --- |
| Content mod (Mod SDK, Workshop/mod.io) | Not supported yet (public). Keen promises it later | The natural home: planet data is definitions plus rasters, which is what content mods carry. Unknown: how a new planet gets placed in a world (a world shipped in the mod, a spawn tool, or the star map). |
| Code plugin | Undocumented. Loading our own planet definitions and rasters at runtime is not covered by any API | Allowed in principle: the files would be our own, not game files. Risky: it depends on engine internals and would break on updates. Spike GEN-S2 only. |
| Neither | The situation today | GEN waits for Keen, and the abstract-region parts still work. |

The game's star map already has **sectors**, and the jump drive targets
unlocked sectors (public). Those sectors are a natural match for our region
registry: one region per sector or per body.

### 2.4 Terms (public)

From the EULA updated 2026-11-30 ([EULA](https://2.spaceengineersgame.com/eula/)),
in our own words:

- **Section 2 (mods).** You may modify the game and redistribute limited
  parts of its code and assets, only for use in the game and only to people
  who own it. Mods must say they are modified, credit Keen and not pose as
  official. Commercial use needs written permission.
- **Section 9 (user content).** Make it with the Mod SDK or tools Keen
  authorises, and own the rights to anything third-party in it. You keep
  ownership; Keen gets a broad, perpetual, royalty-free, sublicensable licence.
  Share only on platforms Keen designates (mod.io is named; Steam Workshop
  works through the Mod HUB). Monetising follows Keen's affiliate rules.
- **Section 9A (plugins).** Original and free. No executable plugins on
  Workshop or mod.io. No redistribution of Keen code or assets.

Consequences for GEN:

- Every raster we ship must be ours or under a licence that allows
  redistribution inside a mod and the licence Keen takes. That rules out
  training data or models that are non-commercial or share-alike unless the
  owner accepts the risk (see 2.7).
- A generated planet may reference vanilla materials and flora by ID. It must
  not copy vanilla rasters or textures, even as a starting point.
- The heavy content goes through Workshop/mod.io (section 9); the plugin
  stays on GitHub (section 9A).

### 2.5 Skyboxes (local and public)

- One global environment configuration names the skybox cube map and the sun
  flare, with a skybox rotation setting (local, field names). Planets carry a
  per-planet override for how the skybox looks through their atmosphere.
- Keen lists skyboxes ("sky environments") as moddable in the Mod SDK, with a
  "Making a Skybox" guide and a modded skybox example (public,
  [modding guides](https://2.spaceengineersgame.com/modding-guides/)). So a
  content mod can replace the skybox *globally* today. Whether it can be set
  per world is unknown. A per-system skybox, switched when the player
  changes system, needs either separate worlds (one per system, each with its
  own override) or a plugin that swaps the resource at runtime. Both are
  spikes.
- Generating a matching skybox is cheap and fully offline. Given the system's
  galactic position, render the neighbouring stars from our own generated
  star list (or a public catalogue, see licensing below), add the other
  members of a multi-star system as bright points with the right colour, and
  composite nebula layers. Output one DDS cube map, BC-compressed, 2048 to 4096
  per face (25 to 130 MB).

Star data and tools for skyboxes: the
[HYG database](https://github.com/astronexus/HYG-Database) is CC BY-SA 4.0
(share-alike: a derived skybox may need the same licence); Gaia data is
CC BY-NC 3.0 IGO ([terms](https://www.cosmos.esa.int/web/gaia-users/license)),
so not suitable; [space-3d](https://github.com/wwwtyro/space-3d) is public
domain (Unlicense); SpaceEngine needs its PRO DLC for high-resolution export
and commercial use. Recommended: render our own fictional star field from the
generator's star list. That avoids catalogue licences entirely and matches the
system by construction.

### 2.6 Suns and star types (local and public)

- The game has one sun session component with an axis, a period and a start
  angle, a sun settings type with one direction, and one directional shadow
  light (local, type metadata). That points to **one sun** casting shadows.
  Extra lights for a second star are not in evidence.
- Atmospheres have sunset and sun-disc scatter parameters (local), so the
  sun's colour and scattering can be tuned per planet through data.

Public: Keen describes Almagest as the light source with Delfos at the
centre, and gave planet and space lighting separate settings in September
2026 ([diary 2026-09-10](https://2.spaceengineersgame.com/mareks-dev-diary-september-10-2026/)).
No statement on binary stars or multiple directional lights was found.

### 2.7 Classic and ML terrain generation (public)

**Terrain Diffusion** (the Minecraft mod the owner mentioned) is by Alexander
Goslin, paper [arXiv 2512.08309](https://arxiv.org/abs/2512.08309)
(SIGGRAPH 2026). Code and the Fabric mod are MIT
([terrain-diffusion](https://github.com/xandergos/terrain-diffusion),
[terrain-diffusion-mc](https://github.com/xandergos/terrain-diffusion-mc)).
The weights on Hugging Face (30 m and 90 m) are tagged MIT. Its training
pipeline uses MERIT DEM (CC BY-NC 4.0 or ODbL), optionally Copernicus GLO-30,
NOAA ETOPO and WorldClim (non-commercial without permission). Whether trained
weights inherit a dataset's licence is legally unsettled. Our mod is free,
but Keen's sublicensable licence on user content makes "non-commercial"
inputs a real risk. Other recent work: TerraFusion (geometry and texture
together, [arXiv 2505.04050](https://arxiv.org/abs/2505.04050)) and MESA
(text to terrain, arXiv 2504.07210, licence not checked).

Datasets for training our own model or for validation:

| Dataset | Licence | Fit |
| --- | --- | --- |
| Copernicus GLO-30 | Free use, distribution and adaptation with a fixed attribution text ([licence](https://documentation.dataspace.copernicus.eu/APIs/SentinelHub/Data/DEM/resources/license/License-COPDEM-30.pdf)) | Best choice |
| SRTM, NASADEM, USGS 3DEP, ETOPO | US government, public domain, citation requested (not re-checked) | Good |
| ALOS AW3D30 | Free with attribution (terms text not read) | Probably good |
| MERIT DEM | CC BY-NC 4.0 or ODbL | Avoid |
| WorldClim | Non-commercial | Avoid |

Classic tools: World Machine and Gaea free editions are non-commercial and
capped at about 1K exports; paid indie licences are about USD 100 and the
output belongs to the user. Houdini Indie is allowed for small studios.
Open source: Landlab (MIT), terrain-erosion-3-ways (MIT), FastNoiseLite (MIT);
fastscapelib is GPL-3.0, so use it only as a separate tool, not linked into
our code. An 8192-face body is about 400 million height samples. Classic GPU
erosion at that size takes minutes to hours; diffusion takes GPU hours per
body (inferred). Both are fine for an offline, once-only pipeline.

## 3. Options

### 3.1 Generation pipeline

| Option | Quality | Cost | Control | Licensing risk | Verdict |
| --- | --- | --- | --- | --- | --- |
| Classic noise plus hydraulic and thermal erosion | Good, recognisably procedural at large scale | Low; CPU or GPU, minutes to hours per body | High, every parameter readable | None if our own code or permissive libraries | Base layer |
| Commercial terrain tools (Gaea, World Machine, Houdini) | Very good erosion | Licence cost, manual steps, hard to automate in CI | High, but in a GUI | Output is usually ours; check each EULA | Optional for hero bodies |
| ML/diffusion terrain (DEM-trained) | Most realistic landforms | GPU hours; tiles must be stitched over a sphere | Lower; guidance by sketches or conditioning | Weights and training-data licences vary; some are non-commercial | Refinement pass only, with an allow-list of models |
| Real DEM data (Earth, Mars, Moon) remapped | Real | Low | Low | Public-domain or attribution datasets; recognisable | Reference and validation, not shipped bodies |
| Hand curation and painting | Best for gameplay sites | High per body | Total | None | Always, for landing sites, faction homes, deposits |
| Hybrid of the above | Best overall | Medium | High where it matters | Managed | **Recommended** |

Sphere matters. All of these produce flat tiles. The exporter must sample a
spherical field (or stitch with overlap) so the six faces meet without seams,
and must correct for cube-face area distortion near the corners.

### 3.2 Distribution

| Option | Size fit | Multiplayer | Updates | Terms | Verdict |
| --- | --- | --- | --- | --- | --- |
| Content mod on Workshop and mod.io | Built for large content | The game downloads world mods for joining players (inferred from SE1; spike) | Auto-updates, which is a risk for save pinning (see versioning) | EULA section 9 names these platforms. Blocked until Keen supports planet mods | **Recommended, when available** |
| Bundled in the plugin zip | Far too big for a GitHub release zip players unzip by hand | Every player installs by hand | Manual | Fine | Rejected for rasters; fine for the small manifest |
| Separate download beside the plugin (GitHub release assets, CDN), loaded by the plugin at runtime | Works up to 2 GB per file | Manual, error-prone | Manual | Our own files are fine under 9A; the runtime loading is undocumented | Fallback only, if spike GEN-S2 works and Keen's planet modding stays far off |

### 3.3 Travel between systems

SE2 worlds use double-precision positions like SE1 (inferred from the
toolkit's use of double-precision vectors and bounds; no world bound is
published), so one world can
hold a system comfortably, but placing several systems light-years apart in
one world strains streaming, physics islands and the "is anything loaded out
there" budget even when precision holds.

| Option | Physical feel | World size | Saves and ledger | Multiplayer | Cargo carry-over | Verdict |
| --- | --- | --- | --- | --- | --- | --- |
| A. Abstract travel: other systems are ledger regions; a jump turns the ship into a shipment, and the destination is the only system loaded | Low in transit, full on arrival | Each world holds one system | The ledger already models shipments; arrival must be idempotent | Everyone in the same system at once, or the host arbitrates | Through the ledger, like freight | **Start here** |
| B. Separate worlds per system with a transfer (export ship and cargo, load the other world) | Full in both systems | Small worlds | Hard: two saves must stay consistent; duplication risk | Server switch for all players | Needs a grid export/import path that SE2 may not expose | Later, only if A is not enough |
| C. One huge world, systems far apart, a jump drive moves the ship | Full | Very large; streaming and precision limits | One save; simplest consistency | Players can split across systems; server load grows | Native, nothing to transfer | Spike only; good if SE2 handles the distances |

Option A follows "physical first, abstract where necessary": the system you
are in is physical, the others are abstract. Option C is attractive if SE2
already supports jump drives across large distances, because it keeps one
save. The spike decides between A and C before R13.

### 3.4 Star types and multi-star systems

| Aspect | Cosmetic | Simulated |
| --- | --- | --- |
| Primary star type (colour, brightness) | Sun colour, flare, atmosphere scatter, skybox | Generator input: climate band, ice line, which biomes and ores are likely |
| Companion stars | Bright points in the skybox; maybe a second lens flare via plugin | Generator input only (orbits, tidal heating, metallicity) |
| Day length and sun path | The sun session's period and axis, set per world | Solar power output if the game models it; colony needs |
| Habitable zone | None | Which bodies get water, flora, breathable air; resource tables |

Recommendation: realistic star types are a generator input, not a runtime
system. The system spec samples or picks a star (spectral class, mass,
luminosity), derives orbits and climate, and those drive the body specs and
the skybox. In game we can set one sun's colour and path per world. A second
shadow-casting sun is not available as far as the evidence shows, so binary
stars are a skybox and lore feature until Keen adds it.

## 4. Recommended architecture

```text
system spec (authored YAML)          star, bodies, orbits, regions, factions
        |
        v
generator (offline tool, own repo or tools/worldgen, not the plugin)
  1. star and orbit model         -> body specs: radius, gravity, climate, archetype, seed
  2. terrain base                 -> spherical height field: noise + erosion
  3. optional ML refinement       -> allow-listed models only, weights hashed
  4. hand edits                   -> painted overrides for sites and homes
  5. cube-face export             -> 6 x 16-bit height, 6 x 8-bit biome, 6 x 8-bit material
  6. site and deposit catalogue   -> named sites, ore keys, faction home candidates
  7. skybox render                -> one DDS cube map per system
        |
        +--> SE2 content mod project  (definitions with stable GUIDs, compiled by Keen's pipeline)
        |        published to Workshop and mod.io as "Industrial Frontier Worlds"
        |
        +--> system manifest (JSON, small, hashed)
                 bodies, versions, GUIDs, regions, deposits, homes, abstract systems
                 shipped inside the plugin package and checked against the mod
```

- **Stable IDs.** Body, region and site IDs are ours and never reused. SE2
  GUIDs for each body version are derived deterministically from our ID and
  version (name-based UUID), so regenerating the definitions does not churn
  references.
- **Source of truth.** The committed inputs are the system spec, the tool
  version, the hand-edit layers and the hashes of the outputs. The rasters
  themselves live in release storage (not git, not git LFS on the main repo).
  GPU ML passes are not bit-reproducible across machines, so we never rely on
  regenerating a shipped body; we rely on its stored, hashed output.
- **Plugin side.** At world initialization the plugin reads the manifest,
  seeds the region registry (one region per body or per surface zone), names
  deposits and faction homes, and records the pack ID, version and hash in
  the ledger. Systems the world does not contain physically are registered as
  abstract off-map regions with their own markets and factions.
- **Ledger.** A world records the content pack it was created with. A newer
  compatible pack loads. A missing pack, or a pack without a body version the
  world references, takes the same read-only path as the phase 6
  FutureVersion case: commands pause and a message says which pack is needed.
- **Save compatibility.** Additive changes only. A body is never edited in
  place; a changed body is a new version, and the old version stays in the
  pack until a documented migration retires it. EDGE-015 showed SE2 refuses
  to load a save whose plugin types are missing; a missing planet mod is
  likely to fail the same way (inferred, spike GEN-S3). Workshop auto-updates
  make this a real risk, which is why removal of a body version is a breaking
  change.
- **Multiplayer.** Every client needs identical rasters because voxel shape is
  generated locally from them. The pack hash goes into the manifest, the
  server checks it, and the plugin refuses commands if a client reports a
  different pack (when client reporting exists). Workshop's mod sync covers
  the download.

### Validation tools

| Check | What it catches |
| --- | --- |
| Seam check on all 12 cube edges and 8 corners | Cliffs and cracks at face borders |
| Height range against the generator's hill fraction and radius | Clipped peaks, flat planets |
| Slope and flat-area statistics per region | No buildable landing sites |
| Key coverage: every biome and material key in the maps has a definition | Holes and default-material patches |
| Deposit catalogue against material keys and depth | Named deposits with no ore under them |
| Size budget per body and per pack | Bloated downloads |
| Determinism: re-export from stored rasters gives identical hashes | Accidental drift between builds |
| Preview renders (equirectangular, orbit views) for review in PRs | Ugly or implausible bodies |
| GUID diff against the previous pack | Edited-in-place bodies, removed versions |
| In-game smoke (manual, local) | Loads, spawns, lands, reloads |

## 5. Fit with DESIGN.md

- **Non-goal kept.** "Not an infinite procedural galaxy at launch" still
  holds. GEN produces a finite, curated set offline. The wording now says so.
- **Regions.** The manifest seeds `WORLD` regions with real geography. Region
  records already hold bounds or anchor and known deposits (DESIGN.md 6.3).
- **Deposits and territory.** The generator paints where ore is likely; the
  catalogue names the deposits worth claiming. `TERR` claims attach to those
  sites. Curated hand edits guarantee a few contested, valuable sites per
  body, which is what R02 and R10 need.
- **Factions.** Faction homes are chosen from catalogue candidates: flat,
  defensible, near resources. Factions in other systems start abstract.
- **Physical first, abstract where necessary.** The current system is
  physical; other systems are abstract regions until a pack provides their
  bodies and the player travels there. Keen's own sectors and jump drive are
  the in-game hooks to reuse before building anything new.
- **Versioning and ledger.** Reuses the phase 6 pattern: version metadata,
  read-only refusal on mismatch, never silent migration.

## 6. Roadmap placement

`GEN` is a parallel content track, not a numbered release. Reasons:

- It does not test the central hypothesis (does demand and competition create
  reasons to engineer?). R01 to R03 must not wait for it.
- It has long lead time (tooling, curation, Mod SDK learning), so cheap spikes
  should start early and run beside gameplay work.
- Its first payoff is new places to compete for. That matters when factions
  expand on their own (R10) and when exploration needs fresh targets (R13).

| Step | When | Deliverable |
| --- | --- | --- |
| GEN-S1 to S9 spikes | Any time after R01, each a day or two. GEN-S5 (our own generator) needs no game at all | Answers in short ADRs |
| GEN-1 First generated moon | Alongside R10 Expansion, and only once Keen supports planet mods (or GEN-S2 proves a safe fallback) | One moon in Almagest as a content mod; manifest seeds its regions, deposits and one faction home |
| GEN-2 First new system | With R13 Discovery | One system with its star, two to four bodies and its skybox; inter-system travel option A (or C if proven); abstract off-map systems |
| GEN-3 Integration | R14 Integrated campaign | Scenario setup chooses systems; migration and co-op tests include the pack |

## 7. Spikes

Each spike is local, uses a disposable world, ships nothing and records an
ADR.

| ID | Question | Method | Pass |
| --- | --- | --- | --- |
| GEN-S1 | How far does today's Mod SDK get with a planet, despite "not fully supported"? | A private, unpublished local mod: a new generator definition (our own field values, not copied) pointing at our own small noise heightmap faces and vanilla materials | Recorded: builds or not, loads or not, and where it stops |
| GEN-S2 | Can a plugin place a planet from our own definitions and files at runtime? | Dev build only, disposable world; read the toolkit's planet notes first; no game files modified | Recorded; if it works, note how fragile it is across builds |
| GEN-S3 | What happens to a save when the mod is removed or a body version disappears? | Save on the mod planet, remove the mod, reload; then remove one version | Behaviour recorded; a recovery story exists |
| GEN-S4 | Real size of a compiled, published moon | Publish a 4096-face moon reusing vanilla look assets | Size recorded against the budget |
| GEN-S5 | Seam-free cube faces from our own generator | Small offline tool: spherical noise and erosion, export 6 faces, run the seam check | No visible seams in game |
| GEN-S6 | Multiplayer sync of the mod | Host plus one client, client without the mod | Client downloads it and sees the same terrain |
| GEN-S9 | Can the region registry map onto Keen's star-map sectors? | Read sector data through the toolkit's star-map hook in a dev build | Sector IDs are stable across save and reload |
| GEN-S7 | Can the skybox be changed per world, and at runtime? | Override the environment configuration in a mod; try a plugin swap | Recorded per route |
| GEN-S8 | Sun and distance limits | Set sun colour and period per world; fly or teleport to 10^9 m and beyond and observe jitter and streaming; test any jump drive | Recorded limits; decides travel option A or C |

## 8. Open questions for the owner

1. **Pack name and channel.** Is one Workshop and mod.io content mod
   ("Industrial Frontier Worlds") acceptable alongside the GitHub plugin, and
   who owns the Workshop account?
2. **ML models.** Are only permissively licensed models and our own training
   acceptable, or is a non-commercial model fine because the mod is free?
   (Recommended: permissive only, so the pack never has to be pulled.)
3. **Almagest or new.** Should the first generated body be a moon added to the
   existing system (recommended, smallest change), or should GEN start with a
   separate system?
4. **Travel feel.** Is abstract travel between systems (the ship "jumps" and
   arrives; cargo moves through the ledger) acceptable for the first version?
5. **Binary stars.** Is a skybox-only companion star acceptable until SE2
   supports a second light?
6. **Storage.** Where should multi-GB generated rasters live: GitHub release
   assets, a cloud bucket, or a second repo with LFS?
7. **Ask Keen.** Add planet modding to the questions for Keen: timeline,
   how a mod planet is placed in a world, version pinning for saves, and a
   per-world skybox?
8. **Wait or work around.** If Keen's planet modding is still missing when
   R10 arrives, should GEN-1 slip, or may we try the plugin-loaded fallback?

## 9. Risks

| Risk | Effect | Mitigation |
| --- | --- | --- |
| Keen's planet modding arrives late or never | GEN-1 blocked | Generator and validation work proceed offline; abstract regions still work; plugin fallback only if proven |
| Keen changes the planet format | Rework of the exporter | Keep the exporter thin; our specs and rasters are engine-neutral |
| Workshop auto-update removes a body a save needs | Saves fail to load | Additive-only packs; GUID diff check in CI; ledger refusal message |
| Download size | Players skip the pack | Moons first, reuse vanilla look assets, size budget check |
| ML licence problems | Pack must be withdrawn | Model allow-list, recorded weights hashes, classic fallback |
| Generated terrain looks generic | Exploration feels flat | Hand curation of sites; ML refinement for hero bodies |
| Scope creep into a galaxy generator | Delays gameplay | Track stays parallel; finite pack per step; DESIGN.md non-goal |
| One sun only | Multi-star fantasy is visual only | Say so honestly; skybox companions; revisit if Keen adds lights |
