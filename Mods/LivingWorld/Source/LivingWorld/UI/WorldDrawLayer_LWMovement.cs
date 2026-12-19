using System;
using System.Collections;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld;

internal readonly record struct MovementScale(int Bucket, float UnitsPerUiPoint, float IconFactor);
internal readonly record struct MovementBatch(bool Debug, int FirstVertex, int FirstIndex, int Vertices, int Indices);
internal readonly record struct MovementRange(bool Debug, int Row, int Batch, int FirstVertex, int MarkerVertices, int DashCount, int DotVertices);

/// <summary>World-space buffers. Each range stays in one batch and its indices are local to that mesh.</summary>
internal sealed class MovementGeometry
{
    internal readonly List<Vector3> Vertices = new();
    internal readonly List<Color32> Colours = new();
    internal readonly List<int> Triangles = new();
    internal readonly List<MovementBatch> Batches = new();
    internal readonly List<MovementRange> Ranges = new();
    internal int PublicBatches { get; private set; }
    internal long Builds { get; private set; }
    private MovementOverlay built;
    private MovementGate gate;
    private MovementScale scale;
    private long revision;
    private int first, firstIndex;
    private float radius, tile, unit;
    private Vector3 origin;
    private static readonly Color32 Outline = new(25, 28, 36, 245), DebugColour = new(255, 117, 230, 255);
    // v0.4 M3 A7/D2: outline geometry per player relation and live siege — equal kind fill, distinct rim.
    // Unknown relation keeps Outline, so an unreadable fog provider degrades to today's look (no extra mark).
    internal static readonly Color32 HostileRim = new(172, 38, 32, 255),
        FriendlyRim = new(38, 132, 66, 255), SiegeRim = new(120, 26, 24, 255);
    private static readonly Vector2[] circle = Circle();

    private static Vector2[] Circle()
    {
        var result = new Vector2[12];
        for (int i = 0; i < result.Length; i++)
        {
            float a = i * MathF.PI / 6;
            result[i] = new(MathF.Cos(a), MathF.Sin(a));
        }
        return result;
    }

    internal void Invalidate()
    {
        built = null;
        gate = default;
        Vertices.Clear();
        Colours.Clear();
        Triangles.Clear();
        Batches.Clear();
        PublicBatches = 0;
        Ranges.Clear();
    }

    internal bool CanSubmit(int batch, in MovementGate live) =>
        built != null && gate == live && built.Current(live) && revision == built.GeometryRevision &&
        (uint)batch < Batches.Count && Batches[batch].Vertices > 0 && (Batches[batch].Debug ? live.Debug : live.DrawObjects);

    internal bool BuildIfChanged(MovementOverlay snapshot, in MovementGate current, in MovementScale size)
    {
        if (!snapshot.Current(current)) { Invalidate(); return false; }
        if (built == snapshot && revision == snapshot.GeometryRevision && gate == current && scale == size) return false;
        Invalidate();
        gate = current;
        scale = size;
        unit = size.UnitsPerUiPoint;
        tile = current.Layer.AverageTileSize;
        origin = current.Layer.Origin;
        radius = current.Layer.Radius + .22f;
        first = firstIndex = 0;
        // v0.4 4.6 C1: the current public index goes into the public pass only (−1 for the debug pass).
        if (current.DrawObjects) BuildPass(snapshot.Entries, snapshot, false, snapshot.PaintedIndex);
        PublicBatches = Batches.Count;
        if (current.Debug) BuildPass(snapshot.DebugEntries, snapshot, true, -1);
        built = snapshot;
        revision = snapshot.GeometryRevision;
        Builds++;
        return true;
    }

    private void Finish(bool debug)
    {
        if (Vertices.Count == first) return;
        Batches.Add(new(debug, first, firstIndex, Vertices.Count - first, Triangles.Count - firstIndex));
        first = Vertices.Count;
        firstIndex = Triangles.Count;
    }

