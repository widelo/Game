// One collectable key. Collection is a DISTANCE check against the player transform in Update, not a physics
// trigger callback: a CharacterController only raises OnTriggerEnter when it MOVES into the trigger, so a
// teleported or stationary player (tests, the respawn path) would never collect. The trigger SphereCollider
// is still added so the pickup is visible to physics queries and the radius reads in the Scene view.
//
// Look: the visual spins slowly and floats up and down; its emission shimmers, with a bright glint every couple of
// seconds that the KeyGlow light follows; and a handful of tiny white-hot diamonds twinkle in and out around it.
// None of this moves the root, so the collection check and the tests see a fixed key position.
using System.Collections;
using LevelGen.Unity;
using UnityEngine;
using UnityEngine.Rendering;

namespace Game.Objectives
{
    public sealed class KeyPickup : MonoBehaviour
    {
        /// <summary>Layout room id this key belongs to (-1 when spawned outside a layout).</summary>
        public int RoomId { get; private set; } = -1;
        public bool Collected { get; private set; }
        public Transform Visual => _visual;
        /// <summary>Current float offset of the visual above its rest height, metres.</summary>
        public float BobOffset { get; private set; }

        public const float BobAmplitude = 0.07f;
        public const float BobHz = 0.3f;
        const float SpinDegreesPerSecond = 45f;
        const float PopSeconds = 0.25f;
        const int SparkleCount = 7;
        const float SparkleSize = 0.035f;
        const float GlintPeriod = 2.2f;
        static readonly Color GoldGlow = new Color(1f, 0.78f, 0.22f);
        static readonly Color SparkleGlow = new Color(1f, 0.97f, 0.85f) * 9f;
        static readonly int EmissionId = Shader.PropertyToID("_EmissionColor");

        ObjectiveTracker _tracker;
        Transform _player;
        float _radius;
        Transform _visual;
        Vector3 _visualRest;
        Renderer[] _visualRenderers;
        Light _glow;
        float _glowBase, _phase;
        MaterialPropertyBlock _block;

        Transform[] _sparkles;
        float[] _sparkleStart, _sparkleLife;
        Vector3[] _sparkleFrom;
        System.Random _rng;

        public void Initialise(ObjectiveTracker tracker, Transform player, int roomId, float radius, Transform visual)
        {
            _tracker = tracker;
            _player = player;
            RoomId = roomId;
            _radius = radius;
            _visual = visual;

            var col = GetComponent<SphereCollider>();
            if (col == null) col = gameObject.AddComponent<SphereCollider>();
            col.isTrigger = true;
            col.radius = radius;

            _rng = new System.Random(unchecked(roomId * 7919 + 17));
            _phase = (float)_rng.NextDouble() * Mathf.PI * 2f;
            _block = new MaterialPropertyBlock();
            Transform glow = transform.Find("KeyGlow");
            _glow = glow != null ? glow.GetComponent<Light>() : null;
            _glowBase = _glow != null ? _glow.intensity : 0f;
            if (_visual != null)
            {
                _visualRest = _visual.localPosition;
                _visualRenderers = _visual.GetComponentsInChildren<Renderer>(true);
                MakeSparkles();
            }
        }

        void MakeSparkles()
        {
            Material mat = _visualRenderers.Length > 0 ? _visualRenderers[0].sharedMaterial : null;
            if (mat == null) return;
            var root = new GameObject("Sparkles").transform;
            root.SetParent(transform, false);
            _sparkles = new Transform[SparkleCount];
            _sparkleStart = new float[SparkleCount];
            _sparkleLife = new float[SparkleCount];
            _sparkleFrom = new Vector3[SparkleCount];
            var block = new MaterialPropertyBlock();
            block.SetColor(EmissionId, SparkleGlow);
            for (int i = 0; i < SparkleCount; i++)
            {
                GameObject s = GenPrimitives.Part(root, "Sparkle" + i, GenPrimitives.Box, mat, Vector3.zero,
                                                  Vector3.zero, Quaternion.Euler(45f, 0f, 45f));
                var r = s.GetComponent<MeshRenderer>();
                r.shadowCastingMode = ShadowCastingMode.Off;
                r.receiveShadows = false;
                r.SetPropertyBlock(block);
                _sparkles[i] = s.transform;
                RespawnSparkle(i, Time.time - (float)_rng.NextDouble() * 1.2f);
            }
        }

