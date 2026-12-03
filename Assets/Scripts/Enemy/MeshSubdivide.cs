// Turns a low-poly, hard-edged mesh into a dense, rounded, smooth-shaded copy, so a vertex field (BlobBody) has
// enough points to bend and the surface reads as soft goo instead of a faceted box.
//
// WHY: the stalker model (WatcherV2.obj) has ~220 vertices over 2.5 m, most of them in the legs. A swell wave sampled
// on so few points cannot bend the torso or the head, and flat quads with split (hard-edged) normals read as a rigid
// object however the vertices move.
//
// HOW, in order:
//   1. Weld: vertices closer than 1e-4 of the mesh size become one (importers split them along hard edges and UV
//      seams). The welded topology is what lets RecalculateNormals produce one normal per point: smooth shading, no
//      creases. At a UV seam the first corner's UV wins, which is fine for the untextured stalker skin.
//   2. Midpoint subdivision, DefaultLevels (2) times: every triangle becomes four, with ONE midpoint per edge (the
//      edge -> vertex map spans all submeshes), so the surface stays connected and watertight. Each level multiplies
//      the vertex count by ~4; levels are dropped until the result fits maxVertices (12000), so an already dense mesh
//      is only welded and smoothed.
//   3. Taubin smoothing after each level: an umbrella (Laplacian) step with lambda = 0.5, then an inflating step with
//      mu = -0.53. Plain Laplacian smoothing shrinks the body (a thin neck withers away); the pair is a low-pass filter
//      that rounds corners and edges and keeps the overall size. Smoothing the coarser level rounds the big box
//      corners, smoothing the finer one irons out the facets the midpoints leave: the body comes out melted and round.
//      Vertices on an open boundary are pinned so holes do not creep open.
// Submeshes are preserved (non-triangle submeshes are remapped, not refined) and UV0 is interpolated; tangents,
// colours and the other UV channels are dropped. Indices switch to 32-bit past 65535 vertices.
// Runs once per enemy at bind time and allocates freely; nothing here runs per frame.
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace Game.Enemy
{
    /// <summary>Weld, midpoint-subdivide and Taubin-smooth a mesh into a dense, rounded, smooth-shaded copy.</summary>
    public static class MeshSubdivide
    {
        /// <summary>Subdivision levels used when none is given (each multiplies the vertex count by about four).</summary>
        public const int DefaultLevels = 2;
        /// <summary>Taubin iterations (one shrinking step plus one inflating step) run after each subdivision level.</summary>
        public const int DefaultSmoothingPasses = 6;
        /// <summary>Vertex budget per mesh: subdivision levels are dropped until the result fits.</summary>
        public const int DefaultMaxVertices = 12000;

        const float WeldFraction = 1e-4f;
        const float TaubinLambda = 0.5f, TaubinMu = -0.53f;

        /// <summary>
        /// A new mesh: <paramref name="source"/> welded by position, subdivided up to <paramref name="levels"/> times
        /// (fewer when that would exceed <paramref name="maxVertices"/>) and smoothed with
        /// <paramref name="smoothingPasses"/> Taubin iterations after each level, with smooth normals and fresh bounds.
        /// The caller owns (and destroys) the result. Throws when the source is null or not readable.
        /// </summary>
        public static Mesh Refine(Mesh source, int levels = DefaultLevels, int smoothingPasses = DefaultSmoothingPasses,
                                  int maxVertices = DefaultMaxVertices)
        {
            if (source == null) throw new System.ArgumentNullException(nameof(source));
            if (!source.isReadable) throw new System.ArgumentException($"mesh '{source.name}' is not readable", nameof(source));

            Vector3[] sourceVertices = source.vertices;
            Vector2[] sourceUv = source.uv;
            float tolerance = Mathf.Max(source.bounds.size.magnitude * WeldFraction, 1e-6f);
            var positions = new List<Vector3>(sourceVertices.Length);
            int[] remap = Weld(sourceVertices, tolerance, positions);

            List<Vector2> uvs = null;
            if (sourceUv != null && sourceUv.Length > 0 && sourceUv.Length == sourceVertices.Length)
            {
                var welded = new Vector2[positions.Count];
                var seen = new bool[positions.Count];
                for (int i = 0; i < remap.Length; i++)
                {
                    int w = remap[i];
                    if (seen[w]) continue;
                    seen[w] = true;
                    welded[w] = sourceUv[i];
                }
                uvs = new List<Vector2>(welded);
            }

            int subMeshCount = source.subMeshCount;
            var triangles = new List<int>[subMeshCount];
            var topologies = new MeshTopology[subMeshCount];
            var otherIndices = new int[subMeshCount][];
            for (int s = 0; s < subMeshCount; s++)
            {
                topologies[s] = source.GetTopology(s);
                int[] indices = source.GetIndices(s);
                if (topologies[s] == MeshTopology.Triangles)
                {
                    var list = new List<int>(indices.Length);
                    for (int t = 0; t + 2 < indices.Length; t += 3)
                    {
                        int a = remap[indices[t]], b = remap[indices[t + 1]], c = remap[indices[t + 2]];
                        if (a == b || b == c || c == a) continue; // collapsed by the weld
                        list.Add(a); list.Add(b); list.Add(c);
                    }
                    triangles[s] = list;
                }
                else
                {
                    var remapped = new int[indices.Length];
                    for (int i = 0; i < indices.Length; i++) remapped[i] = remap[indices[i]];
                    otherIndices[s] = remapped;
                }
            }

            int affordable = AffordableLevels(positions.Count, triangles, Mathf.Max(0, levels), maxVertices);
            if (affordable == 0) Smooth(positions, triangles, smoothingPasses);
            for (int level = 0; level < affordable; level++)
            {
                Split(positions, uvs, triangles);
                Smooth(positions, triangles, smoothingPasses);
            }

            var mesh = new Mesh { name = source.name + " (refined)" };
            mesh.indexFormat = positions.Count > 65535 ? IndexFormat.UInt32 : IndexFormat.UInt16;
            mesh.SetVertices(positions);
            if (uvs != null) mesh.SetUVs(0, uvs);
            mesh.subMeshCount = subMeshCount;
            for (int s = 0; s < subMeshCount; s++)
            {
                if (triangles[s] != null) mesh.SetTriangles(triangles[s], s, false);
                else mesh.SetIndices(otherIndices[s], topologies[s], s, false);
            }
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            return mesh;
        }

        /// <summary>
        /// Merges vertices within <paramref name="tolerance"/> of each other (a grid of tolerance-sized cells, searching
        /// the 27 around each point). Fills <paramref name="positions"/> with the welded points and returns, for every
        /// source vertex, the index of its welded point.
        /// </summary>
        static int[] Weld(Vector3[] vertices, float tolerance, List<Vector3> positions)
        {
            var remap = new int[vertices.Length];
            var cells = new Dictionary<Vector3Int, List<int>>(vertices.Length);
            float inverse = 1f / tolerance, toleranceSquared = tolerance * tolerance;
            for (int i = 0; i < vertices.Length; i++)
            {
                Vector3 v = vertices[i];
                var cell = new Vector3Int(Mathf.FloorToInt(v.x * inverse), Mathf.FloorToInt(v.y * inverse),
                                          Mathf.FloorToInt(v.z * inverse));
                int found = FindNear(cells, positions, cell, v, toleranceSquared);
                if (found < 0)
                {
                    found = positions.Count;
                    positions.Add(v);
                    // Every welded point goes in its cell's bucket, so a later vertex near a second point in an
                    // occupied cell still finds it.
                    if (!cells.TryGetValue(cell, out List<int> bucket)) cells.Add(cell, bucket = new List<int>(1));
                    bucket.Add(found);
                }
                remap[i] = found;
            }
            return remap;
        }

        static int FindNear(Dictionary<Vector3Int, List<int>> cells, List<Vector3> positions, Vector3Int cell, Vector3 v,
                            float toleranceSquared)
        {
            for (int x = -1; x <= 1; x++)
                for (int y = -1; y <= 1; y++)
                    for (int z = -1; z <= 1; z++)
                    {
                        if (!cells.TryGetValue(new Vector3Int(cell.x + x, cell.y + y, cell.z + z), out List<int> bucket)) continue;
                        foreach (int index in bucket)
                            if ((positions[index] - v).sqrMagnitude <= toleranceSquared) return index;
                    }
            return -1;
        }

        /// <summary>
        /// How many of the <paramref name="wanted"/> levels fit in <paramref name="maxVertices"/>. Exact for midpoint
        /// subdivision: a level adds one vertex per edge, doubles every edge and adds three per triangle, and
        /// quadruples the triangles.
        /// </summary>
        static int AffordableLevels(int vertexCount, List<int>[] triangles, int wanted, int maxVertices)
        {
            var edges = new HashSet<long>();
            long triangleCount = 0;
            foreach (List<int> list in triangles)
            {
                if (list == null) continue;
                for (int t = 0; t + 2 < list.Count; t += 3)
                {
                    triangleCount++;
                    edges.Add(EdgeKey(list[t], list[t + 1]));
                    edges.Add(EdgeKey(list[t + 1], list[t + 2]));
                    edges.Add(EdgeKey(list[t + 2], list[t]));
                }
            }
            long vertices = vertexCount, edgeCount = edges.Count;
            int levels = 0;
            while (levels < wanted && triangleCount > 0)
            {
                long nextVertices = vertices + edgeCount;
                if (nextVertices > maxVertices) break;
                edgeCount = 2 * edgeCount + 3 * triangleCount;
                triangleCount *= 4;
                vertices = nextVertices;
                levels++;
            }
            return levels;
        }

        /// <summary>One level of 1-to-4 midpoint subdivision, sharing each edge's midpoint across every submesh.</summary>
        static void Split(List<Vector3> positions, List<Vector2> uvs, List<int>[] triangles)
        {
            var midpoints = new Dictionary<long, int>();
            for (int s = 0; s < triangles.Length; s++)
            {
                List<int> list = triangles[s];
                if (list == null) continue;
                var next = new List<int>(list.Count * 4);
                for (int t = 0; t + 2 < list.Count; t += 3)
                {
                    int a = list[t], b = list[t + 1], c = list[t + 2];
                    int ab = Midpoint(a, b, positions, uvs, midpoints);
                    int bc = Midpoint(b, c, positions, uvs, midpoints);
                    int ca = Midpoint(c, a, positions, uvs, midpoints);
                    // Same winding as (a, b, c) for all four children, the middle one included.
                    next.Add(a); next.Add(ab); next.Add(ca);
                    next.Add(ab); next.Add(b); next.Add(bc);
                    next.Add(ca); next.Add(bc); next.Add(c);
                    next.Add(ab); next.Add(bc); next.Add(ca);
                }
                triangles[s] = next;
            }
        }

        static int Midpoint(int a, int b, List<Vector3> positions, List<Vector2> uvs, Dictionary<long, int> midpoints)
        {
            long key = EdgeKey(a, b);
            if (midpoints.TryGetValue(key, out int index)) return index;
            index = positions.Count;
            positions.Add((positions[a] + positions[b]) * 0.5f);
            if (uvs != null) uvs.Add((uvs[a] + uvs[b]) * 0.5f);
            midpoints.Add(key, index);
            return index;
        }

        /// <summary>
        /// <paramref name="iterations"/> Taubin iterations (lambda step, then mu step) over the triangle adjacency.
        /// Vertices on an open boundary (an edge used by one triangle) and vertices with no neighbours stay put.
        /// </summary>
        static void Smooth(List<Vector3> positions, List<int>[] triangles, int iterations)
        {
            if (iterations <= 0) return;
            int n = positions.Count;
            var edgeUse = new Dictionary<long, int>();
            foreach (List<int> list in triangles)
            {
                if (list == null) continue;
                for (int t = 0; t + 2 < list.Count; t += 3)
                {
                    CountEdge(edgeUse, EdgeKey(list[t], list[t + 1]));
                    CountEdge(edgeUse, EdgeKey(list[t + 1], list[t + 2]));
                    CountEdge(edgeUse, EdgeKey(list[t + 2], list[t]));
                }
            }
            if (edgeUse.Count == 0) return;

            var degree = new int[n];
            var pinned = new bool[n];
            foreach (KeyValuePair<long, int> pair in edgeUse)
            {
                int a = (int)(pair.Key >> 32), b = (int)(pair.Key & 0xFFFFFFFFL);
                degree[a]++; degree[b]++;
                if (pair.Value == 1) { pinned[a] = true; pinned[b] = true; }
            }
            // Compressed adjacency: the neighbours of i are neighbours[start[i] .. start[i + 1]).
            var start = new int[n + 1];
            for (int i = 0; i < n; i++) start[i + 1] = start[i] + degree[i];
            var neighbours = new int[start[n]];
            var filled = new int[n];
            foreach (long key in edgeUse.Keys)
            {
                int a = (int)(key >> 32), b = (int)(key & 0xFFFFFFFFL);
                neighbours[start[a] + filled[a]++] = b;
                neighbours[start[b] + filled[b]++] = a;
            }

            Vector3[] current = positions.ToArray();
            var next = new Vector3[n];
            for (int iteration = 0; iteration < iterations; iteration++)
            {
                Relax(current, next, start, neighbours, pinned, TaubinLambda);
                Relax(next, current, start, neighbours, pinned, TaubinMu);
            }
            for (int i = 0; i < n; i++) positions[i] = current[i];
        }

        /// <summary>Moves every free vertex <paramref name="factor"/> of the way toward the average of its neighbours.</summary>
        static void Relax(Vector3[] from, Vector3[] to, int[] start, int[] neighbours, bool[] pinned, float factor)
        {
            for (int i = 0; i < from.Length; i++)
            {
                int first = start[i], end = start[i + 1];
                Vector3 p = from[i];
                if (pinned[i] || end == first) { to[i] = p; continue; }
                Vector3 sum = Vector3.zero;
                for (int k = first; k < end; k++) sum += from[neighbours[k]];
                Vector3 average = sum / (end - first);
                to[i] = p + (average - p) * factor;
            }
        }

        static void CountEdge(Dictionary<long, int> edgeUse, long key)
        {
            edgeUse.TryGetValue(key, out int count);
            edgeUse[key] = count + 1;
        }

        /// <summary>Order-independent key for the edge between two vertex indices.</summary>
        static long EdgeKey(int a, int b) => a < b ? ((long)a << 32) | (uint)b : ((long)b << 32) | (uint)a;
    }
}