    private void BuildPass(IReadOnlyList<MovementEntry> rows, MovementOverlay snapshot, bool debug, int emphasised)
    {
        // G9: the Quiet preset limits the extra connector lines; rings, labels and totals stay.
        // Fix 06/G2: colony focus keeps one public sample — it limits only the extra connector mark, kept for a
        // public obligation or a public goal near the colony home (MovementOverlay.ColonyKeepsExtra).
        bool quiet = !debug && gate.Detail == MapDetailLevel.Quiet;
        bool colony = !debug && gate.Detail == MapDetailLevel.ColonyFocused;
        for (int i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            if (!row.Anchor.Valid || !MovementOverlay.Usable(row.Position)) continue;
            bool marker = !debug || row.Kind >= MovementKind.PendingRevenge || (row.Detail & MovementDetail.Suppressed) != 0;
            bool line = row.Destination.Valid && !quiet && (!colony || snapshot.ColonyKeepsExtra(row));
            if (!marker && !line) continue;
            if (Vertices.Count - first + (marker ? 48 : 0) + (line ? 100 : 0) > 40000) Finish(debug);
            int start = Vertices.Count;
            var colour = debug ? DebugColour : MovementOverlay.Colour(row.Kind);
            var normal = (row.Position - origin).normalized;
            if (marker) Ring(normal, row, colour, debug, i == emphasised);
            int ring = Vertices.Count - start;
            int dashes = line ? Connector(normal, gate.Layer.GetTileCenter(row.Destination).normalized, colour, debug) : 0;
            Ranges.Add(new(debug, i, Batches.Count, start, ring, dashes, line ? 4 : 0));
        }
        Finish(debug);
    }

    private static Vector3 Tangent(Vector3 n) => Vector3.Cross(Math.Abs(n.y) < .95f ? Vector3.up : Vector3.right, n).normalized;
    private void Vertex(Vector3 point, Color32 colour)
    {
        Vertices.Add(point);
        Colours.Add(colour);
    }

    private void Quad(int a, int b, int c, int d)
    {
        Triangles.Add(a); Triangles.Add(b); Triangles.Add(c);
        Triangles.Add(a); Triangles.Add(c); Triangles.Add(d);
    }

    private void Ring(Vector3 normal, MovementEntry row, Color32 colour, bool debug, bool emphasised)
    {
        bool square = MovementOverlay.Stopped(row.Status) || debug;
        bool diamond = row.Status == MovementStatus.Airborne;
        // v0.4 B6: a static pennant (triangle) tells a returning leg from an outbound one; never a private home.
        bool pennant = !debug && !square && !diamond && row.Status == MovementStatus.Returning;
        int n = square || diamond ? 4 : pennant ? 3 : 12;
        float inner = Math.Min(Math.Max(.55f * tile, (21.214f * scale.IconFactor + 3f) * unit),
            Math.Max((21.214f * scale.IconFactor + 3f) * unit, 33f * unit)); // A2: cap the visual radius near the icon footprint; far zoom unchanged, hit areas untouched.
        float corner = n == 4 ? 1.414214f : 1.03528f;
        var rim = debug ? Outline : RimOf(row);
        var center = origin + normal * radius;
        var x = Tangent(normal);
        var y = Vector3.Cross(normal, x);
        int start = Vertices.Count - first;
        for (int i = 0; i < n; i++)
        {
            Vector2 v = circle[i * 12 / n];
            var dir = square ? x * (v.x - v.y) + y * (v.y + v.x) : (x * v.x + y * v.y) * corner;
            var p = center + dir * inner;
            var delta = dir * unit;
            Vertex(p, rim);
            Vertex(p + delta, colour);
            // v0.4 4.6 C1: the brief emphasis widens only the kind-colour band (outer offsets 3.5/4.5 → 6/7); shape, counts and connectors stay.
            Vertex(p + (emphasised ? 6f : 3.5f) * delta, colour);
            Vertex(p + (emphasised ? 7f : 4.5f) * delta, rim);
            int a = start + i * 4, b = start + (i + 1) % n * 4;
            for (int k = 0; k < 3; k++) Quad(a + k, a + k + 1, b + k + 1, b + k);
        }
    }

    // v0.4 M3: the siege rim marks a live siege (D2); relation rims mark the player's stance (A7).
    private static Color32 RimOf(MovementEntry row) =>
        row.Status == MovementStatus.Besieging ? SiegeRim :
        row.Relation switch
        {
            MovementRelation.Hostile => HostileRim,
            MovementRelation.Friendly => FriendlyRim,
            _ => Outline,
        };

