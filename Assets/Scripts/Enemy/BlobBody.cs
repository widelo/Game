// Soft-body look for a rigid, unrigged enemy mesh: the stalker should read as a living mass of goo, not a statue that
// wobbles a little.
//
// WHY the first version still looked rigid: WatcherV2.obj has ~220 vertices in two objects, 90 of them in the legs, so
// waves sampled on the few torso and head vertices could not bend anything; its flat quads with hard-edged normals read
// as a box whatever the vertices did; the bottom third, where most vertices are, was frozen as "feet"; each object
// deformed in its own frame, so the two pieces moved incoherently; and the swell was ~15 % of a cross-section.
//
// HOW:
//   * Refinement (MeshSubdivide): every readable MeshFilter gets a welded, twice-subdivided, Taubin-smoothed copy
//     (~3-4k vertices for WatcherV2), rounded and smooth-shaded. Normals are recalculated on that welded copy every
//     tick, so the surface stays soft and its highlights slide like wet goo as it moves.
//   * One shared body frame: the ROOT's local space as it was at bind (x right, y up, z forward, in metres). Every
//     part's rest vertices are mapped into it, and the height range, a spine (per-height centroid, smoothed) and the
//     body radius come from all parts together, so the pieces deform as one body. Each displacement is computed in
//     that frame and mapped back through the part's constant body -> mesh matrix.
//     Why constant matrices and not a per-tick root <-> mesh conversion: MonsterAnimator animates the model transform
//     (breath scale, lean, lunge thrust, facing yaw, twitch) on top of the mesh. The field is a function of the rest
//     shape, so it has to ride along with that pose; recomputing the conversion each tick would counter-rotate the
//     field against the yaw and lean (radial directions measured at bind would stop pointing outward after a turn).
//     Only world-space inputs, the velocity, go through the live model transform each tick.
//   * The field, per vertex (h = 0 at the floor .. 1 at the top; r and theta about the spine):
//       - peristaltic swell: three waves travel up and around the body (1, 2 and 3 lobes) and pinch each
//         cross-section by up to about 30 % idle and 45 % hunting, swelling out at half that (the outline cap
//         below trims what is left); thin parts (the neck) swell by a boosted reach so their bulges show, and a
//         pinch never takes more than 60 % of the local radius;
//       - writhe: each cross-section twists about the spine, up to ~0.3 rad (0.45 hunting) near the top, the twist
//         reversing along the body;
//       - jelly slosh: an under-damped spring offset trails the velocity (plus a slow idle drift), so the top sloshes
//         behind when it moves off and wobbles past when it stops (weight h squared);
//       - squash and stretch: a spring kicked once per stride by the gait heaves the body down and up about the
//         floor, bulging sideways to keep its volume;
//       - breathing: a slow whole-body radial pulse;
//       - base ooze: slow lobes creep around the bottom quarter, which spreads slightly while moving.
//     Only the bottom 8 % is anchored (no vertical motion at the floor), so the base slides like goo instead of
//     standing on rigid legs. Each vertex's displacement is soft-clamped to 40 % of the body radius.
//   * Never bigger than the model: the player has to be able to run around a stalker, and its collider is sized
//     to the rigid model. Seen from above, every vertex is kept inside the rest outline (the farthest rest vertex
//     in each of 48 directions about the footprint centre, plus 4 %), so bulges reshape the body inside its own
//     footprint: outer surfaces mostly pinch in, thin parts (the neck) swell out toward the torso's width, and the
//     slosh leans the top within the outline. The squash is capped so the top stays under a 3 m ceiling.
//   * Per-instance variety: the seed picks wave lengths, lobe directions, phases, rates and an amplitude jitter.
//
// Cost: everything per vertex (each wave's spatial phase as a sine/cosine pair, the radial direction, the weights) is
// precomputed at bind. A tick evaluates every wave as sin(a - b) = sin a cos b - cos a sin b, so a vertex costs only
// multiplies and adds (plus a square root for the few clamped ones), then SetVertices + RecalculateNormals.
// No per-frame allocations. MonsterAnimator skips the tick for enemies far from the player.
// The mesh must be readable in a player build (Read/Write on the model import); unreadable meshes stay rigid.
using System.Collections.Generic;
using UnityEngine;