        void RespawnSparkle(int i, float now)
        {
            _sparkleStart[i] = now;
            _sparkleLife[i] = 0.7f + (float)_rng.NextDouble() * 0.8f;
            // A point on a shell around the key, flattened a little so most sparkles sit beside it, not on top.
            Vector3 dir = new Vector3((float)_rng.NextDouble() * 2f - 1f, ((float)_rng.NextDouble() * 2f - 1f) * 0.8f,
                                      (float)_rng.NextDouble() * 2f - 1f);
            if (dir.sqrMagnitude < 1e-4f) dir = Vector3.right;
            _sparkleFrom[i] = dir.normalized * (0.16f + (float)_rng.NextDouble() * 0.12f);
        }

        void Update()
        {
            if (!Collected) Animate(Time.time, Time.deltaTime);
            if (Collected || _tracker == null) return;

            if (_player == null) _player = _tracker.player;
            if (_player == null) return;

            // Player root sits at the feet; the key floats at 0.9 m. Compare horizontally and allow a generous
            // vertical band so a jumping or freshly dropped player still collects.
            Vector3 d = _player.position - transform.position;
            float dy = Mathf.Abs(d.y);
            d.y = 0f;
            if (d.sqrMagnitude <= _radius * _radius && dy <= 2.5f) Collect();
        }

        void Animate(float now, float dt)
        {
            if (_visual == null) return;
            _visual.Rotate(0f, SpinDegreesPerSecond * dt, 0f, Space.World);
            BobOffset = BobAmplitude * Mathf.Sin(2f * Mathf.PI * BobHz * now + _phase);
            _visual.localPosition = _visualRest + Vector3.up * BobOffset;

            // Shimmer: a slow swell plus a fast flicker, and a sharp glint once per GlintPeriod.
            float glintPhase = Mathf.Repeat(now + _phase, GlintPeriod) / GlintPeriod;
            float glint = Mathf.Pow(Mathf.Max(0f, Mathf.Sin(glintPhase * Mathf.PI * 2f)), 24f);
            float shimmer = 2.1f + 0.6f * Mathf.Sin(now * 2.3f + _phase) + 0.25f * Mathf.Sin(now * 11.7f + _phase * 3f);
            _block.SetColor(EmissionId, GoldGlow * (shimmer + 5f * glint));
            for (int i = 0; i < _visualRenderers.Length; i++)
                if (_visualRenderers[i] != null) _visualRenderers[i].SetPropertyBlock(_block);
            if (_glow != null) _glow.intensity = _glowBase * (0.85f + 0.15f * Mathf.Sin(now * 2.3f + _phase) + 0.9f * glint);

            if (_sparkles == null) return;
            Vector3 centre = _visualRest + Vector3.up * BobOffset;
            for (int i = 0; i < _sparkles.Length; i++)
            {
                float u = (now - _sparkleStart[i]) / _sparkleLife[i];
                if (u >= 1f) { RespawnSparkle(i, now); u = 0f; }
                float size = Mathf.Sin(Mathf.PI * Mathf.Clamp01(u));
                _sparkles[i].localScale = Vector3.one * (SparkleSize * size * size);
                _sparkles[i].localPosition = centre + _sparkleFrom[i] + Vector3.up * (0.08f * u);
                _sparkles[i].Rotate(0f, 0f, 220f * dt, Space.Self);
            }
        }

        /// <summary>Marks the key collected, tells the tracker, then pops and destroys itself.</summary>
        public void Collect()
        {
            if (Collected) return;
            Collected = true;
            if (_tracker != null) _tracker.NotifyKeyCollected(this);
            if (Application.isPlaying && isActiveAndEnabled) StartCoroutine(PopAndDie());
            else DestroyImmediate(gameObject);
        }

        IEnumerator PopAndDie()
        {
            Transform t = _visual != null ? _visual : transform;
            Vector3 start = t.localScale;
            float t0 = Time.time;
            while (Time.time - t0 < PopSeconds)
            {
                float k = (Time.time - t0) / PopSeconds;
                // Swell to 1.6x for the first 40%, then collapse to nothing; the sparkles burst outward.
                float s = k < 0.4f ? Mathf.Lerp(1f, 1.6f, k / 0.4f) : Mathf.Lerp(1.6f, 0f, (k - 0.4f) / 0.6f);
                t.localScale = start * s;
                if (_sparkles != null)
                    for (int i = 0; i < _sparkles.Length; i++)
                    {
                        _sparkles[i].localPosition = _visualRest + _sparkleFrom[i] * (1f + 4f * k);
                        _sparkles[i].localScale = Vector3.one * (SparkleSize * (1f - k));
                    }
                yield return null;
            }
            Destroy(gameObject);
        }
    }
}
