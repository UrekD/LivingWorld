using System;
using System.Collections.Generic;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld;

internal enum MovementKind : byte
{
    PlayerCaravan, NpcCaravan, Merchants, WarBand, Siege, Bandits, Visitors, Travellers, Envoy,
    Settlers, Tribute, Pods, ImperialShuttle, PassengerShuttle, Gravship, OtherFlight, OtherParty,
    PendingRevenge, PendingInvitation, PendingRefugees
}

internal enum MovementStatus : byte
{
    Present, Outbound, Returning, AssignedDestination, Paused, Idle, Airborne, Camped, Besieging,
    Holding, Staying, AtCaravan, PendingCheck, HandedOff, Created, QuestCheck
}

[Flags]
internal enum MovementDetail : byte
{
    None = 0, PathNotComputed = 1, Clearing = 2, Finishing = 4, UnknownKind = 8, HiddenFaction = 16,
    Suppressed = 32, Unlocated = 64, Intent = 128
}

/// <summary>v0.4 M3 A7: the player's relation to the owning faction, decided per sample from faction kind alone.
/// Unknown (neutral, hidden, missing or an external fog provider we cannot read) degrades to no extra mark;
/// NPC-vs-NPC war is never reported here, so a hostile merchant keeps its role and pouch (A1/M1).</summary>
internal enum MovementRelation : byte { Unknown, Friendly, Hostile }

internal readonly record struct MovementEntry(MovementKind Kind, MovementStatus Status, MovementDetail Detail,
    PlanetTile Anchor, PlanetTile Destination, Vector3 Position, int RecordTick, string RecordedSource,
    MovementRelation Relation = default);

internal readonly record struct MovementClick(object Epoch, long Revision, bool Debug, int Index);
internal readonly record struct MovementGate(PlanetLayer Layer, bool Active, bool DrawObjects, bool Debug, MapDetailLevel Detail);

/// <summary>Derived on the main thread. A slot in a painted list is meaningful only for that generation of that list.</summary>
internal sealed class MovementOverlay
{
    private readonly record struct Binding(WorldObject Group, int Id, Faction Owner, int OwnerId,
        WorldObject Goal, int GoalId, Faction GoalOwner, int GoalOwnerId, PlanetTile GoalTile,
        object Record, MovementStatus Status, int Tick, PartyKindDef Kind, byte Mission, PartyPhase Phase);

    // v0.4 4.6 C1: the brief emphasis binds one live instance, its id, world, layer, owner, role and expiry at click time.
    private readonly record struct EmphBinding(WorldParty Party, int Id, World World, PlanetLayer Layer, Faction Owner, bool Role, double Expires);

    // Keep the permutation in holder order. Moving positions don't require re-sorting the displayed list.
    private sealed class Pass
    {
        private readonly record struct Item(MovementEntry Row, Binding Link);
        private readonly List<Item> input = new();
        private readonly List<int> order = new();
        private readonly Comparison<int> compare;
        private int size;
        private bool reorder;
        internal readonly List<MovementEntry> Rows = new();
        internal readonly List<Binding> Links = new();
        internal readonly Dictionary<WorldObject, int> Indices = new(ReferenceEqualityComparer.Instance);

        internal Pass() => compare = Compare;
        private int Compare(int i, int j)
        {
            var a = input[i];
            var b = input[j];
            int result = ((int)a.Row.Kind).CompareTo((int)b.Row.Kind);
            if (result == 0) result = a.Link.Id.CompareTo(b.Link.Id);
            if (result == 0) result = a.Link.Tick.CompareTo(b.Link.Tick);
            return result == 0 ? i.CompareTo(j) : result;
        }

        internal void Add(in MovementEntry row, in Binding link)
        {
            if (size == input.Count) input.Add(new(row, link));
            else
            {
                var old = input[size];
                if (old.Row.Kind != row.Kind || old.Link.Id != link.Id || old.Link.Tick != link.Tick) reorder = true;
                input[size] = new(row, link);
            }
            size++;
        }

        internal void Commit(ref bool changed, ref bool geometry, bool debug)
        {
            if (input.Count > size) input.RemoveRange(size, input.Count - size);
            if (reorder || order.Count != size)
            {
                order.Clear();
                for (int i = 0; i < size; i++) order.Add(i);
                order.Sort(compare);
            }
            if (size != Rows.Count)
            {
                changed = geometry = true;
                Rows.Clear();
                Links.Clear();
            }
            Indices.Clear();
            for (int i = 0; i < size; i++)
            {
                var item = input[order[i]];
                var row = item.Row;
                if (item.Link.Group != null) Indices.Add(item.Link.Group, i);
                if (i == Rows.Count)
                {
                    Rows.Add(row);
                    Links.Add(item.Link);
                    continue;
                }
                var old = Rows[i];
                if (old != row)
                {
                    // A painted slot follows the same group through interpolation and tile crossings.
                    if (old.Anchor.Valid != row.Anchor.Valid ||
                        (old with { Position = row.Position, Anchor = row.Anchor }) != row) changed = true;
                    if (old.Kind != row.Kind || Shape(old.Status, debug) != Shape(row.Status, debug) ||
                        !debug && (old.Status == MovementStatus.Besieging) != (row.Status == MovementStatus.Besieging) ||
                        !old.Position.Equals(row.Position) || old.Destination != row.Destination ||
                        old.Relation != row.Relation ||
                        debug && ((old.Detail ^ row.Detail) & MovementDetail.Suppressed) != 0) geometry = true;
                }
                if (!Links[i].Equals(item.Link)) changed = true;
                Rows[i] = row;
                Links[i] = item.Link;
            }
            size = 0;
            reorder = false;
        }

        internal void Clear()
        {
            input.Clear();
            order.Clear();
            Rows.Clear();
            Links.Clear();
            Indices.Clear();
            size = 0;
            reorder = false;
        }
    }

