// Background music: the first clip in Resources/Music (Assets/Audio/Resources/Music/) loops 2D at musicVolume
// (0.22) times the director's Music bus. While any stalker chases (AudioDirector.AnyEnemyChasing, the same
// enemy list EnemyVoices uses) it ducks to chaseVolume (0.08) over duckSeconds (0.6 s) so the growls and
// shrieks cut through, and comes back over releaseSeconds (2 s) once the chase ends. No clip = silent.
using UnityEngine;

namespace Game.Audio
{
    [AddComponentMenu("")]
    public sealed class MusicBed : MonoBehaviour
    {
        public const string MusicPath = "Music";

        public float musicVolume = 0.22f;
        public float chaseVolume = 0.08f;
        public float duckSeconds = 0.6f;
        public float releaseSeconds = 2f;

        public AudioSource Source { get; private set; }
        public AudioClip Clip { get; private set; }
        /// <summary>0 = full music volume, 1 = fully ducked for a chase.</summary>
        public float Duck { get; private set; }

        AudioDirector _director;

        void Awake()
        {
            _director = GetComponent<AudioDirector>();
            var go = new GameObject("Music");
            go.transform.SetParent(transform, false);
            Source = go.AddComponent<AudioSource>();
            AudioDirector.Configure2D(Source);
            Source.loop = true;
            Source.priority = 0;
            AudioClip[] clips = ClipSlicer.LoadBank(MusicPath);
            Clip = clips.Length > 0 ? clips[0] : null;
        }

        void Start()
        {
            if (Clip == null) return;
            Source.clip = Clip;
            Source.volume = Target();
            Source.Play();
        }

        void Update()
        {
            if (Clip == null) return;
            bool chasing = _director != null && _director.AnyEnemyChasing();
            float rate = chasing ? 1f / Mathf.Max(0.01f, duckSeconds) : -1f / Mathf.Max(0.01f, releaseSeconds);
            Duck = Mathf.Clamp01(Duck + rate * Time.unscaledDeltaTime);
            Source.volume = Target();
        }

        float Target()
        {
            float bus = _director != null ? _director.BusVolume(AudioBus.Music) : 1f;
            return Mathf.Lerp(musicVolume, chaseVolume, Duck) * bus;
        }
    }
}