namespace Game.Enemy
{
    /// <summary>
    /// Mesh deformer that makes a rigid, unrigged model move like a blob: it swaps every readable MeshFilter's mesh for a
    /// refined, smoothed copy and displaces that copy's vertices on every <see cref="Tick"/>.
    /// </summary>
    public sealed class BlobBody
    {
        const float TwoPi = Mathf.PI * 2f;

        // ---- shape of the field (fractions of the body height unless noted) ----
        const float AnchorHeight = 0.08f;          // vertical motion fades in over this bottom slice
        const float FootHeight = 0.24f;            // the slice that spreads and oozes
        const float MaxThinBoost = 1.8f;           // a thin part swells by up to this times its own radius
        const float PinchLimit = 0.6f;             // fraction of its own radius a cross-section may pinch
        const float MaxDisplacementFraction = 0.4f, ClampKnee = 0.65f; // of the body radius; soft above the knee
        const int SpineBins = 16;
        const int OutlineBins = 48;
        const float OutlineSlack = 1.04f;          // the outline from above may grow by at most this factor
        const float SwellOutward = 0.5f;           // outward swell relative to the inward pinch

        // ---- amplitudes (fractions of a vertex's swell reach unless noted) ----
        const float SwellIdle = 0.30f, SwellHunt = 0.45f;
        const float WeightA = 0.6f, WeightB = 0.4f, WeightC = 0.2f;
        const float WritheIdle = 0.30f, WritheHunt = 0.45f;              // radians at the top
        const float BreathAmount = 0.06f;
        const float SpreadRest = 0.02f, SpreadMoving = 0.05f, OozeAmount = 0.12f;

        // ---- rates, rad/s (hunting and moving speed them up) ----
        const float RateA = 2.2f, RateB = 1.4f, RateC = 3.3f, RateTwist = 0.7f, RateOoze = 0.6f;
        const float RateBreath = TwoPi / 3.4f, RateSwayX = 0.55f, RateSwayZ = 0.37f;
        const float HuntRate = 1.8f, MovingRate = 0.35f, HuntBlendPerSecond = 3f;

        // ---- jelly slosh, body-frame metres ----
        // The slosh is capped at half the displacement clamp so a moving stalker (2-7.4 m/s) leaves room for the swell.
        const float LagPerSpeed = 0.045f, LagFraction = 0.5f, LagStiffness = 26f, LagDamping = 2.6f;
        const float SwayIdle = 0.07f, SwayHunt = 0.10f;

        // ---- squash and stretch, fraction of the height ----
        // ~1.75 Hz natural wobble. The gait crosses it at about 3.2 m/s (stalk, investigate and retreat speeds), so
        // the spring is damped (ratio ~0.64) and the heave never builds there; the stop wobble comes from the slosh.
        // SquashMax keeps a 2.5 m stalker's stretched top under a 3 m ceiling.
        const float SquashStiffness = 120f, SquashDamping = 14f, GaitSquash = 0.05f, CrouchWhileMoving = 0.03f;
        const float HuntShiver = 0.03f, SquashMax = 0.12f;

        const float MaxStep = 0.05f;               // longer frames are clamped so the springs stay stable

        /// <summary>Per-vertex constants, all computed at bind so a tick is only multiplies and adds.</summary>
        struct VertexField
        {
            public float SinA, CosA, SinB, CosB, SinC, CosC;   // spatial phase of the three swell waves
            public float SinTwist, CosTwist;                  // spatial phase of the writhe
            public float SinOoze, CosOoze;                    // spatial phase of the base ooze
            public float DirX, DirZ;                          // unit outward direction from the spine
            public float Radius, MinRadial, Reach;            // rest distance from the spine, deepest pinch, swell reach (m)
            public float Anchor, SwellWeight, TwistWeight, LagWeight, Foot, Lift;
            public float OutX, OutZ;                          // rest position from above, relative to the footprint centre
        }

        sealed class Part
        {
            public MeshFilter Filter;
            public Mesh Original, Mesh;
            public Vector3[] Rest, Work;
            public VertexField[] Field;
            public Matrix4x4 MeshToBody, BodyToMesh;
        }