    private readonly Pass normal = new(), diagnostics = new();
    private readonly int[] counts = new int[(int)MovementKind.PendingRefugees + 1];
    private readonly Dictionary<int, WorldObject> objects = new();
    private readonly Dictionary<int, Faction> factions = new();
    private readonly HashSet<PlanetTile> caravanTiles = new();
    // Fix 06/G2: the public goals of the latest sample that sit inside the colony's neighbourhood radius.
    private readonly HashSet<PlanetTile> nearTiles = new();
    private Dictionary<object, (Settlement Town, Faction Faction)> sources = new(ReferenceEqualityComparer.Instance);
    private Dictionary<object, (Settlement Town, Faction Faction)> nextSources = new(ReferenceEqualityComparer.Instance);
    private World world;
    private LivingWorldComponent component;
    private object epoch = new();
    private int removal = LivingWorldMod.RemovalRevision;
    private double nextSample;
    private MovementGate sampled;
    // v0.4 4.6 C1: emphasis state — nothing persisted, cleared on invalidation, missing marker, role end, replacement,
    // selection/layer loss, hidden objects, mode exit, removal, load or reset.
    private EmphBinding? emph;
    // Fix round 2 N5: the home tile the near set was built for, and the candidate set of the sample being committed.
    private PlanetTile nearHome = PlanetTile.Invalid;
    private readonly HashSet<PlanetTile> nearCandidate = new();
    private int painted = -1;
    // v0.5 5.3 R5: the player's ordinary selection, resolved afresh from the world selector each refresh;
    // connector dimming follows it, never the brief emphasis. Invalidated on retarget and selection loss.
    private int selected = -1;
    internal readonly MovementLegend Legend = new();
    internal IReadOnlyList<MovementEntry> Entries => normal.Rows;
    internal IReadOnlyList<MovementEntry> DebugEntries => diagnostics.Rows;
    internal bool ShowDebug { get; private set; }
    internal long Revision { get; private set; }
    internal long GeometryRevision { get; private set; }
    internal long Samples { get; private set; }
    internal float IconFactor { get; private set; }
    internal int Count(MovementKind kind) => counts[(int)kind];
    internal int IndexOf(WorldObject group, bool debug) =>
        (debug ? diagnostics : normal).Indices.TryGetValue(group, out int i) ? i : -1;

    /// <summary>v0.5 ring-smooth: the group's position right now — the very value its icon draws at this frame
    /// (WorldParty interpolation, caravan tweener, flight slerp) — resolved without sampling. False when the row
    /// has no live holder (a pending record) or the holder left the layer.</summary>
    internal bool TryLivePosition(int index, bool debug, PlanetLayer layer, out Vector3 position)
    {
        position = Vector3.zero;
        var pass = debug ? diagnostics : normal;
        if ((uint)index >= pass.Rows.Count || pass.Links[index].Group is not { Spawned: true, Destroyed: false } o) return false;
        return Position(o, layer, out position);
    }
    internal static bool Stopped(MovementStatus s) => s is MovementStatus.Idle or MovementStatus.Paused
        or MovementStatus.Besieging or MovementStatus.Camped or MovementStatus.Holding or MovementStatus.Staying or MovementStatus.AtCaravan;

    /// <summary>What the world layer actually draws for a status (fix 21): a stopped party a square, an airborne one a
    /// diamond, a returning leg a pennant, anything else a circle — the debug pass draws squares except diamonds. The
    /// geometry key compares this instead of stopped-versus-moving, so a phase flip between two moving statuses
    /// (outbound ↔ returning) repaints the pennant instead of keeping the old ring.</summary>
    internal static byte Shape(MovementStatus s, bool debug) => debug ? (byte)(s == MovementStatus.Airborne ? 2 : 1)
        : s == MovementStatus.Airborne ? (byte)2 : Stopped(s) ? (byte)1 : s == MovementStatus.Returning ? (byte)3 : (byte)0;

    /// <summary>Fix 06/G2: colony focus keeps a row's extra connector mark only for a public obligation (a visible
    /// stop: siege, camp, hold, stay, at caravan) or a public goal near the colony home. The sample, the IDs and the
    /// totals are the same under every choice — this filters marks, never membership.</summary>
    internal bool ColonyKeepsExtra(in MovementEntry row) => Stopped(row.Status) || nearTiles.Contains(row.Destination);

    /// <summary>Fix round 2 N5: the public goals of the committed sample that sit inside the colony's neighbourhood
    /// radius (the Neighbourhood idiom NewsRelevance uses; public obligations need no proximity). Built from
    /// <see cref="Pass.Rows"/> after the commit, so the first sample after a Reset is never empty; a change of the set
    /// or of the home tile marks the geometry for a rebuild.</summary>
    private void RebuildNearTiles(ref bool geometry)
    {
        PlanetTile home = Neighbourhood.Home?.Tile ?? PlanetTile.Invalid;
        nearCandidate.Clear();
        if (home.Valid)
        {
            float radius = Neighbourhood.RadiusNoStore(home, Tuning.T.newsNearRange);
            foreach (var r in normal.Rows)
                if (r.Destination.Valid && r.Destination.Layer == home.Layer && !nearCandidate.Contains(r.Destination)
                    && Find.WorldGrid.ApproxDistanceInTiles(home, r.Destination) <= radius) nearCandidate.Add(r.Destination);
        }
        if (home != nearHome || !nearCandidate.SetEquals(nearTiles)) geometry = true;
        nearTiles.Clear();
        foreach (var t in nearCandidate) nearTiles.Add(t);
        nearHome = home;
    }

    // v0.4 4.6 C1: brief siege emphasis after a Region jump — emphasis only; no sim mutation, no persistence.
    /// <summary>The emphasis lasts 4 real seconds from the click — honest while paused (the click path passes Time.realtimeSinceStartupAsDouble).</summary>
    internal const double HighlightSeconds = 4;
    /// <summary>The public row the current sample paints emphasised; −1 when none. Resolved afresh — never a saved ordinal.</summary>
    internal int PaintedIndex => painted;
    /// <summary>The public row the player has selected; −1 when nothing selectable is selected (R5).</summary>
    internal int SelectedIndex => selected;

