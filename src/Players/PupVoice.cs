using System;
using GAT;
using UnityEngine;

namespace FamilyTimeMP
{
    /// <summary>
    /// Lets a pup say "Uncle!" in its own voice, see <see cref="UncleWord"/>. The game's Unity comes without the
    /// functions that read or make clips, so three sources play clips of the game and a filter shapes them. The first
    /// use plays them once without a sound to load them and to measure the sound card. Without all this there is
    /// only the bubble.
    /// </summary>
    internal sealed class PupVoice
    {
        private const float MeasureSeconds = 1.2f, Volume = 1.5f;

        /// <summary>Sits behind an AudioSource and changes what it plays.</summary>
        internal sealed class Filter : MonoBehaviour
        {
            public volatile int Frames;                // counted since the last reset
            public volatile UncleWord.Voice Voice;     // null: silence

            private void OnAudioFilterRead(float[] data, int channels)
            {
                if (channels < 1) return;
                Frames += data.Length / channels;
                UncleWord.Voice voice = Voice;
                if (voice != null) voice.Shape(data, channels);
                else Array.Clear(data, 0, data.Length);
            }
        }

        private AudioSource[] _sources;
        private Filter[] _filters;
        private GameObject _root;
        private bool _failed;
        private int _rate, _framesAtStart;
        private float _measureFrom, _until;

        public bool IsReady { get { return _rate != 0; } }

        /// <summary>Loads the clips and measures. Call it every frame while there is a world.</summary>
        public void Tick(Template pup)
        {
            if (_failed) return;
            float now = Time.realtimeSinceStartup;
            if (_sources == null)
            {
                if (!Prepare(pup)) Fail("the clips or the sound source of the game were not found");
                else _until = now + 10f;
                return;
            }
            if (_rate == 0) { Measure(now); return; }
            if (_until > 0f && now > _until) Quiet();
        }

        private bool Prepare(Template pup)
        {
            AudioSource template = GameAccess.PupSoundSource;
            if (template == null || pup == null) return false;
            AudioClip[] clips = new AudioClip[UncleWord.Parts.Length];
            for (int i = 0; i < clips.Length; i++)
            {
                clips[i] = Find(pup, UncleWord.Parts[i]);
                if (clips[i] == null) return false;
            }
            _root = new GameObject("FamilyTimeMP pup voice");
            UnityEngine.Object.DontDestroyOnLoad(_root);
            _sources = new AudioSource[clips.Length];
            _filters = new Filter[clips.Length];
            for (int i = 0; i < clips.Length; i++)
            {
                AudioSource source = _sources[i] = UnityEngine.Object.Instantiate(template, _root.transform, false);
                source.gameObject.SetActive(true);
                source.playOnAwake = false;
                source.Stop();
                source.clip = clips[i];
                source.loop = true;
                // Nearly silent, should the filter not work. Not 0: Unity may skip what nobody can hear.
                source.volume = 0.01f;
                source.spatialBlend = 0f;
                _filters[i] = source.gameObject.AddComponent<Filter>();
                source.Play();
            }
            return true;
        }

        private static AudioClip Find(Template pup, UncleWord.Part part)
        {
            for (int g = 0; pup.audioGroups != null && g < pup.audioGroups.Length; g++)
            {
                AudioGroup group = pup.audioGroups[g];
                for (int i = 0; group != null && group.clips != null && i < group.clips.Length; i++)
                    if (group.clips[i] != null && group.clips[i].name == part.Clip && Mathf.Abs(group.clips[i].length - part.ClipSeconds) < 0.01f) return group.clips[i];
            }
            return null;
        }

        private void Measure(float now)
        {
            int frames = _filters[0].Frames;
            if (_measureFrom == 0f)
            {
                if (frames > 0)
                {
                    _measureFrom = now;
                    _framesAtStart = frames;
                }
                else if (now > _until) Fail("the sound filter is not called");
                return;
            }
            if (now - _measureFrom < MeasureSeconds) return;
            _rate = UncleWord.Rate((frames - _framesAtStart) / (now - _measureFrom));
            if (_rate == 0)
            {
                _measureFrom = 0f; // the game had its sound paused, or the computer was busy: again
                return;
            }
            Log.Info("Pup voice is ready (" + _rate + " Hz).");
            for (int i = 0; i < _sources.Length; i++)
            {
                _sources[i].loop = false;
                _sources[i].spatialBlend = 1f;
                _sources[i].volume = 1f;
            }
            Quiet();
        }

        /// <summary>Says the word at a place. False when a pup is saying it already, or when it cannot be said.</summary>
        public bool Say(Vector3 position)
        {
            if (_rate == 0 || _failed || _until > 0f) return false;
            float tempo = UnityEngine.Random.Range(0.95f, 1.05f); // the game varies its voices as much
            for (int i = 0; i < _sources.Length; i++)
            {
                UncleWord.Part part = UncleWord.Parts[i];
                _sources[i].transform.position = position;
                _sources[i].pitch = part.Speed * tempo;
                _sources[i].time = part.Start;
                _filters[i].Voice = new UncleWord.Voice(part, _rate, tempo, Volume);
            }
            for (int i = 0; i < _sources.Length; i++) _sources[i].Play();
            _until = Time.realtimeSinceStartup + UncleWord.Seconds / tempo + 0.15f;
            return true;
        }

        private void Quiet()
        {
            _until = 0f;
            for (int i = 0; i < _sources.Length; i++)
            {
                if (_sources[i] != null) _sources[i].Stop();
                _filters[i].Voice = null;
            }
        }

        private void Fail(string reason)
        {
            Log.Warn("Pups show \"Uncle!\" but do not say it: " + reason + ".");
            Reset();
            _failed = true;
        }

        public void Reset()
        {
            if (_root != null) UnityEngine.Object.Destroy(_root);
            _root = null;
            _sources = null;
            _filters = null;
            _failed = false;
            _rate = 0;
            _measureFrom = _until = 0f;
        }
    }
}