        readonly List<Part> _parts = new List<Part>();
        readonly Transform _model;
        readonly Matrix4x4 _modelToBody;
        float _maxDisplacement, _lagMax;
        // Rest outline from above: farthest rest vertex per direction about the footprint centre, squared, with slack.
        readonly float[] _outlineSquared = new float[OutlineBins];
        float _outlineInnerSquared;                 // the smallest bin: anything inside it needs no outline check
        float _footprintX, _footprintZ;

        // Seeded shape: wave lengths (cycles over the height), lobe counts around the body, spatial offsets, rates.
        readonly float _cyclesA, _cyclesB, _cyclesC, _cyclesTwist, _cyclesOoze;
        readonly int _lobesA, _lobesB, _lobesC, _lobesOoze;
        readonly float _offsetA, _offsetB, _offsetC, _offsetTwist, _offsetOoze;
        readonly float _rateA, _rateB, _rateC, _rateTwist, _rateOoze, _rateBreath, _amplitude;

        float _phaseA, _phaseB, _phaseC, _phaseTwist, _phaseOoze, _phaseBreath, _phaseSwayX, _phaseSwayZ;
        float _hunt;                                // 0 idle .. 1 hunting, eased so amplitudes never snap
        Vector3 _lag, _lagVelocity;                 // body-frame horizontal offset of the top of the body
        float _squash, _squashVelocity;

        /// <summary>Largest vertex displacement written last tick, in mesh units (for tests and tuning).</summary>
        public float LastMaxDisplacement { get; private set; }
        /// <summary>Number of meshes being deformed.</summary>
        public int PartCount => _parts.Count;
        /// <summary>Total vertices across every deformed mesh.</summary>
        public int VertexCount { get; private set; }
        /// <summary>The MeshFilters being deformed.</summary>
        public IEnumerable<MeshFilter> Filters { get { foreach (Part p in _parts) yield return p.Filter; } }

        BlobBody(Transform model, Transform root, int seed)
        {
            _model = model;
            _modelToBody = root.worldToLocalMatrix * model.localToWorldMatrix;
            var rng = new System.Random(seed);
            _cyclesA = Range(rng, 1.1f, 1.5f); _lobesA = Sign(rng);         // a lopsided bulge that spirals up
            _cyclesB = Range(rng, 0.6f, 0.9f); _lobesB = 2 * Sign(rng);
            _cyclesC = Range(rng, 1.8f, 2.4f); _lobesC = 3 * Sign(rng);
            _cyclesTwist = Range(rng, 0.6f, 1.0f);
            _cyclesOoze = Range(rng, 0.3f, 0.6f); _lobesOoze = 3 + rng.Next(3);
            _offsetA = Range(rng, 0f, TwoPi); _offsetB = Range(rng, 0f, TwoPi); _offsetC = Range(rng, 0f, TwoPi);
            _offsetTwist = Range(rng, 0f, TwoPi); _offsetOoze = Range(rng, 0f, TwoPi);
            _rateA = RateA * Range(rng, 0.85f, 1.15f);
            _rateB = RateB * Range(rng, 0.85f, 1.15f);
            _rateC = RateC * Range(rng, 0.85f, 1.15f);
            _rateTwist = RateTwist * Range(rng, 0.85f, 1.15f);
            _rateOoze = RateOoze * Range(rng, 0.85f, 1.15f);
            _rateBreath = RateBreath * Range(rng, 0.85f, 1.15f);
            _amplitude = Range(rng, 0.9f, 1.1f);
            _phaseA = Range(rng, 0f, TwoPi); _phaseB = Range(rng, 0f, TwoPi); _phaseC = Range(rng, 0f, TwoPi);
            _phaseTwist = Range(rng, 0f, TwoPi); _phaseOoze = Range(rng, 0f, TwoPi); _phaseBreath = Range(rng, 0f, TwoPi);
            _phaseSwayX = Range(rng, 0f, TwoPi); _phaseSwayZ = Range(rng, 0f, TwoPi);
        }

