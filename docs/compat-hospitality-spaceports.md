# Hospitality and Spaceports with Living World (RimWorld 1.7)

## Hospitality (Continued)

- Mod: "Hospitality (Continued)" by Zaljerem, packageId `Orion.Hospitality` (GPL-3), github.com/Zaljerem/Hospitality.
  It has 1.7 load folders upstream; no fix needed.
- Living World integration (soft, by reflection, `Compat/HospitalityCompat.cs`):
  - Hospitality's visitor groups set out from a real friendly settlement and walk to the colony as a world party
    (prefix on `Hospitality.IncidentWorker_VisitorGroup.TryExecuteWorker`; the arrival runs Hospitality's own worker,
    including its "is it safe?" prompt and bed checks).
  - Guests' lords (`LordJob_VisitColony`) are tied to their home settlement; when they leave, their goodwill change
    moves the colony's fame in that town (better prices there, chronicle entries), and they travel home.
- Verified in game (native Linux 1.7.4979 build, Hospitality built from source): plan `hospitality` passes — visitors
  dispatched, arrive, guests spawn, merchants/warlords recur, save/load round trip identical, no errors.

## Rimsential Spaceports (Continued) — the "space visitors"

- Mod: "Rimsential - Spaceports (Continued)" by Zaljerem, packageId `zal.spaceports` (MIT),
  github.com/Zaljerem/RimsentialSpaceportsContinued. Visitors, traders and Hospitality guests arrive by shuttle at
  landing pads.
- Upstream state (1.1.5): `LoadFolders.xml` and `supportedVersions` stop at 1.6. RimWorld 1.7 then falls back to the
  1.6 folder (its 1.6 DLL compiled against Unity).
- Problems found building it for 1.7:
  1. `SharpUtils` uses `Material`; in 1.7 that type lives in the new engine assembly `Waylith.dll` (UnityStubs only
     forwards it), so the build needs a `Waylith` reference.
  2. .NET 10 adds `System.Reflection.MethodInvoker`, which makes Spaceports' unqualified `MethodInvoker` (HarmonyLib's)
     ambiguous at compile time.
  3. No `v1.7` load folder.
  Its Hospitality hooks find Hospitality by display name ("Hospitality (Continued)") and patch methods by string name;
  they still resolve against the current Hospitality.
- Fix: `tools/compat/build-spaceports-1.7.sh <spaceports checkout> <output mod dir> [RimWorld dir]` builds a 1.7 copy
  from upstream source with only those three changes (`tools/compat/spaceports/`). These are also what to report
  upstream.
- Verified in game with Hospitality + Living World (plan `spaceports`): loads with no errors, its Hospitality patches
  apply, a powered spaceport (pad + beacon) is clear for landing, shuttles land, visitor groups arrive.
- Living World side (`Compat/SpaceportsCompat.cs`): when the colony runs a spaceport, visitors and traders of
  non-tribal factions are left to Spaceports (they fly in) instead of also walking across the world map; shuttle
  visitor/trader lords (`LordJob_ShuttleVisitColony`, `LordJob_ShuttleTradeWithColony`) are tied to their home
  settlement like any other group.

## Vanilla Outposts Expanded

- Mod: Vanilla Outposts Expanded (workshop 2688941031, `vanillaexpanded.outposts`); the outpost class
  (`Outposts.Outpost : MapParent`) is in VE Framework (workshop 2023507013, `OskarPotocki.VanillaFactionsExpanded.Core`).
- What it does to the world: an outpost never generates a map, is never raided and holds its occupants off the map. Its
  placement check knows nothing of ruins or Living World's borders.
- Living World side (`Compat/OutpostsCompat.cs`): outposts are territory sources that keep their own tile and claim nothing
  more (`Territory.CollectSources`); `Territory.CanFound` refuses the tile and its neighbours, like vanilla does for
  settlements. Independent of the mod, `Expansion` never founds on a tile where another map parent already sits (it skips
  such ruins, and settlers arriving there turn back). Outpost occupants are not counted in the colony's strength, kin grief
  or news relevance, as with caravans.
- Test: plan `outposts` with save-data `.work/savedata-voe` (Harmony, Core, the DLCs, VEF, VOE, Living World).
- Fetching the test mods: steamcmd (anonymous login works for RimWorld items; in docker it needs `--security-opt seccomp=unconfined`), app 294100, workshop items
  2023507013 and 2688941031, into the game's `Mods/` folder (symlinks as for the other test mods).

## Heavy mod set (wave C)

- The mods and their Workshop ids are in `.work/testmods/README-heavy.md` (VEF-latest 2023507013, VBGE 3209927822, VFE Medieval 2
  3444347874, VFE Classical 2787850474, VFE Settlers 2052918119, VFE Empire 2938820380, VFE Tribals 3079786283, VFE Pirates 2723801948,
  VFE Deserters 3025493377, Geological Landforms 2773943594 and Map Preview 2800857642, Vehicle Framework 3014915404, VVE 3014906877,
  HAR 839005762, VRE Saurid 2880990495, VRE Hussar 2893586390, VTE 2785616901, VEE 1938420742, Smarter Visitors 3012491521, World Tech
  Level 3414187030, Roads of the Rim 2280318231). They were fetched with steamcmd in docker and copied (`cp -a`) into `.work/testmods/`;
  the copies are pinned (a Workshop update changes nothing here).
- `~/rw-heavy` is `cp -al ~/RimWorld-linux ~/rw-heavy` with `Mods/LivingWorld` replaced by a link to the checkout under test and one
  link per mod to its `.work/testmods` folder (`Mods/VEF` -> `VEF-latest`). Nothing under `.work/testmods` is ever written.
- Five save-data folders hold the mod lists (`ModsConfig.xml`): `savedata-gl` (Geological Landforms), `savedata-kcsg` (VEF, VBGE, Medieval 2,
  Classical, Settlers), `savedata-vf` (VEF, Vehicle Framework, VVE), `savedata-har` (VEF, HAR, VRE Saurid and Hussar), `savedata-heavy` (all).
- `tools/regression.sh` runs `normal 5`, `townmaps 1`, `agency 3`, `compat 1` and `xenotypes 4` on them (the plans each folder has a use
  for) when `~/rw-heavy` links this checkout; otherwise it prints why it skipped. When it does run, a missing folder, folder without `Config/ModsConfig.xml`, or mod is a FAIL line.
  Plan `compat` also runs on the plain and no-DLC folders (the naming, adapter, twin-type and upstream-filter cases run everywhere).
- Known upstream errors in these runs (filtered by exact frames in the autotest, counted as `upstreamErrors`): vanilla's start-up spouse
  check (`Accessing TicksAbs ...`, with HAR and VRE seeding the pawn) and KCSG's room generation spawning a pawn def (a `kcsg_` symbol, a
  NullReferenceException whose top frame is `Pawn.get_Dead` or Vehicle Framework's `RegisterThingSpawned`, below `GenSpawn.Spawn(ThingDef)` under `SymbolUtils.Generate`;
  no frame of ours, and no patch line of ours but our two KCSG hooks). KCSG's layouts are not seeded, so two maps of one KCSG town differ.

## Test setup (local)

- Built test copies live in `.work/testmods/` (gitignored) and are symlinked into the native Linux build's `Mods/`
  (`~/RimWorld-linux/Mods/Hospitality`, `~/RimWorld-linux/Mods/Spaceports`); save-data folders `.work/savedata-hosp`
  and `.work/savedata-sp` enable them.
- Hospitality was built from source with an own project file (net10.0, Krafs.Publicizer, Multiplayer API from NuGet),
  not with its shipped DLLs.