    private int Connector(Vector3 from, Vector3 to, Color32 colour, bool debug)
    {
        var axis = Vector3.Cross(from, to);
        float angle = MathF.Atan2(axis.magnitude, Vector3.Dot(from, to));
        axis = axis.sqrMagnitude < 1e-10f ? Tangent(from) : axis.normalized;
        var along = Vector3.Cross(axis, from);
        int count = Math.Clamp((int)MathF.Ceiling(angle * radius / (tile * 1.5f)), 1, 24);
        float step = angle / count, end = step * (debug ? .24f : .63f);
        var half = axis * unit * (debug ? 1.35f : 1f);
        Vector3 Point(float a) => origin + (from * MathF.Cos(a) + along * MathF.Sin(a)) * radius;
        for (int i = 0; i < count; i++)
        {
            int v = Vertices.Count - first;
            var a = Point(i * step);
            var b = Point(i * step + end);
            Vertex(a - half, colour);
            Vertex(b - half, colour);
            Vertex(b + half, colour);
            Vertex(a + half, colour);
            Quad(v, v + 1, v + 2, v + 3);
        }
        var center = origin + to * radius;
        var x = Tangent(to) * unit * 4;
        var y = Vector3.Cross(to, x);
        int dot = Vertices.Count - first;
        Vertex(center + x, colour);
        Vertex(center + y, colour);
        Vertex(center - x, colour);
        Vertex(center - y, colour);
        Quad(dot, dot + 1, dot + 2, dot + 3);
        return count;
    }

    // FinalizeMesh leaves its CPU lists intact. Compare exact local contents, even if
    // an earlier batch changed size and the range moved in the combined buffers.
    private static bool Same<T>(List<T> saved, List<T> buffer, int start, int count) where T : unmanaged =>
        saved.Count == count && MemoryMarshal.AsBytes(CollectionsMarshal.AsSpan(saved))
            .SequenceEqual(MemoryMarshal.AsBytes(CollectionsMarshal.AsSpan(buffer).Slice(start, count)));

    internal bool Matches(in MovementBatch b, List<Vector3> vertices, List<Color32> colours, List<int> indices) =>
        Same(vertices, Vertices, b.FirstVertex, b.Vertices) && Same(colours, Colours, b.FirstVertex, b.Vertices)
        && Same(indices, Triangles, b.FirstIndex, b.Indices);

    internal string GeometryProblem()
    {
        if (Colours.Count != Vertices.Count) return "colour count";
        foreach (var v in Vertices) if (!MovementOverlay.Usable(v)) return "nonfinite or zero vertex";
        foreach (var b in Batches)
        {
            if (b.Vertices > 40000 || b.Indices % 3 != 0) return "mesh size";
            for (int j = b.FirstIndex; j < b.FirstIndex + b.Indices; j += 3)
            {
                for (int k = 0; k < 3; k++) if ((uint)Triangles[j+k] >= b.Vertices) return "index outside mesh";
                var a = Vertices[b.FirstVertex + Triangles[j]];
                var c = Vertices[b.FirstVertex + Triangles[j+1]];
                var d = Vertices[b.FirstVertex + Triangles[j+2]];
                if (Vector3.Dot(Vector3.Cross(c - a, d - a), a - origin) <= 0) return $"inverted triangle {j}";
            }
        }
        foreach (var r in Ranges)
        {
            var b = Batches[r.Batch];
            if (b.Debug != r.Debug || r.DashCount > 24 || r.MarkerVertices > 48 || r.FirstVertex < b.FirstVertex ||
                r.FirstVertex + r.MarkerVertices + r.DashCount * 4 + r.DotVertices > b.FirstVertex + b.Vertices) return "invalid range";
        }
        return null;
    }
}

public sealed class WorldDrawLayer_LWMovement : WorldDrawLayer
{
    // Keep pass-local slots stable across changes in the other pass's batch count.
    // The base layer owns all mesh lifetimes via subMeshes.
    private readonly List<LayerSubMesh> ordinary = new(), diagnostics = new();
    internal MovementOverlay Snapshot { get; } = new();
    internal MovementGeometry Geometry { get; } = new();
    internal long Uploads { get; private set; }
    internal long DebugUploads { get; private set; }
    internal long PublicSubmissions { get; private set; }
    internal long DebugSubmissions { get; private set; }
    internal bool PublicDrawn { get; private set; }
    internal bool DebugDrawn { get; private set; }
    public override bool Visible => WorldOverlay.MovementMode && base.Visible;
    public override bool VisibleWhenLayerNotSelected => true;
    public override bool VisibleInBackground => false;
    public override bool ShouldRegenerate => false;
    public override Vector3 Position => Vector3.zero;
    internal static WorldDrawLayer_LWMovement ForCurrentWorld() => Find.WorldGrid?.Surface?.GetLayer<WorldDrawLayer_LWMovement>();
    internal static bool ViewActive => UnityData.IsInMainThread && Current.ProgramState == ProgramState.Playing &&
        Scribe.mode == LoadSaveMode.Inactive && !SimClock.InHistory && !LongEventHandler.AnyEventNowOrWaiting &&
        WorldRendererUtility.WorldSelected && Find.WorldCamera.gameObject.activeInHierarchy && PlanetLayer.Selected?.Visible == true;