        /// <summary>
        /// A blob over every readable MeshFilter under <paramref name="model"/>, or null when there is none.
        /// <paramref name="root"/> is the enemy root (its up is the body's up); <paramref name="seed"/> varies the motion.
        /// </summary>
        public static BlobBody Create(Transform model, Transform root, int seed) =>
            Create(model, root, seed, MeshSubdivide.DefaultLevels, MeshSubdivide.DefaultSmoothingPasses);

        /// <summary>
        /// As <see cref="Create(Transform, Transform, int)"/>, with the mesh refinement chosen explicitly:
        /// <paramref name="levels"/> midpoint subdivisions and <paramref name="smoothingPasses"/> Taubin iterations per level.
        /// </summary>
        public static BlobBody Create(Transform model, Transform root, int seed, int levels, int smoothingPasses)
        {
            if (model == null) return null;
            if (root == null) root = model.parent != null ? model.parent : model;
            var blob = new BlobBody(model, root, seed);
            bool warned = false;
            foreach (MeshFilter filter in model.GetComponentsInChildren<MeshFilter>(true))
            {
                Mesh source = filter.sharedMesh;
                if (source == null) continue;
                if (!source.isReadable)
                {
                    if (!warned) UnityEngine.Debug.LogWarning($"[BlobBody] mesh '{source.name}' is not readable; enable Read/Write on its import to let it undulate");
                    warned = true;
                    continue;
                }
                blob._parts.Add(MakePart(filter, source, root, levels, smoothingPasses));
            }
            if (blob._parts.Count == 0) return null;
            blob.BuildField();
            return blob;
        }

        static Part MakePart(MeshFilter filter, Mesh source, Transform root, int levels, int smoothingPasses)
        {
            Mesh mesh;
            try
            {
                mesh = MeshSubdivide.Refine(source, levels, smoothingPasses);
            }
            catch (System.Exception exception)
            {
                UnityEngine.Debug.LogWarning($"[BlobBody] could not refine '{source.name}' ({exception.Message}); deforming it at its own resolution");
                mesh = Object.Instantiate(source);
            }
            mesh.name = source.name + " (blob)";
            mesh.MarkDynamic();
            filter.sharedMesh = mesh;

            var part = new Part { Filter = filter, Original = source, Mesh = mesh };
            part.Rest = mesh.vertices;
            part.Work = new Vector3[part.Rest.Length];
            System.Array.Copy(part.Rest, part.Work, part.Rest.Length);
            // Bind-time pose: mesh -> world -> root. Constant afterwards (see the header for why).
            part.MeshToBody = root.worldToLocalMatrix * filter.transform.localToWorldMatrix;
            part.BodyToMesh = part.MeshToBody.inverse;
            return part;
        }