    /// <summary>Arms the brief emphasis on one live instance (null clears). Binds instance, id, world, layer, owner, role and
    /// expiry (click + <see cref="HighlightSeconds"/> real seconds) at the call; the old focus clears at once.</summary>
    internal void Highlight(WorldParty party, double now)
    {
        emph = party == null ? null : new EmphBinding(party, party.ID, Find.World, PlanetLayer.Selected, party.Faction,
            OpenMatters.ShowMarch(party), now + HighlightSeconds);
        if (painted != -1) { painted = -1; GeometryRevision++; }
    }

    /// <summary>Resolves the emphasised public index afresh from the current sample via IndexOf(party, false); −1 when absent.</summary>
    internal int HighlightedIndex(in MovementGate gate, double now)
    {
        UpdateEmphasis(in gate, now);
        return painted;
    }

    /// <summary>v0.4 4.6 C1 click recheck: the exact live registered party a Siege matter row points at, or null. Mirrors the
    /// current AddSieges predicates (ShowMarch, no contract, live state) and rejects stale, camp and clearing targets.</summary>
    internal static WorldParty SiegeRowCurrent(Matter m, int now)
    {
        if (m.kind != MatterKind.Siege || m.target.WorldObject is not WorldParty band) return null;
        if (band.ID != m.sortId || band.Destroyed || !band.Spawned) return null;
        if (!OpenMatters.ShowMarch(band) || HiredBands.ContractOf(band) != null) return null;
        if (Sieges.StateOf(band, now) == SiegeState.None) return null;
        if (Camps.IsCamp(band) || Camps.IsClearing(band)) return null;
        return band;
    }

    /// <summary>Arming gate for the jump path: the same instance, still selected, inside the deadline.</summary>
    internal static bool ArmSelected(WorldParty party, int id, double now, double deadline) =>
        party != null && party.ID == id && party.Spawned && !party.Destroyed && now < deadline
        && Find.WorldSelector != null && Find.WorldSelector.IsSelected(party);

    /// <summary>After every Refresh: validates the binding against the current sample (no TryResolve, IndexWorld, matters
    /// rebuild or goal comparison on this path; a changed goal refreshes at normal cadence) and invalidates geometry when
    /// the effective emphasis changes or expires, including between samples. The ordinary selection (R5) is resolved on the
    /// same path; either change invalidates once.</summary>
    private void UpdateEmphasis(in MovementGate gate, double now)
    {
        int next = -1;
        bool drop = false;
        if (emph is { } e)
        {
            var p = e.Party;
            // v0.4 N25: while the focus is pending - no active sample to resolve against (e.g. right after a Reset,
            // which empties the objects index) - it is judged by live holder membership and expiry only; the sampled
            // identity and row checks (objects index, position, IndexOf) are deferred to the first active sample.
            bool stale = now >= e.Expires || gate.Layer != e.Layer || !gate.DrawObjects || e.World != Find.World
                || p is null || p.Destroyed || !p.Spawned || p.Faction != e.Owner || Camps.IsCamp(p) || Camps.IsClearing(p)
                || Find.WorldSelector?.IsSelected(p) != true || !OpenMatters.ShowMarch(p) || p.MovementCleanupPending;
            if (stale) drop = true;
            else if (gate.Active)
            {
                if (objects.GetValueOrDefault(e.Id) != p || !Position(p, gate.Layer, out _)) drop = true;
                else if ((next = IndexOf(p, false)) < 0) drop = true;
            }
        }
        int nextSelected = -1;
        if (gate.Active && Find.WorldSelector?.SingleSelectedObject is { } sel
            && normal.Indices.TryGetValue(sel, out int si)) nextSelected = si;
        if (drop)
        {
            emph = null;
            if (painted != -1) { painted = -1; GeometryRevision++; }
        }
        // Fix 20: an inactive gate carries no sample to resolve against — keep the pending focus instead of
        // discarding it against the empty sample; the expiry and identity checks above still drop it.
        // v0.5 5.3 R5: the ordinary selection (connector dimming) resolves on the same beat; either change invalidates once.
        else if (gate.Active && (next != painted || nextSelected != selected))
        {
            painted = next;
            selected = nextSelected;
            GeometryRevision++;
        }
    }

    internal static Color32 Colour(MovementKind kind) => kind switch
    {
        MovementKind.PlayerCaravan => new(103, 255, 227, 255),
        MovementKind.NpcCaravan => new(200, 224, 255, 255),
        MovementKind.Merchants => new(255, 213, 82, 255),
        MovementKind.WarBand or MovementKind.Siege => new(255, 99, 82, 255),
        MovementKind.Bandits => new(255, 152, 74, 255),
        MovementKind.Visitors or MovementKind.Travellers => new(143, 239, 124, 255),
        MovementKind.Envoy => new(202, 158, 255, 255),
        MovementKind.Settlers => new(228, 246, 122, 255),
        MovementKind.Tribute => new(255, 191, 131, 255),
        >= MovementKind.Pods and <= MovementKind.OtherFlight => new(103, 205, 255, 255),
        _ => new(242, 242, 242, 255)
    };

    /// <summary>v0.4 M3 A7: player relation from faction kind only — one lookup per owner per sample, no world scan,
    /// no fog visibility call. Anything we cannot establish degrades to Unknown (no extra mark).</summary>
    internal static MovementRelation RelationOf(Faction owner)
    {
        if (owner == null || owner.Hidden || Faction.OfPlayer == null) return MovementRelation.Unknown;
        if (owner == Faction.OfPlayer) return MovementRelation.Friendly;
        return owner.RelationKindWith(Faction.OfPlayer) switch
        {
            FactionRelationKind.Hostile => MovementRelation.Hostile,
            FactionRelationKind.Ally => MovementRelation.Friendly,
            _ => MovementRelation.Unknown,
        };
    }

