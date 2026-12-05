// A trip wire strung across a corridor at its midpoint. Local +Z runs along the corridor, local X spans it.
//
// Detection, two paths (either one trips it, once):
//  * a SEGMENT test each frame: the player's feet moved from one side of the wire plane (local z = 0) to the other
//    since last frame, the crossing point lies within the corridor width, the step was shorter than MaxStep (so a
//    respawn teleport across the plane does not count) and the feet are within a band around the floor. Works for
//    teleports in tests and any frame rate.
//  * OnTriggerEnter on the thin BoxCollider trigger (0.25 m high, 0.1 m thick) from the player's CharacterController.
//
// On trip: a 3D metallic snap at the wire, the wire model drops to the floor and vanishes, NoiseBus.Emit(28 m)
// (stalkers react), a 2D alert stinger at 0.5 volume and the HUD's "TRIP WIRE" flash (both via ItemSpawner).
using System.Collections;
using UnityEngine;
using LevelGen.Unity;

namespace Game.Items
{
    public sealed class TripWire : MonoBehaviour
    {
        public const float WireHeight = 0.25f;
        public const float TriggerThickness = 0.1f;
        public const float ModelHeight = 0.3f;
        public const float ModelDepth = 0.5f;
        public const float PostSize = 0.06f;
        const float MaxStep = 3f;
        const float DropSeconds = 0.35f;

        public int CorridorId { get; private set; } = -1;
        public float Width { get; private set; }
        public bool IsTripped { get; private set; }
        /// <summary>Unit vector along the corridor run (the wire is perpendicular to it).</summary>
        public Vector3 RunDirection => transform.forward;
        public BoxCollider Trigger { get; private set; }

        ItemSpawner _spawner;
        Transform _visual;
        bool _hasPrev;
        Vector3 _prevLocal;

        public void Build(ItemSpawner spawner, int corridorId, float width, GameObject model, Material wireMat, Material postMat)
        {
            _spawner = spawner;
            CorridorId = corridorId;
            Width = width;

            _visual = new GameObject("Visual").transform;
            _visual.SetParent(transform, false);
            float half = width * 0.5f;

            if (model != null)
            {
                GameObject m = Instantiate(model, _visual);
                m.name = model.name;
                m.transform.localPosition = Vector3.zero;
                m.transform.localRotation = Quaternion.identity;
                // The OBJ's long axis (its wire, 3.7 m) is X: stretch it to the corridor width, squash it to
                // ModelHeight tall (the wire lands at ~0.19 m, ankle height) and ModelDepth deep, on the floor.
                ModelFit.FitToBox(m, new Vector3(width, ModelHeight, ModelDepth), false, true, true);
                ItemSpawner.DisableColliders(m);
                AlignWireToPlane(m);
                if (!ItemSpawner.HasTexturedMaterial(m))
                    foreach (var r in m.GetComponentsInChildren<Renderer>(true))
                    {
                        var mats = new Material[Mathf.Max(1, r.sharedMaterials.Length)];
                        for (int k = 0; k < mats.Length; k++) mats[k] = wireMat;
                        r.sharedMaterials = mats;
                    }
            }
            else
            {
                // Primitive wire: a 1 cm bar wall to wall at WireHeight.
                GenPrimitives.BoxPart(_visual, "Wire", wireMat, new Vector3(0f, WireHeight, 0f), new Vector3(width, 0.01f, 0.01f));
            }

            // Two small posts at the walls, the wire's anchors.
            float postX = half - PostSize * 0.5f;
            GenPrimitives.CylPart(_visual, "PostL", postMat, new Vector3(-postX, ModelHeight * 0.5f, 0f), PostSize, ModelHeight);
            GenPrimitives.CylPart(_visual, "PostR", postMat, new Vector3(postX, ModelHeight * 0.5f, 0f), PostSize, ModelHeight);

            gameObject.layer = 2; // Ignore Raycast: the trigger must not block stalker sight lines
            Trigger = gameObject.AddComponent<BoxCollider>();
            Trigger.isTrigger = true;
            Trigger.center = new Vector3(0f, WireHeight * 0.5f, 0f);
            Trigger.size = new Vector3(width, WireHeight, TriggerThickness);
        }