    internal void ResetMovement()
    {
        Snapshot.Reset();
        Geometry.Invalidate();
        ClearMeshes();
    }

    private void ClearMeshes()
    {
        foreach (var mesh in subMeshes) mesh.Clear(MeshParts.All);
        PublicDrawn = DebugDrawn = false;
    }

    public override IEnumerable Regenerate()
    {
        Geometry.Invalidate();
        ClearMeshes();
        yield break;
    }

    private MovementScale Scale(PlanetLayer layer)
    {
        var camera = Find.WorldCamera;
        float depth = Math.Max(1f, (camera.transform.position - layer.Origin).magnitude - layer.Radius);
        int bucket = (int)MathF.Ceiling(MathF.Log(depth) / MathF.Log(1.05f));
        float units = MathF.Pow(1.05f, bucket) * 2 * MathF.Tan(camera.fieldOfView * Mathf.Deg2Rad / 2) / Math.Max(1, UI.screenHeight);
        return new(bucket, units, Snapshot.IconFactor * 1.35f);
    }

    public override void Render()
    {
        using var timing = Testing.UiTour.TimeMovement(gui: false);
        PublicDrawn = DebugDrawn = false;
        if (!UnityData.IsInMainThread || Current.ProgramState != ProgramState.Playing) return;
        if (!WorldOverlay.MovementMode)
        {
            if (Snapshot.ShowDebug || Snapshot.Entries.Count != 0 || Geometry.Batches.Count != 0) ResetMovement();
            return;
        }
        try
        {
            var gate = Snapshot.ReadGate(PlanetLayer.Selected, ViewActive && planetLayer == Find.WorldGrid.Surface);
            Snapshot.Refresh(gate, Time.realtimeSinceStartupAsDouble);
            if (!Snapshot.Current(gate)) return;
            if (Geometry.BuildIfChanged(Snapshot, gate, Scale(gate.Layer))) Upload();
            for (int i = 0; i < Geometry.Batches.Count; i++)
            {
                if (!Geometry.CanSubmit(i, Snapshot.ReadGate(PlanetLayer.Selected, ViewActive))) continue;
                var mesh = MeshFor(i);
                if (!mesh.finalized) continue;
                Graphics.DrawMesh(mesh.mesh, Vector3.zero, Quaternion.identity, mesh.material, RenderLayer, null, 0, null);
                if (Geometry.Batches[i].Debug) { DebugSubmissions++; DebugDrawn = true; }
                else { PublicSubmissions++; PublicDrawn = true; }
            }
        }
        catch (Exception e)
        {
            Geometry.Invalidate();
            ClearMeshes();
            LWLog.ErrorOnce($"Movement render failed: {e}", 0x4c574d56);
        }
    }

    private LayerSubMesh MeshFor(int i) => i < Geometry.PublicBatches ? ordinary[i] : diagnostics[i - Geometry.PublicBatches];

    private void Resize(List<LayerSubMesh> pass, int used)
    {
        while (pass.Count < used)
        {
            var mesh = new LayerSubMesh(new Mesh(), WorldDrawLayer_LWOverlayMarks.MarksMat);
            subMeshes.Add(mesh);
            pass.Add(mesh);
        }
        for (int i = used; i < pass.Count; i++)
            if (pass[i].finalized) pass[i].Clear(MeshParts.All);
    }

    private void Upload()
    {
        Resize(ordinary, Geometry.PublicBatches);
        Resize(diagnostics, Geometry.Batches.Count - Geometry.PublicBatches);
        for (int i = 0; i < Geometry.Batches.Count; i++)
        {
            var batch = Geometry.Batches[i];
            var mesh = MeshFor(i);
            if (mesh.finalized && Geometry.Matches(batch, mesh.verts, mesh.colors, mesh.tris)) continue;
            mesh.Clear(MeshParts.All);
            for (int j = batch.FirstVertex; j < batch.FirstVertex + batch.Vertices; j++)
            {
                mesh.verts.Add(Geometry.Vertices[j]);
                mesh.colors.Add(Geometry.Colours[j]);
            }
            for (int j = batch.FirstIndex; j < batch.FirstIndex + batch.Indices; j++) mesh.tris.Add(Geometry.Triangles[j]);
            mesh.FinalizeMesh(MeshParts.Verts | MeshParts.Tris | MeshParts.Colors);
            if (mesh.finalized) { Uploads++; if (batch.Debug) DebugUploads++; }
        }
    }
}
