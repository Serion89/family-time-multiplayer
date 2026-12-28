using GAT;
using UnityEngine;

namespace FamilyTimeMP
{
    /// <summary>
    /// Receives the events inside Wolf Mama's animations on a puppet, where her own scripts are missing. The method
    /// names are the ones the game's animations call.
    /// </summary>
    internal sealed class MamaPuppet : MonoBehaviour
    {
        private const float ScareRadius = 5f, ScareSeconds = 5f;

        private WolfMama _source;
        private Session _session;

        public void Set(Session session, WolfMama source)
        {
            _session = session;
            _source = source;
        }

        public void Clap() { Play(GameAccess.MamaSound(_source, "Clap")); }

        public void Wow() { Play(GameAccess.MamaSound(_source, "Wow")); }

        public void PlayWoahLines() { Say(GameAccess.MamaLines(_source, true)); }

        public void PlaySensualLines() { Say(GameAccess.MamaLines(_source, false)); }

        /// <summary>Only her owner is shown what she smells.</summary>
        public void PointToAnimal() { }

        public void TriggerScareAttackers()
        {
            Play(GameAccess.MamaSound(_source, "Roar"));
            // The host leads the enemies, so there her roar has to work and not only sound.
            if (_session != null && _session.IsHost) _session.Creatures.Scare(transform.position, ScareRadius, ScareSeconds);
        }

        private void Play(AudioGroup sound)
        {
            if (sound != null && World.soundManager != null) World.soundManager.PlayAudioGroup(transform.position, sound);
        }

        private void Say(AudioVoiceLine[] lines)
        {
            if (lines == null || lines.Length == 0 || World.soundManager == null) return;
            AudioVoiceLine line = lines[Random.Range(0, lines.Length)];
            if (line != null && line.line != null) World.soundManager.PlayOneShot(transform.position + Vector3.up * 1.5f, line.line, line.volume);
        }
    }
}