    internal void Reset()
    {
        removal = LivingWorldMod.RemovalRevision;
        epoch = new object();
        ShowDebug = false;
        world = null;
        component = null;
        sampled = default;
        nextSample = 0;
        emph = null;
        painted = -1;
        selected = -1;
        normal.Clear();
        diagnostics.Clear();
        sources.Clear();
        nextSources.Clear();
        objects.Clear();
        factions.Clear();
        caravanTiles.Clear();
        nearTiles.Clear();
        nearCandidate.Clear();
        nearHome = PlanetTile.Invalid;
        flightAnchors.Clear();
        tileGroups.Clear();
        Array.Clear(counts);
        Legend.Reset();
        Revision++;
        GeometryRevision++;
    }

    internal void SetDebug(bool value)
    {
        // Consume an old removal boundary before the user makes a fresh choice.
        if (removal != LivingWorldMod.RemovalRevision) Reset();
        value &= Prefs.DevMode && WorldOverlay.MovementMode;
        if (value == ShowDebug) return;
        ShowDebug = value;
        if (!value)
        {
            diagnostics.Clear();
            sources.Clear();
            nextSources.Clear();
        }
        sampled = default;
        Legend.Reset(releaseCapture: false);
        Revision++;
        GeometryRevision++;
    }

    internal MovementGate ReadGate(PlanetLayer layer, bool viewActive)
    {
        bool enabled = WorldOverlay.MovementMode;
        if (removal != LivingWorldMod.RemovalRevision || (world != null && (world != Find.World ||
            component != LivingWorldComponent.Instance || !enabled))) Reset();
        if (ShowDebug && (!Prefs.DevMode || !enabled)) SetDebug(false);
        if (!viewActive && sampled.Active)
        {
            sampled = default;
            Legend.Reset();
        }
        bool active = viewActive && enabled && layer != null && layer.Visible && LivingWorldComponent.Instance?.world == Find.World;
        return new(layer, active, DebugViewSettings.drawWorldObjects, ShowDebug, LivingWorldMod.Stored.mapDetail);
    }

    internal bool Current(in MovementGate gate) => gate.Active && sampled == gate && component == LivingWorldComponent.Instance
        && removal == LivingWorldMod.RemovalRevision && (!gate.Debug || Prefs.DevMode);

    internal bool Refresh(in MovementGate gate, double realTimeSeconds)
    {
        bool refreshed = RefreshCore(in gate, realTimeSeconds);
        UpdateEmphasis(in gate, realTimeSeconds);
        return refreshed;
    }

    private bool RefreshCore(in MovementGate gate, double realTimeSeconds)
    {
        if (!gate.Active)
        {
            if (sampled.Active) { sampled = default; Legend.Reset(); }
            return false;
        }
        if (Current(gate) && realTimeSeconds < nextSample && PublicGoalsCurrent()) return false;
        Collect(gate.Layer, gate.Debug, gate.DrawObjects);
        nextSample = realTimeSeconds + .1;
        return true;
    }

    // A cached connector can lose permission even while the clock is paused.
    private bool PublicGoalsCurrent()
    {
        for (int i = 0; i < normal.Rows.Count; i++)
        {
            if (!normal.Rows[i].Destination.Valid || normal.Links[i].Group is not WorldParty p) continue;
            var saved = normal.Links[i];
            if (p.phase != saved.Phase || p.Faction != saved.Owner || saved.Goal is not Settlement town
                || town.Tile != saved.GoalTile || town.Faction != saved.GoalOwner
                || (p.phase == PartyPhase.Returning ? p.originId : p.destinationId) != town.ID
                || !p.HasPublicGoal(town, objects.GetValueOrDefault(p.originId) as Settlement)) return false;
        }
        return true;
    }

    private void IndexWorld()
    {
        objects.Clear();
        factions.Clear();
        caravanTiles.Clear();
        foreach (var f in Find.FactionManager.AllFactionsListForReading)
            if (f != null && !factions.TryAdd(f.loadID, f)) factions[f.loadID] = null;
        foreach (var o in Find.WorldObjects.AllWorldObjects)
        {
            if (o == null || o.Destroyed) continue;
            if (!objects.TryAdd(o.ID, o)) objects[o.ID] = null;
            if (o is Caravan { IsPlayerControlled: true } && Invitations.TryTile(o.Tile, out _)) caravanTiles.Add(o.Tile);
        }
    }

    internal void Collect(PlanetLayer layer, bool includeDebug, bool drawWorldObjects)
    {
        try { CollectCore(layer, includeDebug, drawWorldObjects); }
        catch
        {
            // Neither half-written pass (including its append cursor) may survive.
            Reset();
            throw;
        }
    }

