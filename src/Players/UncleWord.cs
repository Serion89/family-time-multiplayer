using System;

namespace FamilyTimeMP
{
    /// <summary>
    /// The game's pups never say "uncle". The word is put together from sounds of words they do say, while the
    /// player's own game plays them. So it is their own voice, and the mod contains no audio of the game. Three
    /// clips start together; of each one only a short part is let through. Needs no running game.
    /// </summary>
    internal static class UncleWord
    {
        internal sealed class Part
        {
            public string Clip;
            public float ClipSeconds;             // length of the clip the times were measured in; an update may bring another
            public float At;                      // when the part starts in the word
            public float From, To;                // the part of the clip
            public float Speed;                   // also changes the pitch
            public float Gain, FadeIn, FadeOut;
            public float LowCut, HighCut;         // filters in Hz, 0 = off

            /// <summary>Where the clip has to start so that the part arrives in time.</summary>
            public float Start { get { return Math.Max(0f, From - At * Speed); } }

            public float Seconds { get { return (To - From) / Speed; } }
        }

        public static readonly Part[] Parts =
        {
            // "uh-ng" from "mama": the voice goes from the vowel into the hum by itself.
            new Part { Clip = "mama1", ClipSeconds = 0.731f, At = 0f, From = 0.205f, To = 0.392f, Speed = 1.12f, Gain = 1f, FadeIn = 0.012f, FadeOut = 0.02f },
            // "k": a short silence, then the pop of "uppie" without its low part.
            new Part { Clip = "uppie1", ClipSeconds = 0.655f, At = 0.2042f, From = 0.196f, To = 0.228f, Speed = 0.96f, Gain = 3.2f, FadeIn = 0.002f, FadeOut = 0.012f, LowCut = 1300f, HighCut = 5200f },
            // "-le" from "wahoo": a falling "oo" that gets darker towards the end.
            new Part { Clip = "wahoo2", ClipSeconds = 1.32f, At = 0.224f, From = 0.785f, To = 1.03f, Speed = 0.96f, Gain = 1.9f, FadeIn = 0.016f, FadeOut = 0.09f, HighCut = 1500f }
        };

        public const float Seconds = 0.49f;

        /// <summary>Shapes the sound of one clip while it plays. Runs on the sound thread.</summary>
        internal sealed class Voice
        {
            private readonly Part _part;
            private readonly float _step, _lead, _volume, _lowCut;
            private readonly float[] _low = new float[8], _high = new float[8], _high2 = new float[8];
            private float _highCut;
            private int _frame;

            /// <param name="rate">Samples per second of the sound card.</param>
            /// <param name="tempo">1 plays the word as it was made. Higher is faster and higher.</param>
            public Voice(Part part, int rate, float tempo, float volume)
            {
                _part = part;
                _step = tempo / rate;
                _lead = (part.From - part.Start) / part.Speed;
                _volume = volume * part.Gain;
                _lowCut = part.LowCut > 0f ? Smooth(part.LowCut) : 0f;
            }

            private float Smooth(float hertz) { return 1f - (float)Math.Exp(-6.2831853 * hertz * _step); }

            public void Shape(float[] data, int channels)
            {
                for (int i = 0; i + channels <= data.Length; i += channels, _frame++)
                {
                    float time = _frame * _step - _lead, left = _part.Seconds - time;
                    bool heard = time >= 0f && left > 0f;
                    if (heard && _part.HighCut > 0f && (_highCut == 0f || (_frame & 31) == 0))
                        _highCut = Smooth(_part.HighCut * (1f + 3f * Math.Max(0f, 1f - time / 0.12f)));
                    float gain = heard ? _volume * Math.Min(1f, time / _part.FadeIn) * Math.Min(1f, left / _part.FadeOut) : 0f;
                    for (int c = 0; c < channels; c++)
                    {
                        float value = data[i + c];
                        if (!heard || c >= _low.Length)
                        {
                            data[i + c] = 0f;
                            continue;
                        }
                        if (_lowCut > 0f)
                        {
                            _low[c] += (value - _low[c]) * _lowCut;
                            value -= _low[c];
                        }
                        if (_highCut > 0f)
                        {
                            _high[c] += (value - _high[c]) * _highCut;
                            _high2[c] += (_high[c] - _high2[c]) * _highCut;
                            value = _high2[c];
                        }
                        data[i + c] = value * gain;
                    }
                }
            }
        }

        private static readonly int[] Rates = { 44100, 48000, 88200, 96000, 192000 };

        /// <summary>The usual sample rate closest to a measured one, or 0 when none is close.</summary>
        public static int Rate(float measured)
        {
            int best = 0;
            for (int i = 0; i < Rates.Length; i++) if (Math.Abs(Rates[i] - measured) < Math.Abs((best == 0 ? 1e9f : best) - measured)) best = Rates[i];
            return Math.Abs(best - measured) < best * 0.12f ? best : 0;
        }
    }
}
