using GAT;
using UnityEngine;

namespace FamilyTimeMP
{
    /// <summary>Time of day and rain. Only the host's clock runs; a guest's DayManager is switched off while connected.</summary>
    internal sealed class TimeSync : SyncModule
    {
        private DayManager _days;
        private GameAccess.DayState _state;
        private bool _hasState;
        private float _timer;

        public TimeSync(Session session) : base(session) { }

        public bool HostIsSleeping { get; private set; }

        public override void Begin()
        {
            _days = World.dayManager;
            _hasState = false;
            _timer = 1f;
        }

        public override void End()
        {
            if (_days != null && !Session.IsHost) _days.enabled = true;
            _days = null;
            HostIsSleeping = false;
        }

        public override void Tick(float dt)
        {
            if (_days == null) return;
            if (!Session.IsHost)
            {
                if (!_hasState) return;
                // While the guest sleeps, its bed drives the clock. The host's world replaces it afterwards.
                bool sleeping = family.GameSession.Instance != null && family.GameSession.Instance.IsSleeping;
                _days.enabled = sleeping;
                if (sleeping)
                {
                    // The night the guest's own game plays through must not end in its own game over.
                    if (WolfMama.ActiveInstance != null) WolfMama.ActiveInstance.ResetRagePoints();
                    return;
                }
                if (_state.Moving) _state.Timer += dt;
                GameAccess.SetDay(_days, _state);
                return;
            }
            _timer += dt;
            if (_timer < 1f || !Session.HasGuests) return;
            _timer = 0f;
            GameAccess.DayState day = GameAccess.GetDay(_days);
            Session.SendWorld(Protocol.Packet(PacketType.TimeState).Int(day.Day).Float(day.Start).Float(day.End).Float(day.Timer).Bool(day.Moving)
                .Bool(World.weatherManager != null && World.weatherManager.IsRaining)
                .Bool(family.GameSession.Instance != null && family.GameSession.Instance.IsSleeping), 0, true);
        }

        public override bool Handle(PacketType type, int sender, ByteReader reader)
        {
            if (type != PacketType.TimeState) return false;
            if (Session.IsHost) return true;
            GameAccess.DayState day = new GameAccess.DayState
            {
                Day = reader.Int(), Start = Mathf.Repeat(reader.Float(), 24f), End = Mathf.Repeat(reader.Float(), 24f),
                Timer = reader.Float(), Moving = reader.Bool()
            };
            bool rain = reader.Bool();
            HostIsSleeping = reader.Bool();
            if (_days == null || !GameAccess.CanControlTime) return true;
            // Our own clock is close enough for small differences, and does not jitter.
            if (_hasState && day.Day == _state.Day && day.Start == _state.Start && day.Moving == _state.Moving
                && Mathf.Abs(day.Timer - _state.Timer) < 1.5f) day.Timer = _state.Timer;
            _state = day;
            _hasState = true;
            WeatherManager weather = World.weatherManager;
            if (weather != null && weather.IsRaining != rain)
            {
                if (rain) weather.StartRain();
                else weather.StopRain();
            }
            return true;
        }
    }
}
