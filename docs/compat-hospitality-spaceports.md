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
  And KCSG's link road ("KCSG link road (too few doors)", wave D): `kcsg_generateroad` pushed before the buildings that fill its door list are laid out, so a settlement with
  one or two doors makes `new Delaunay(doors)` overflow (`System.OverflowException` at `KCSG.SettlementGenUtils.Delaunay..ctor` called from `SymbolResolver_GenerateRoad.Resolve`);
  filtered by text only (exact cause, throw site and caller, no line naming Living World at all: none of our hooks sits on that path).

## Waved mod set (wave D)

- Mods (pinned copies in `.work/testmods/`, listed with their Workshop ids in `.work/testmods/README-waved.md`): Combat Extended 2890901044 (`CETeam.CombatExtended`, 16.7.4.0, a
  1.6 build that loads on 1.7), Trader Ships continued 3828162134 (`IoIqq.traderships.continued`), Faction Control 2882785581 (`thereallemon.factioncontrol`), Empire Refactored
  3701480464 (`Matathias.Empire`), Rim War continued 3652981330 (`MyszSoda.RimWar`), World Tech Level 3414187030 (`m00nl1ght.WorldTechLevel`), DPA 2038874626
  (`Dubwise.DubsPerformanceAnalyzer.steam`) and RimHUD 1508850027 (`Jaxe.RimHUD`).
- `~/rw-waved` is `cp -al ~/RimWorld-linux ~/rw-waved` with `Mods/LivingWorld` linked to the checkout under test and one link per mod to its `.work/testmods` folder.
  Save-data folders `savedata-ce`, `-ts`, `-fc`, `-er`, `-rw`, `-wtl` and `-perf` (DPA and RimHUD) hold the mod lists.
- `tools/regression.sh` runs `normal 5`, `townmaps 1`, `agency 3` and `compat 1` on `ce`, `townmaps 1` and `compat 1` on `ts`, `normal 5` on `fc` and `er`, `compat 1` on `rw` (the
  conflict notice only: Rim War's town maps and caravans are known to break), on `wtl` and on `wtl` capped (`LIVINGWORLD_WTL_LEVEL=Medieval`), and `normal 5` and `compat 1` on `perf`,
  when `RW_WAVED_DIR` (default `~/rw-waved`) links this checkout; otherwise it prints why it skipped. `compat-hosp` runs `compat 1` on the Hospitality folder of the plain install.
- Known upstream errors in the Combat Extended runs (the harness has no GPU; filtered, counted as `upstreamErrors` by reason): every texture readback fails ("CE headless texture
  readback": a `Combat Extended :: AsyncGPUReadback failed for ...` line logged from `BoundsInjector.Inject`), so CE's bounds cache stays empty and each `BoundMap(graphic)` throws
  "Texture '...' was not cached"; the catchers that log it (`ParallelForEach`, the think tree's job package, a bullet's tick) are "CE bounds cache (headless)", only after a readback
  failure has been seen, by the innermost exception and the frames each catcher's stack may hold. Under the job package a frame of ours may stand above the catch (a raid arrival makes
  the lords whose jobs fail); the log line names it. With a GPU the cache fills (UNVERIFIED).

## November compatibility smoke

The smoke runs used pinned builds on native RimWorld 1.7.4979 rev109. They exercised headless scenarios. The
pairings' own UI and gameplay interactions still need manual checks.

| Pairings | Result |
|---|---|
| Dynamic Trade Interface, Caravan Formation Improvements, Almost There! Fork, CaravanOptions (Continued) | Passed `roadtrade` individually. All six first-round pairings also passed together on the foot-caravan profile. |
| Faction Lens with SpineLib, Visit Settlements | Introduced zero runtime errors. Their standalone `normal` and `townmaps` assertions failed in the matching baselines too. |
| Trading Control, Modern History Menu, Modern Faction Menu, Caravan Item Selection Enhanced, Caravan Adventures | Each passed its standalone plan with zero new runtime errors. |
| Giddy-Up 2 – Continued | Before the fix, the rope-transfer check failed standalone and in the six-mod combination. The fix passed a focused five-day run with Giddy-Up 2.2.5. A live diagnostic confirmed merchant stock and the mounted pair after reload, both pawns exiting the map and the return counted. World travel remains unverified for the mounted pair. |

**CaravanOptions (Continued)** (`zal.caravanoptions`, tested assembly 1.2.0.0) affects the estimates in
*Chronicle → Markets → Routes*. The supported adapter refreshes estimates after changes to speed and supported road
costs. Routes use a reference caravan, so the displayed travel time can differ from a particular caravan's trip.

**Giddy-Up 2 – Continued** can hand a verified reserved mount from the generated trader to the recurring merchant
who replaces them. The adapter checks the existing pair before swapping and attempts to restore the reservation
if the handoff fails. A refused handoff can reset the mount job timer.

## Test setup (local)

- Built test copies live in `.work/testmods/` (gitignored) and are symlinked into the native Linux build's `Mods/`
  (`~/RimWorld-linux/Mods/Hospitality`, `~/RimWorld-linux/Mods/Spaceports`); save-data folders `.work/savedata-hosp`
  and `.work/savedata-sp` enable them.
- Hospitality was built from source with an own project file (net10.0, Krafs.Publicizer, Multiplayer API from NuGet),
  not with its shipped DLLs.