        /// <summary>
        /// The OBJ's wire sits at one edge of its depth, its trap device at the other. Slide the model along the run
        /// so the wire (the renderer widest across the corridor) lies on local z = 0, over the trigger and the posts.
        /// </summary>
        void AlignWireToPlane(GameObject m)
        {
            float best = -1f;
            float wireZ = 0f;
            foreach (var r in m.GetComponentsInChildren<Renderer>(true))
            {
                Bounds b = ModelFit.RendererBounds(r.gameObject);
                Vector3 ext = transform.InverseTransformVector(b.size);
                float across = Mathf.Abs(ext.x);
                if (across > best) { best = across; wireZ = transform.InverseTransformPoint(b.center).z; }
            }
            if (best > 0f) m.transform.position -= transform.forward * wireZ;
        }

        void Update()
        {
            if (IsTripped || _spawner == null) return;
            Transform p = _spawner.ResolvePlayer();
            if (p == null) { _hasPrev = false; return; }
            Vector3 local = transform.InverseTransformPoint(p.position);
            if (_hasPrev && Crossed(_prevLocal, local)) Trip();
            _prevLocal = local;
            _hasPrev = true;
        }

        bool Crossed(Vector3 a, Vector3 b)
        {
            if ((a - b).sqrMagnitude > MaxStep * MaxStep) return false;
            // Feet near the floor (the root of a freshly dropped player may be ~1 m up).
            if (b.y < -1f || b.y > 2.5f) return false;
            bool sideA = a.z >= 0f, sideB = b.z >= 0f;
            bool inSlab = Mathf.Abs(b.z) <= TriggerThickness * 0.5f;
            if (sideA == sideB && !inSlab) return false;
            float x = b.x;
            if (sideA != sideB && Mathf.Abs(b.z - a.z) > 1e-5f)
                x = Mathf.Lerp(a.x, b.x, a.z / (a.z - b.z));
            return Mathf.Abs(x) <= Width * 0.5f + 0.2f;
        }

        void OnTriggerEnter(Collider other)
        {
            if (IsTripped || _spawner == null) return;
            Transform p = _spawner.ResolvePlayer();
            if (p == null || !(other is CharacterController)) return;
            if (other.transform == p || other.transform.IsChildOf(p)) Trip();
        }

        /// <summary>Fires the wire (once): sound, drop, noise, HUD.</summary>
        public void Trip()
        {
            if (IsTripped) return;
            IsTripped = true;
            if (Trigger != null) Trigger.enabled = false;
            if (Application.isPlaying)
            {
                var src = gameObject.AddComponent<AudioSource>();
                src.playOnAwake = false;
                src.spatialBlend = 1f;
                src.rolloffMode = AudioRolloffMode.Linear;
                src.minDistance = 2f;
                src.maxDistance = 35f;
                src.transform.position = transform.position + Vector3.up * WireHeight;
                src.PlayOneShot(ItemClips.WireSnap(), 1f);
            }
            if (_spawner != null) _spawner.NotifyTripped(this);
            if (Application.isPlaying && isActiveAndEnabled) StartCoroutine(Drop());
            else if (_visual != null) _visual.gameObject.SetActive(false);
        }

        IEnumerator Drop()
        {
            if (_visual == null) yield break;
            Vector3 start = _visual.localPosition;
            Vector3 startScale = _visual.localScale;
            float t0 = Time.time;
            while (Time.time - t0 < DropSeconds)
            {
                float k = (Time.time - t0) / DropSeconds;
                // Slack wire: sags to the floor and flattens.
                _visual.localPosition = start + Vector3.down * (WireHeight * 0.8f * k * k);
                _visual.localScale = new Vector3(startScale.x, startScale.y * (1f - 0.8f * k), startScale.z);
                yield return null;
            }
            _visual.gameObject.SetActive(false);
        }
    }
}