    private void CollectCore(PlanetLayer layer, bool includeDebug, bool drawWorldObjects)
    {
        includeDebug &= ShowDebug && Prefs.DevMode;
        drawWorldObjects &= DebugViewSettings.drawWorldObjects;
        var gate = new MovementGate(layer, true, drawWorldObjects, includeDebug, LivingWorldMod.Stored.mapDetail);
        bool changed = sampled != gate, geometry = changed;
        if (changed) Legend.Reset(releaseCapture: false);
        world = Find.World;
        component = LivingWorldComponent.Instance;
        Samples++;
        Array.Clear(counts);
        IconFactor = 1;
        IndexWorld();
        PruneFlightAnchors(); // C7: dead flights leave the anchor cache at the next sample, not at a Reset
        foreach (var o in Find.WorldObjects.AllWorldObjects)
        {
            if (o is not (WorldParty or Caravan or TravellingTransporters or Gravship) || objects.GetValueOrDefault(o.ID) != o
                || !o.Spawned || o.Destroyed) continue;
            if (Invitations.TryTile(o.Tile, out var assigned) && assigned != layer) continue;
            bool located = Position(o, layer, out var pos);
            if (!located && !includeDebug) continue;
            if (located) IconFactor = Math.Max(IconFactor, o.def.expandingIconDrawSize);
            Describe(o, layer, located, pos, out var row, out var link, out var extra);
            // One public sample (fix 06/G2): every located group enters the sample and the counts under every
            // map-detail choice — colony focus limits only the extra connector mark, at draw time.
            if (located && drawWorldObjects)
            {
                normal.Add(row, link);
                counts[(int)row.Kind]++;
            }
            if (includeDebug)
            {
                if (!drawWorldObjects && located) extra |= MovementDetail.Suppressed;
                if (!located) extra |= MovementDetail.Unlocated;
                var intent = located && !row.Destination.Valid && link.GoalTile.Valid && link.GoalTile != o.Tile
                    && (extra & (MovementDetail.Finishing | MovementDetail.UnknownKind)) == 0 ? link.GoalTile : PlanetTile.Invalid;
                if (intent.Valid) extra |= MovementDetail.Intent;
                if (extra != 0) diagnostics.Add(row with { Destination = intent, Detail = extra }, link);
            }
        }
        if (includeDebug)
        {
            foreach (var r in component.revenge)
                if (r != null) Pending(r, MovementKind.PendingRevenge, r.queued ? MovementStatus.HandedOff : MovementStatus.PendingCheck,
                    r.homeId, r.factionId, r.fireTicks, layer);
            if (PendingShape(component.invitation))
            {
                var i = component.invitation;
                Pending(i, MovementKind.PendingInvitation, MovementStatus.Created, i.townId, i.factionId, i.createdTick, layer);
            }
            foreach (var r in component.refugees)
                if (r != null) Pending(r, MovementKind.PendingRefugees, MovementStatus.QuestCheck, -1, -1, r.fireTicks, layer, r.fromName);
        }
        // Fix round 2 N5: the near set is built from the rows this sample commits (after Commit), so the first sample
        // after a Reset or a mode switch sees them; a change of the set or of the home tile is a geometry change (the
        // connector key does not otherwise cover it, and paused positions never rebuild the geometry on their own).
        (sources, nextSources) = (nextSources, sources);
        nextSources.Clear();
        normal.Commit(ref changed, ref geometry, false);
        diagnostics.Commit(ref changed, ref geometry, true);
        RebuildNearTiles(ref geometry);
        RebuildTileGroups();
        sampled = gate;
        if (changed) Revision++;
        if (geometry) GeometryRevision++;
    }

    private bool Known(Faction f) => f != null && factions.GetValueOrDefault(f.loadID) == f;
    private static MovementKind KindOf(WorldParty p)
    {
        var k = p.kind;
        if (k == null) return MovementKind.OtherParty;
        if (k == LWPartyDefOf.LW_Merchants) return MovementKind.Merchants;
        if (k == LWPartyDefOf.LW_WarBand) return Camps.IsCamp(p) ? MovementKind.Bandits : MovementKind.WarBand;
        if (k == LWPartyDefOf.LW_Visitors || k == LWPartyDefOf.LW_KinCollection) return MovementKind.Visitors;
        if (k == LWPartyDefOf.LW_Envoy) return MovementKind.Envoy;
        if (k == LWPartyDefOf.LW_Settlers) return MovementKind.Settlers;
        if (k == LWPartyDefOf.LW_Tribute) return MovementKind.Tribute;
        return MovementKind.OtherParty;
    }

    private MovementStatus Status(WorldParty p, bool outbound, ref MovementKind kind, ref MovementDetail detail)
    {
        if (p.MovementCleanupPending || kind == MovementKind.OtherParty)
        {
            detail |= p.MovementCleanupPending ? MovementDetail.Finishing : MovementDetail.UnknownKind;
            return MovementStatus.Present;
        }
        if (p.Besieging) { kind = MovementKind.Siege; return MovementStatus.Besieging; }
        if (p.Camping) { kind = MovementKind.Bandits; return MovementStatus.Camped; }
        if (p.Holding || p.courier?.stage is TripStage.Collecting or TripStage.Gathering or TripStage.Stopping)
            return MovementStatus.Holding;
        if (outbound && kind == MovementKind.Envoy && p.Faction == Faction.OfPlayer && p.lw_abroadSince >= 0) return MovementStatus.Staying;
        if (kind == MovementKind.Merchants && p.MovementWaitRecorded && Invitations.TryTile(p.Tile, out _) && caravanTiles.Contains(p.Tile)) return MovementStatus.AtCaravan;
        if (p.MovementNeedsPath) detail |= MovementDetail.PathNotComputed;
        if (outbound && Camps.IsClearing(p)) detail |= MovementDetail.Clearing;
        return outbound ? MovementStatus.Outbound : MovementStatus.Returning;
    }

