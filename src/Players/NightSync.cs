using System;
using System.Collections.Generic;
using GAT;
using UnityEngine;

namespace FamilyTimeMP
{
    /// <summary>
    /// The night starts when every player is in bed. A bed asks its questions as always. The last "yes" puts the
    /// player to bed instead of ending the day; the others learn it from the pose that travels with the position.
    /// The host starts the night once everybody lies down. Walking away gets a player up again.
    /// </summary>
    internal sealed class NightSync
    {
        private const float GetUpDistance = 2f;

        private readonly Session _session;
        private readonly PlayerSync _people;
        private readonly Action<Action<bool>, bool> _answer;
        private readonly List<int> _parents = new List<int>(); // players whose Wolf Mama is in bed
        private Vector3 _bedAt;
        private int _bedDay;
        private float _nextTry;

        public NightSync(Session session, PlayerSync people)
        {
            _session = session;
            _people = people;
            _answer = Answer;
        }

        /// <summary>The local player waits in bed.</summary>
        public bool InBed { get; private set; }

        private static int Day { get { return World.dayManager == null ? 0 : World.dayManager.Day; } }

        // Someone who still loads the world cannot keep the others awake.
        private bool Alone
        {
            get
            {
                foreach (PlayerInfo player in _session.Players.Values) if (!player.IsLocal && player.IsInWorld) return false;
                return true;
            }
        }

        public void Tick(PlayerController player)
        {
            if (!GameAccess.CanShareNight) return;
            if (!Alone) GameAccess.TakeBedQuestion(_answer);
            if (!InBed) return;
            if (Day != _bedDay || !GameAccess.IsPlaying) InBed = false;
            else if ((player.CachedInstancePosition - _bedAt).sqrMagnitude > GetUpDistance * GetUpDistance)
            {
                InBed = false;
                _session.Notify("You got up.");
            }
            else if (_session.IsHost) TryNight();
        }

        private void Answer(Action<bool> original, bool yes)
        {
            if (!yes || Alone || _session.State != SessionState.InWorld)
            {
                InBed = false;
                original(yes);
                return;
            }
            GameAccess.AnswerWithoutSleeping(original);
            if (GameAccess.TakeBedQuestion(_answer)) return; // the bed has another question
            PlayerController player = World.playerController;
            if (player == null) return;
            InBed = true;
            _bedAt = player.CachedInstancePosition;
            _bedDay = Day;
            _nextTry = 0f;
            _session.Notify("You are in bed. The night starts when everybody is. Walk away to get up.");
        }

        private void TryNight()
        {
            if (Time.unscaledTime < _nextTry || _session.Transfer.IsBusy) return;
            bool mama = GameAccess.MamaInBed, awake = _session.Creatures.AwakePups > 0;
            _parents.Clear();
            if (mama) _parents.Add(_session.LocalId);
            foreach (PlayerInfo player in _session.Players.Values)
            {
                if (player.IsLocal || !player.IsInWorld) continue;
                RemotePlayer remote = _people.Find(player.Id);
                if (remote == null || !remote.InBed) return;
                mama |= remote.MamaInBed;
                awake |= remote.PupsAwake;
                if (remote.MamaInBed) _parents.Add(player.Id);
            }
            _nextTry = Time.unscaledTime + 1f;
            if (!GameAccess.BeginNight(mama, awake)) return;
            InBed = false;
            _session.Creatures.NightBegins(_parents);
        }

        public void Reset() { InBed = false; }
    }
}
