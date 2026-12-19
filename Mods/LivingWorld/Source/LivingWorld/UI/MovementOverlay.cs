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
    /// the effective emphasis changes or expires, including between samples.</summary>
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
        if (drop)
        {
            emph = null;
            if (painted != -1) { painted = -1; GeometryRevision++; }
        }
        // Fix 20: an inactive gate carries no sample to resolve against — keep the pending focus instead of
        // discarding it against the empty sample; the expiry and identity checks above still drop it.
        else if (gate.Active && next != painted) { painted = next; GeometryRevision++; }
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
        row = new(kind, status, 0, located ? o.Tile : PlanetTile.Invalid, destination, position, -1, null, RelationOf(owner));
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