    private void Describe(WorldObject o, PlanetLayer layer, bool located, Vector3 position,
        out MovementEntry row, out Binding link, out MovementDetail detail)
    {
        MovementKind kind;
        MovementStatus status;
        var owner = o.Faction;
        var destination = PlanetTile.Invalid;
        var target = PlanetTile.Invalid;
        WorldObject goal = null;
        int goalId = -1;
        detail = owner != null && (!Known(owner) || owner.Hidden) ? MovementDetail.HiddenFaction : 0;
        var party = o as WorldParty;
        if (party != null)
        {
            kind = KindOf(party);
            bool returning = party.phase == PartyPhase.Returning;
            bool outbound = party.phase == PartyPhase.Outbound;
            status = outbound || returning ? Status(party, outbound, ref kind, ref detail) : MovementStatus.Present;
            goalId = returning ? party.originId : outbound ? party.destinationId : -1;
            if (goalId >= 0)
            {
                goal = objects.GetValueOrDefault(goalId);
                if (returning && goal is not Settlement) goal = null;
                if (goal != null) target = goal.Tile;
            }
            else if (outbound) target = party.destinationTile;
            if (!Invitations.TryTile(target, out var assigned) || assigned != layer) target = PlanetTile.Invalid;
            // Do not infer a public destination from a private plan, even when it happens to point at a town.
            if (located && target.Valid && target != party.Tile
                && status is MovementStatus.Outbound or MovementStatus.Returning or MovementStatus.Besieging
                && goal is Settlement { HasName:true, Spawned:true } town && Known(town.Faction) && !town.Faction.Hidden
                && Known(owner) && !owner.Hidden
                && party.HasPublicGoal(town, objects.GetValueOrDefault(party.originId) as Settlement))
            {
                destination = target;
                if (kind == MovementKind.Visitors && party.lw_npcVisit && !returning) kind = MovementKind.Travellers;
            }
        }
        else if (o is Caravan c)
        {
            kind = c.IsPlayerControlled ? MovementKind.PlayerCaravan : MovementKind.NpcCaravan;
            bool moving = c.pather?.Moving == true;
            status = !c.IsPlayerControlled ? MovementStatus.Present : !moving ? MovementStatus.Idle
                : c.pather.Paused ? MovementStatus.Paused : MovementStatus.AssignedDestination;
            if (moving && Invitations.TryTile(c.pather.Destination, out var assigned) && assigned == layer)
            {
                target = c.pather.Destination;
                if (located && c.IsPlayerControlled && target != c.Tile) destination = target;
            }
        }
        else
        {
            kind = o is Gravship ? MovementKind.Gravship : o.def.defName switch
            {
                "TravellingTransporters" => MovementKind.Pods,
                "TravelingShuttle" => MovementKind.ImperialShuttle,
                "PassengerShuttle" => MovementKind.PassengerShuttle,
                _ => MovementKind.OtherFlight
            };
            status = MovementStatus.Airborne;
            if (located) target = o is Gravship ship ? ship.destinationTile : ((TravellingTransporters)o).destinationTile;
        }
        link = new(o, o.ID, owner, owner?.loadID ?? -1, goal, goalId, goal?.Faction, goal?.Faction?.loadID ?? -1, target,
            null, status, -1, party?.kind, party?.mission ?? 0, party?.phase ?? default);
        PlanetTile anchor = located ? o.Tile : PlanetTile.Invalid;
        // N13: a flight's marker interpolates away from its launch tile while the object still reports it; the
        // row anchors at the tile under its PUBLIC position, so grouping, counting and the cycle agree on where
        // the flight visibly is (a launch group can never count a distant flight as "on this tile").
        if (anchor.Valid && o is TravellingTransporters or Gravship) anchor = NearestTile(layer, position, o);
        row = new(kind, status, 0, anchor, destination, position, -1, null, RelationOf(owner));
    }

    // v0.5 review R7: the tile under a flight's public position (vanilla exposes no position→tile). The old code
    // scanned every tile centre of the layer per located flight per sample — and again per cycle candidate. The
    // climb now walks the layer's hex neighbours from the flight's last resolved tile (temporal coherence), so a
    // sample costs the neighbourhood, not the planet; the cached anchor also keeps LiveTile's recheck consistent
    // with the row's anchor. The full bounded scan remains the fallback when no seed resolves, the neighbour list
    // is empty, or the climb hits its step cap.
    private const int NearestClimbSteps = 96;
    private readonly Dictionary<WorldObject, PlanetTile> flightAnchors = new(ReferenceEqualityComparer.Instance);
    // v0.5 review C7: the cache must not outlive its flights. Reset runs only on a removal revision, a component
    // change or the overlay being disabled, so a long session of pod launches would otherwise keep every WorldObject
    // ever sampled — landed and destroyed ones included, with their emptied containers — alive here. Each collect
    // prunes the keys that are Destroyed or no longer Spawned, the way RebuildTileGroups prunes stale tiles.
    private readonly List<WorldObject> prunedAnchors = new();

    private void PruneFlightAnchors()
    {
        prunedAnchors.Clear();
        foreach (var key in flightAnchors.Keys)
            if (key is null || key.Destroyed || !key.Spawned) prunedAnchors.Add(key);
        for (int i = 0; i < prunedAnchors.Count; i++) flightAnchors.Remove(prunedAnchors[i]);
    }

    private PlanetTile NearestTile(PlanetLayer layer, Vector3 position, WorldObject flight)
    {
        // A cache miss must not read as default(PlanetTile) (tile 0 is a valid, arbitrary seed): take the
        // reported tile instead, and cache EVERY resolved anchor so the next sample climbs from it.
        PlanetTile seed = flightAnchors.TryGetValue(flight, out var cached) ? cached : PlanetTile.Invalid;
        if (!UsableSeed(layer, seed)) seed = flight.Tile; // Position proved the reported tile on this layer for located objects
        if (!UsableSeed(layer, seed)) return Cache(flight, FullScan(layer, position));
        var offsets = layer.UnsafeTileIDToNeighbors_offsets;
        var values = layer.UnsafeTileIDToNeighbors_values;
        if (!offsets.IsCreated || !values.IsCreated) return Cache(flight, FullScan(layer, position));
        int cur = seed.tileId;
        float best = (layer.GetTileCenter(cur) - position).sqrMagnitude;
        for (int step = 0; step < NearestClimbSteps; step++)
        {
            int start = offsets[cur];
            int end = cur + 1 < offsets.Length ? offsets[cur + 1] : values.Length;
            if (start == end) return Cache(flight, FullScan(layer, position)); // no neighbour data: the bounded scan decides
            int next = -1;
            float nd = best;
            for (int k = start; k < end; k++)
            {
                int n = values[k].tileId;
                float d = (layer.GetTileCenter(n) - position).sqrMagnitude;
                if (d < nd) { nd = d; next = n; }
            }
            if (next < 0) return Cache(flight, new PlanetTile(cur, layer));
            cur = next;
            best = nd;
        }
        return Cache(flight, FullScan(layer, position)); // the climb ran out of steps: the bounded scan decides
    }

    private PlanetTile Cache(WorldObject flight, PlanetTile anchor)
    {
        flightAnchors[flight] = anchor;
        return anchor;
    }

    private static bool UsableSeed(PlanetLayer layer, PlanetTile seed) =>
        seed.Valid && seed.Layer == layer && (uint)seed.tileId < layer.TilesCount;

    /// <summary>The bounded fallback: the old struct-only scan over the layer's tile ids; no allocation.</summary>
    private static PlanetTile FullScan(PlanetLayer layer, Vector3 position)
    {
        int bestID = -1;
        float best = float.MaxValue;
        for (int tileID = 0; tileID < layer.TilesCount; tileID++)
        {
            float d = (layer.GetTileCenter(tileID) - position).sqrMagnitude;
            if (d < best) { best = d; bestID = tileID; }
        }
        return bestID < 0 ? PlanetTile.Invalid : new PlanetTile(bestID, layer);
    }