        /// <summary>Measures the whole body in the shared frame and precomputes every vertex's field constants.</summary>
        void BuildField()
        {
            var body = new Vector3[_parts.Count][];
            float lo = float.PositiveInfinity, hi = float.NegativeInfinity;
            float minX = float.PositiveInfinity, maxX = float.NegativeInfinity;
            float minZ = float.PositiveInfinity, maxZ = float.NegativeInfinity;
            int total = 0;
            for (int pi = 0; pi < _parts.Count; pi++)
            {
                Part p = _parts[pi];
                var points = new Vector3[p.Rest.Length];
                for (int i = 0; i < points.Length; i++)
                {
                    Vector3 b = p.MeshToBody.MultiplyPoint3x4(p.Rest[i]);
                    points[i] = b;
                    if (b.y < lo) lo = b.y;
                    if (b.y > hi) hi = b.y;
                    if (b.x < minX) minX = b.x;
                    if (b.x > maxX) maxX = b.x;
                    if (b.z < minZ) minZ = b.z;
                    if (b.z > maxZ) maxZ = b.z;
                }
                body[pi] = points;
                total += points.Length;
            }
            VertexCount = total;
            if (total == 0) return;

            float height = Mathf.Max(1e-4f, hi - lo), inverseHeight = 1f / height;
            float bodyRadius = Mathf.Max(1e-4f, 0.5f * Mathf.Max(maxX - minX, maxZ - minZ));
            _maxDisplacement = MaxDisplacementFraction * bodyRadius;
            _lagMax = LagFraction * _maxDisplacement;
            BuildOutline(body, 0.5f * (minX + maxX), 0.5f * (minZ + maxZ));

            // Spine: the centroid of every part's vertices per height slice, gaps filled, then blurred into a curve.
            var spineX = new float[SpineBins];
            var spineZ = new float[SpineBins];
            var count = new int[SpineBins];
            foreach (Vector3[] points in body)
            {
                foreach (Vector3 b in points)
                {
                    int bin = Mathf.Clamp((int)((b.y - lo) * inverseHeight * SpineBins), 0, SpineBins - 1);
                    spineX[bin] += b.x; spineZ[bin] += b.z; count[bin]++;
                }
            }
            BuildSpine(spineX, spineZ, count);

            for (int pi = 0; pi < _parts.Count; pi++)
            {
                Vector3[] points = body[pi];
                var field = new VertexField[points.Length];
                for (int i = 0; i < points.Length; i++)
                {
                    Vector3 b = points[i];
                    float along = b.y - lo;
                    float h = Mathf.Clamp01(along * inverseHeight);
                    SpineAt(spineX, spineZ, h, out float centreX, out float centreZ);
                    float qx = b.x - centreX, qz = b.z - centreZ;
                    float r = Mathf.Sqrt(qx * qx + qz * qz);
                    float dirX = 1f, dirZ = 0f, theta = 0f;
                    if (r > 1e-6f) { dirX = qx / r; dirZ = qz / r; theta = Mathf.Atan2(qz, qx); }
                    float anchor = h < AnchorHeight ? Smooth(h / AnchorHeight) : 1f;
                    float foot = h < FootHeight ? 1f - h / FootHeight : 0f;
                    float boost = r > 1e-6f ? Mathf.Clamp(Mathf.Sqrt(bodyRadius / r), 1f, MaxThinBoost) : MaxThinBoost;

                    float a = TwoPi * _cyclesA * h + _lobesA * theta + _offsetA;
                    float bWave = TwoPi * _cyclesB * h + _lobesB * theta + _offsetB;
                    float c = TwoPi * _cyclesC * h + _lobesC * theta + _offsetC;
                    float twist = TwoPi * _cyclesTwist * h + _offsetTwist;
                    float ooze = TwoPi * _cyclesOoze * h + _lobesOoze * theta + _offsetOoze;
                    field[i] = new VertexField
                    {
                        SinA = Mathf.Sin(a), CosA = Mathf.Cos(a),
                        SinB = Mathf.Sin(bWave), CosB = Mathf.Cos(bWave),
                        SinC = Mathf.Sin(c), CosC = Mathf.Cos(c),
                        SinTwist = Mathf.Sin(twist), CosTwist = Mathf.Cos(twist),
                        SinOoze = Mathf.Sin(ooze), CosOoze = Mathf.Cos(ooze),
                        DirX = dirX, DirZ = dirZ,
                        Radius = r, MinRadial = -PinchLimit * r, Reach = r * boost,
                        Anchor = anchor,
                        SwellWeight = 0.25f + 0.75f * anchor,  // the floor ring still ripples a little
                        TwistWeight = h * anchor,
                        LagWeight = h * h * anchor,
                        Foot = foot * foot,
                        Lift = along * anchor,
                        OutX = b.x - _footprintX, OutZ = b.z - _footprintZ,
                    };
                }
                _parts[pi].Field = field;
            }
        }

        /// <summary>
        /// The rest footprint seen from above: per direction about (<paramref name="centreX"/>, <paramref name="centreZ"/>),
        /// the farthest rest vertex, widened to its neighbouring directions (so no gap opens between bins) and by
        /// OutlineSlack, stored squared.
        /// </summary>
        void BuildOutline(Vector3[][] body, float centreX, float centreZ)
        {
            _footprintX = centreX; _footprintZ = centreZ;
            var farthest = new float[OutlineBins];
            foreach (Vector3[] points in body)
                foreach (Vector3 b in points)
                {
                    float x = b.x - centreX, z = b.z - centreZ;
                    float d = x * x + z * z;
                    int bin = OutlineBin(x, z);
                    if (d > farthest[bin]) farthest[bin] = d;
                }
            float slack = OutlineSlack * OutlineSlack;
            _outlineInnerSquared = float.PositiveInfinity;
            for (int bin = 0; bin < OutlineBins; bin++)
            {
                float d = Mathf.Max(farthest[bin], Mathf.Max(farthest[(bin + 1) % OutlineBins],
                                                             farthest[(bin + OutlineBins - 1) % OutlineBins]));
                _outlineSquared[bin] = d * slack;
                if (_outlineSquared[bin] < _outlineInnerSquared) _outlineInnerSquared = _outlineSquared[bin];
            }
        }