    private static bool PendingShape(Invitation i) => i is { state: InviteState.Pending, partyId: -1, mapParentId: -1,
        dispatchedTick: -1, worker: InviteWorker.None };

    private void Pending(object record, MovementKind kind, MovementStatus status, int id, int ownerId, int tick, PlanetLayer layer, string name = null)
    {
        var town = objects.GetValueOrDefault(id) as Settlement;
        var owner = factions.GetValueOrDefault(ownerId);
        if (!sources.TryGetValue(record, out var original)) original = (town, owner);
        nextSources[record] = original;
        PlanetTile anchor = PlanetTile.Invalid;
        Vector3 position = Vector3.zero;
        if (town != null && owner != null && town.Faction == owner && original == (town, owner)
            && Invitations.TryTile(town.Tile, out var on))
        {
            if (on != layer) return;
            position = layer.Origin + layer.GetTileCenter(town.Tile);
            if (Usable(position)) anchor = town.Tile;
        }
        diagnostics.Add(new(kind, status, anchor.Valid ? 0 : MovementDetail.Unlocated, anchor, PlanetTile.Invalid, position,
            tick, name ?? (anchor.Valid && town.HasName ? town.Name : null)),
            new(null, id, owner, ownerId, town, id, owner, ownerId, anchor, record, status, tick, null, 0, default));
    }

    internal static bool Usable(Vector3 v) => float.IsFinite(v.sqrMagnitude) && v.sqrMagnitude > 1e-8f;
    private static bool Position(WorldObject o, PlanetLayer layer, out Vector3 position)
    {
        position = Vector3.zero;
        if (!Invitations.TryTile(o.Tile, out var actual) || actual != layer) return false;
        if (o is WorldParty p) return p.TryMovementPosition(out position);
        if (o is Caravan c)
        {
            position = c.tweener?.TweenedPos ?? Vector3.zero;
            return Usable(position);
        }
        return TryFlightPosition(o, layer, out position);
    }

    private static class Flight<T> where T : WorldObject
    {
        internal static readonly AccessTools.FieldRef<T, PlanetTile> Start;
        internal static readonly AccessTools.FieldRef<T, float> Fraction;
        static Flight()
        {
            try
            {
                Start = AccessTools.FieldRefAccess<T, PlanetTile>("initialTile");
                Fraction = AccessTools.FieldRefAccess<T, float>("traveledPct");
            }
            catch (Exception) { } // A changed private field makes only this class unlocatable.
        }
    }

    internal static bool TryFlightPosition(WorldObject flight, PlanetLayer layer, out Vector3 position)
    {
        position = Vector3.zero;
        if (flight == null || !Invitations.TryTile(flight.Tile, out var actual) || layer != actual) return false;
        PlanetTile from, to;
        float t;
        if (flight is Gravship ship && Flight<Gravship>.Start != null && Flight<Gravship>.Fraction != null)
            (from, to, t) = (Flight<Gravship>.Start(ship), ship.destinationTile, Flight<Gravship>.Fraction(ship));
        else if (flight is TravellingTransporters pods && Flight<TravellingTransporters>.Start != null && Flight<TravellingTransporters>.Fraction != null)
            (from, to, t) = (Flight<TravellingTransporters>.Start(pods), pods.destinationTile, Flight<TravellingTransporters>.Fraction(pods));
        else return false;
        if (!Invitations.TryTile(from, out actual) || actual != layer || !Invitations.TryTile(to, out actual) || actual != layer
            || !float.IsFinite(t) || t < 0 || t > 1) return false;
        // Match vanilla flight DrawPos. Surface and Orbit both have zero Origin in 1.7.
        position = Vector3.Slerp(layer.GetTileCenter(from), layer.GetTileCenter(to), t);
        return Usable(position);
    }

    internal MovementClick ClickAt(bool debug, int index) => new(epoch, Revision, debug, index);

    // v0.5 5.3 A6: one grouping pass per sample over the public rows — a tile dictionary rebuilt while the pass
    // commits, indices into Entries in paint order. No quadratic screen solver, no second tracker.
    private readonly Dictionary<PlanetTile, List<int>> tileGroups = new();
    // N8: keys are pruned per sample — a tile nobody anchors at any more leaves the dictionary, so a long session
    // neither walks nor keeps every tile ever occupied. The scratch lists are reused fields: no allocation.
    private readonly List<PlanetTile> knownTiles = new();
    private readonly HashSet<PlanetTile> touchedTiles = new();

    /// <summary>The public entries anchored at <paramref name="anchor"/> in paint order; empty when the tile has no group.</summary>
    internal IReadOnlyList<int> EntriesAt(PlanetTile anchor) =>
        anchor.Valid && tileGroups.TryGetValue(anchor, out var list) ? list : Array.Empty<int>();

    /// <summary>How many public groups share <paramref name="anchor"/>; 0 when it has none.</summary>
    internal int CountAt(PlanetTile anchor) => anchor.Valid && tileGroups.TryGetValue(anchor, out var list) ? list.Count : 0;

    private void RebuildTileGroups()
    {
        // R11: reuse the tile lists — an unchanged sample clears and refills the same buffers (no allocation);
        // only a tile never seen before allocates. N8: keys left empty by the sample are removed again.
        knownTiles.Clear();
        touchedTiles.Clear();
        foreach (var pair in tileGroups)
        {
            pair.Value.Clear();
            knownTiles.Add(pair.Key);
        }
        for (int i = 0; i < normal.Rows.Count; i++)
        {
            var anchor = normal.Rows[i].Anchor;
            if (!anchor.Valid) continue;
            touchedTiles.Add(anchor);
            if (!tileGroups.TryGetValue(anchor, out var list)) tileGroups[anchor] = list = new();
            list.Add(i);
        }
        for (int i = knownTiles.Count - 1; i >= 0; i--)
            if (!touchedTiles.Contains(knownTiles[i])) tileGroups.Remove(knownTiles[i]);
    }

    // v0.5 5.3 A9: cycle to the next public group on the same tile. The click re-checks epoch + Revision + gate
    // exactly like TryResolve, and the next group must resolve live before its click is handed back.
    internal bool TryCycle(in MovementClick click, out MovementClick next)
    {
        next = default;
        return TryCycle(click, ReadGate(PlanetLayer.Selected, WorldDrawLayer_LWMovement.ViewActive), out next);
    }

    internal bool TryCycle(in MovementClick click, in MovementGate gate, out MovementClick next)
    {
        next = default;
        if (click.Debug) return false; // cycling rides the public list only (EntriesAt indexes Entries)
        if (!TryResolve(click, gate, out _) || (uint)click.Index >= normal.Rows.Count) return false;
        var anchor = normal.Rows[click.Index].Anchor;
        if (!anchor.Valid || !tileGroups.TryGetValue(anchor, out var list) || list.Count < 2) return false;
        int at = list.IndexOf(click.Index);
        if (at < 0) return false;
        // R6: both live anchors must still be the sampled tile — a group that crossed tiles since the sample is
        // no longer in this group, on either end of the cycle. N13: a flight's live anchor is the tile under its
        // public position, matching the anchor its row was composed with.
        if (LiveTile(normal.Links[click.Index].Group, gate.Layer) != anchor) return false;
        // N1: every row kind the legend counts cycles alike (caravans, flights, parties); a candidate that no
        // longer resolves or left the tile since the sample is skipped, up to the whole group — one dead row
        // never stalls the cycle.
        for (int step = 1; step < list.Count; step++)
        {
            var candidate = ClickAt(false, list[(at + step) % list.Count]);
            if (TryResolve(candidate, gate, out _) && LiveTile(normal.Links[candidate.Index].Group, gate.Layer) == anchor)
            {
                next = candidate;
                return true;
            }
        }
        return false;
    }

    private PlanetTile LiveTile(WorldObject group, PlanetLayer layer) =>
        group is { Destroyed: false }
            ? group is TravellingTransporters or Gravship && TryFlightPosition(group, layer, out var position)
                ? NearestTile(layer, position, group)
                : group.Tile
            : PlanetTile.Invalid;

    /// <summary>R1/N1/N11: the group the player's cycle control moves to from the PAINTED row — any row kind the
    /// legend counts (a caravan, a flight, a party alike) — or null. N11: the caller passes the painted hit
    /// handle (epoch, revision and index exactly as painted); the live single selection must still be that row's
    /// group and the painted anchor must still be the group's live tile, so a refresh between paint and input
    /// can never silently cycle a different selection or revision.</summary>
    internal WorldObject CyclePainted(in MovementClick painted) =>
        CyclePainted(painted, ReadGate(PlanetLayer.Selected, WorldDrawLayer_LWMovement.ViewActive));

    /// <summary>The test-facing overload: the same checks against an explicit (forced-active) gate.</summary>
    internal WorldObject CyclePainted(in MovementClick painted, in MovementGate gate)
    {
        if (painted.Debug || (uint)painted.Index >= normal.Rows.Count) return null;
        if (!TryResolve(painted, gate, out _)) return null;
        if (Find.WorldSelector?.SingleSelectedObject is not { } sel || normal.Links[painted.Index].Group != sel) return null;
        if (normal.Rows[painted.Index].Anchor != LiveTile(sel, gate.Layer)) return null;
        return TryCycle(painted, gate, out var next) ? normal.Links[next.Index].Group : null;
    }

    internal bool TryResolve(in MovementClick click, in MovementGate gate, out Vector3 position)
    {
        position = Vector3.zero;
        var live = ReadGate(gate.Layer, gate.Active);
        if (click.Epoch != epoch || click.Revision != Revision || live != gate || !Current(live) ||
            !(click.Debug ? live.Debug : live.DrawObjects)) return false;
        var pass = click.Debug ? diagnostics : normal;
        if ((uint)click.Index >= pass.Rows.Count || !pass.Rows[click.Index].Anchor.Valid) return false;
        var saved = pass.Links[click.Index];
        IndexWorld();
        if (saved.Owner != null && !Known(saved.Owner) || saved.GoalOwner != null && !Known(saved.GoalOwner)) return false;
        if (saved.Group is { } group)
        {
            if (objects.GetValueOrDefault(saved.Id) != group || !group.Spawned || !Position(group, gate.Layer, out var current)) return false;
            Describe(group, gate.Layer, true, current, out var row, out var link, out _);
            var painted = pass.Rows[click.Index];
            if (saved != link || row.Kind != painted.Kind || !click.Debug && row.Destination != painted.Destination) return false;
            position = current;
            return true;
        }
        if (saved.Goal is not Settlement town || objects.GetValueOrDefault(saved.Id) != town || town.Faction != saved.Owner
            || !Invitations.TryTile(town.Tile, out var layer) || layer != gate.Layer || saved.GoalTile != town.Tile) return false;
        bool valid = saved.Record switch
        {
            PendingRevenge r => component.revenge.Contains(r) && r.homeId == saved.Id && r.factionId == saved.OwnerId &&
                r.fireTicks == saved.Tick && r.queued == (saved.Status == MovementStatus.HandedOff),
            Invitation i => component.invitation == i && PendingShape(i) && i.townId == saved.Id &&
                i.factionId == saved.OwnerId && i.createdTick == saved.Tick,
            _ => false
        };
        if (!valid) return false;
        position = layer.Origin + layer.GetTileCenter(town.Tile);
        return Usable(position);
    }

    internal bool TryJump(in MovementClick click)
    {
        var gate = ReadGate(PlanetLayer.Selected, WorldDrawLayer_LWMovement.ViewActive);
        if (!Find.WorldInterface.everReset || !TryResolve(click, gate, out var pos)) return false;
        Find.WorldCameraDriver.JumpTo(pos - gate.Layer.Origin);
        return true;
    }
}