        static int OutlineBin(float x, float z)
        {
            float angle = Mathf.Atan2(z, x); // -pi .. pi
            int bin = (int)((angle + Mathf.PI) * (OutlineBins / TwoPi));
            return bin < 0 ? 0 : bin >= OutlineBins ? OutlineBins - 1 : bin;
        }

        /// <summary>
        /// Largest horizontal reach last tick relative to the rest outline in that direction (1 = exactly on the
        /// rest outline; never above OutlineSlack). For tests and tuning.
        /// </summary>
        public float LastOutlineGrowth { get; private set; }

        /// <summary>Turns per-slice sums into centroids, fills empty slices from their neighbours and blurs twice.</summary>
        static void BuildSpine(float[] x, float[] z, int[] count)
        {
            int bins = count.Length, previous = -1;
            for (int b = 0; b < bins; b++)
            {
                if (count[b] == 0) continue;
                x[b] /= count[b]; z[b] /= count[b];
                if (previous < 0)
                {
                    for (int k = 0; k < b; k++) { x[k] = x[b]; z[k] = z[b]; }
                }
                else
                {
                    for (int k = previous + 1; k < b; k++)
                    {
                        float t = (k - previous) / (float)(b - previous);
                        x[k] = Mathf.Lerp(x[previous], x[b], t);
                        z[k] = Mathf.Lerp(z[previous], z[b], t);
                    }
                }
                previous = b;
            }
            if (previous < 0) return;
            for (int k = previous + 1; k < bins; k++) { x[k] = x[previous]; z[k] = z[previous]; }

            var blurX = new float[bins];
            var blurZ = new float[bins];
            for (int pass = 0; pass < 2; pass++)
            {
                for (int b = 0; b < bins; b++)
                {
                    int left = Mathf.Max(0, b - 1), right = Mathf.Min(bins - 1, b + 1);
                    blurX[b] = 0.25f * (x[left] + 2f * x[b] + x[right]);
                    blurZ[b] = 0.25f * (z[left] + 2f * z[b] + z[right]);
                }
                System.Array.Copy(blurX, x, bins);
                System.Array.Copy(blurZ, z, bins);
            }
        }

        static void SpineAt(float[] x, float[] z, float h, out float centreX, out float centreZ)
        {
            float u = h * SpineBins - 0.5f;
            int b0 = Mathf.Clamp(Mathf.FloorToInt(u), 0, SpineBins - 1);
            int b1 = Mathf.Min(b0 + 1, SpineBins - 1);
            float t = Mathf.Clamp01(u - b0);
            centreX = Mathf.Lerp(x[b0], x[b1], t);
            centreZ = Mathf.Lerp(z[b0], z[b1], t);
        }

        /// <summary>
        /// Advances the blob by <paramref name="dt"/> seconds (0 just re-evaluates the current state) and writes every
        /// mesh. <paramref name="velocity"/> is the root's smoothed horizontal world velocity; <paramref name="moving"/>
        /// is 0..1; <paramref name="walkPhase"/> is the animator's gait phase (the body heaves once per cycle).
        /// </summary>
        public void Tick(float dt, Vector3 velocity, float moving, bool hunting, float walkPhase)
        {
            float step = Mathf.Clamp(dt, 0f, MaxStep);
            moving = Mathf.Clamp01(moving);
            _hunt = Mathf.MoveTowards(_hunt, hunting ? 1f : 0f, HuntBlendPerSecond * step);
            float huntRate = Mathf.Lerp(1f, HuntRate, _hunt);
            float rate = huntRate * (1f + MovingRate * moving);
            _phaseA = Advance(_phaseA, _rateA * rate, step);
            _phaseB = Advance(_phaseB, _rateB * rate, step);
            _phaseC = Advance(_phaseC, _rateC * rate, step);
            _phaseTwist = Advance(_phaseTwist, _rateTwist * rate, step);
            _phaseOoze = Advance(_phaseOoze, _rateOoze * rate, step);
            _phaseBreath = Advance(_phaseBreath, _rateBreath * huntRate, step);
            _phaseSwayX = Advance(_phaseSwayX, RateSwayX * rate, step);
            _phaseSwayZ = Advance(_phaseSwayZ, RateSwayZ * rate, step);

            // Jelly slosh: spring the top toward "behind the velocity" plus a slow drift, in the body frame. The world
            // velocity goes through the LIVE model transform (it yaws and leans), then the bind-time model -> body map.
            Vector3 v = velocity;
            if (_model != null) v = _modelToBody.MultiplyVector(_model.InverseTransformVector(velocity));
            v.y = 0f;
            float sway = Mathf.Lerp(SwayIdle, SwayHunt, _hunt);
            Vector3 lagTarget = Vector3.ClampMagnitude(v * -LagPerSpeed, _lagMax);
            lagTarget.x += sway * Mathf.Sin(_phaseSwayX);
            lagTarget.z += sway * Mathf.Sin(_phaseSwayZ);
            _lagVelocity += (LagStiffness * (lagTarget - _lag) - LagDamping * _lagVelocity) * step;
            _lag = Vector3.ClampMagnitude(_lag + _lagVelocity * step, _lagMax);

            // Squash and stretch: heave once per stride, crouch while moving, shiver when hunting; spring about it.
            float squashTarget = moving * (GaitSquash * Mathf.Sin(walkPhase) - CrouchWhileMoving)
                               + _hunt * HuntShiver * Mathf.Sin(2f * _phaseC);
            _squashVelocity += (SquashStiffness * (squashTarget - _squash) - SquashDamping * _squashVelocity) * step;
            _squash = Mathf.Clamp(_squash + _squashVelocity * step, -SquashMax, SquashMax);

            float swell = Mathf.Lerp(SwellIdle, SwellHunt, _hunt) * _amplitude;
            float weightA = swell * WeightA, weightB = swell * WeightB, weightC = swell * WeightC;
            float cosA = Mathf.Cos(_phaseA), sinA = Mathf.Sin(_phaseA);
            float cosB = Mathf.Cos(_phaseB), sinB = Mathf.Sin(_phaseB);
            float cosC = Mathf.Cos(_phaseC), sinC = Mathf.Sin(_phaseC);
            float cosTwist = Mathf.Cos(_phaseTwist), sinTwist = Mathf.Sin(_phaseTwist);
            float cosOoze = Mathf.Cos(_phaseOoze), sinOoze = Mathf.Sin(_phaseOoze);
            float writhe = Mathf.Lerp(WritheIdle, WritheHunt, _hunt);
            float core = BreathAmount * Mathf.Sin(_phaseBreath) - 0.5f * _squash; // breathing + volume-keeping bulge
            float spread = SpreadRest + SpreadMoving * moving;
            float ooze = OozeAmount * Mathf.Lerp(1f, 1.4f, _hunt);
            float lagX = _lag.x, lagZ = _lag.z, squash = _squash;
            float knee = _maxDisplacement * ClampKnee;
            float kneeSquared = knee * knee, inverseSpan = 1f / Mathf.Max(1e-6f, _maxDisplacement - knee);
            float maxSquared = 0f, worstGrowthSquared = 0f;
            const float slackSquared = OutlineSlack * OutlineSlack;

            for (int pi = 0; pi < _parts.Count; pi++)
            {
                Part p = _parts[pi];
                if (p.Filter == null || p.Mesh == null || p.Field == null) continue;
                Vector3[] rest = p.Rest, work = p.Work;
                VertexField[] field = p.Field;
                Matrix4x4 m = p.BodyToMesh;
                float m00 = m.m00, m01 = m.m01, m02 = m.m02;
                float m10 = m.m10, m11 = m.m11, m12 = m.m12;
                float m20 = m.m20, m21 = m.m21, m22 = m.m22;

                for (int i = 0; i < rest.Length; i++)
                {
                    ref VertexField f = ref field[i];
                    float wave = weightA * (f.SinA * cosA - f.CosA * sinA)
                               + weightB * (f.SinB * cosB - f.CosB * sinB)
                               + weightC * (f.SinC * cosC - f.CosC * sinC);
                    if (wave > 0f) wave *= SwellOutward; // pinch fully, swell gently: the body must not get bigger
                    float rho = wave * f.SwellWeight + core * f.Anchor
                              + f.Foot * (spread + ooze * (f.SinOoze * cosOoze - f.CosOoze * sinOoze));
                    float radialShift = rho * f.Reach;
                    if (radialShift < f.MinRadial) radialShift = f.MinRadial;

                    // Writhe: rotate the (swollen) cross-section offset about the spine; small-angle series for sin/cos.
                    float phi = writhe * f.TwistWeight * (f.SinTwist * cosTwist - f.CosTwist * sinTwist);
                    float phiSquared = phi * phi;
                    float radius = f.Radius + radialShift;
                    float radial = radius * (1f - 0.5f * phiSquared) - f.Radius;
                    float tangential = radius * phi * (1f - phiSquared * (1f / 6f));

                    float dx = radial * f.DirX - tangential * f.DirZ + lagX * f.LagWeight;
                    float dz = radial * f.DirZ + tangential * f.DirX + lagZ * f.LagWeight;
                    float dy = squash * f.Lift;

                    // Soft clamp: unchanged up to the knee, then easing toward the maximum so it never explodes.
                    float lengthSquared = dx * dx + dy * dy + dz * dz;
                    if (lengthSquared > kneeSquared)
                    {
                        float length = Mathf.Sqrt(lengthSquared);
                        float over = length - knee;
                        float k = (knee + over / (1f + over * inverseSpan)) / length;
                        dx *= k; dy *= k; dz *= k;
                    }

                    // Outline cap: seen from above, stay inside the rest footprint (plus slack).
                    float ox = f.OutX + dx, oz = f.OutZ + dz;
                    float outSquared = ox * ox + oz * oz;
                    if (outSquared > _outlineInnerSquared)
                    {
                        float limit = _outlineSquared[OutlineBin(ox, oz)];
                        if (outSquared > limit)
                        {
                            float shrink = Mathf.Sqrt(limit / outSquared);
                            ox *= shrink; oz *= shrink;
                            dx = ox - f.OutX; dz = oz - f.OutZ;
                            outSquared = limit;
                        }
                        float growthSquared = outSquared * slackSquared / limit;
                        if (growthSquared > worstGrowthSquared) worstGrowthSquared = growthSquared;
                    }

                    float mx = m00 * dx + m01 * dy + m02 * dz;
                    float my = m10 * dx + m11 * dy + m12 * dz;
                    float mz = m20 * dx + m21 * dy + m22 * dz;
                    Vector3 r = rest[i];
                    work[i] = new Vector3(r.x + mx, r.y + my, r.z + mz);
                    float moved = mx * mx + my * my + mz * mz;
                    if (moved > maxSquared) maxSquared = moved;
                }
                p.Mesh.SetVertices(work);
                p.Mesh.RecalculateNormals();
            }
            LastMaxDisplacement = Mathf.Sqrt(maxSquared);
            LastOutlineGrowth = Mathf.Sqrt(worstGrowthSquared);
        }

        /// <summary>Puts every original mesh back and frees the copies.</summary>
        public void Dispose()
        {
            foreach (Part p in _parts)
            {
                if (p.Filter != null) p.Filter.sharedMesh = p.Original;
                if (p.Mesh == null) continue;
                if (Application.isPlaying) Object.Destroy(p.Mesh);
                else Object.DestroyImmediate(p.Mesh);
            }
            _parts.Clear();
        }

        static float Advance(float phase, float rate, float dt) => Mathf.Repeat(phase + rate * dt, TwoPi);
        static float Smooth(float u) => u * u * (3f - 2f * u);
        static float Range(System.Random rng, float a, float b) => a + (float)rng.NextDouble() * (b - a);
        static int Sign(System.Random rng) => rng.Next(2) == 0 ? -1 : 1;
    }
}
