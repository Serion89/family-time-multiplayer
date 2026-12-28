using System;
using System.Reflection;
using family;
using GAT;
using UnityEngine;

namespace FamilyTimeMP
{
    // The private members behind going to bed, and Wolf Mama.
    internal static partial class GameAccess
    {
        // ---- Going to bed ----

        private static readonly FieldInfo PromptNow = Field(typeof(PromptUI), "currentPrompt");
        private static readonly FieldInfo PromptAnswer = PromptNow == null ? null : Field(PromptNow.FieldType, "onConsent");
        private static readonly FieldInfo BedBusy = Field(typeof(BedManager), "sleepTransitionPending");
        private static readonly FieldInfo BedMama = Field(typeof(BedManager), "sleepWolfMamaInBed");
        private static readonly MethodInfo BedSleep = Method(typeof(BedManager), "BeginSleep");
        private static BedManager _beds;

        /// <summary>Whether the night can wait until every player is in bed.</summary>
        public static bool CanShareNight { get { return PromptAnswer != null && BedBusy != null && BedSleep != null; } }

        private static BedManager Beds
        {
            get
            {
                if (_beds == null) _beds = UnityEngine.Object.FindFirstObjectByType<BedManager>();
                return _beds;
            }
        }

        /// <summary>The local player's Wolf Mama lies in a bed.</summary>
        public static bool MamaInBed { get { return WolfMama.ActiveInstance != null && Beds != null && Beds.IsWolfMamaInBed; } }

        /// <summary>
        /// Puts <paramref name="answer"/> between a question that a bed asks and the bed. It gets the bed's own
        /// answer method and the player's choice. False when no bed is asking, or this was done already.
        /// </summary>
        public static bool TakeBedQuestion(Action<Action<bool>, bool> answer)
        {
            object prompt = World.promptUI == null ? null : PromptNow.GetValue(World.promptUI);
            Action<bool> original = prompt == null ? null : PromptAnswer.GetValue(prompt) as Action<bool>;
            if (original == null || !(original.Target is BedManager)) return false;
            PromptAnswer.SetValue(prompt, (Action<bool>)delegate (bool yes) { answer(original, yes); });
            return true;
        }

        /// <summary>Says yes to a bed's question, but keeps the bed from starting the night.</summary>
        public static void AnswerWithoutSleeping(Action<bool> original)
        {
            object bed = original.Target;
            bool busy = (bool)BedBusy.GetValue(bed);
            BedBusy.SetValue(bed, true); // then BeginSleep returns at once
            try { original(true); }
            finally { BedBusy.SetValue(bed, busy); }
        }

        private static readonly FieldInfo AwakePups = Field(typeof(GATStateDisplayUI), "_agentsNotSleepingCount");
        private static readonly FieldInfo AwakeChanged = Field(typeof(GATStateDisplayUI), "onAgentsNotSleepingCountChanged");
        private static int _awakeTold = -1;

        /// <summary>
        /// The game counts every pup that is not in bed. A player is only asked about their own. The game counts
        /// again now and then, so this is called every frame.
        /// </summary>
        public static void SetAwakePups(int count)
        {
            GATStateDisplayUI display = World.stateDisplayUI;
            if (AwakePups == null || display == null || display.GetAgentsNotSleepingCount() == count) return;
            AwakePups.SetValue(display, count);
            if (count == _awakeTold) return;
            _awakeTold = count;
            Action<int> changed = Read<Action<int>>(AwakeChanged, display, null);
            if (changed != null) changed(count); // an open question about it shows the number
        }

        /// <summary>Host: starts the night. A Wolf Mama and pups of any player count.</summary>
        public static bool BeginNight(bool anyMamaInBed, bool anyPupAwake)
        {
            if (Beds == null || !IsPlaying || IsSerializerBusy) return false;
            SetAwakePups(anyPupAwake ? 1 : 0);
            BedSleep.Invoke(Beds, null);
            bool started = GameSession.Instance != null && !GameSession.Instance.IsPlaying;
            if (started && anyMamaInBed && BedMama != null) BedMama.SetValue(Beds, true);
            return started;
        }

        // ---- Wolf Mama ----

        private static readonly FieldInfo MamaAngry = Field(typeof(WolfMama), "angry");

        private static readonly FieldInfo MamaWoah = Field(typeof(WolfMama), "woahLines");
        private static readonly FieldInfo MamaSensual = Field(typeof(WolfMama), "sensualLines");
        private static readonly FieldInfo MamaClap = Field(typeof(WolfMamaIdleBehaviors), "clapAudioGroup");
        private static readonly FieldInfo MamaWow = Field(typeof(WolfMamaIdleBehaviors), "wowAudioGroup");
        private static readonly FieldInfo MamaRoar = Field(typeof(WolfMamaAnimalBehavior), "roarAudioGroup");
        private static readonly FieldInfo StateName = Field(typeof(AnimatorStateInfo), "m_Name");

        /// <summary>The number of an animation. The game's Unity comes without the property for it.</summary>
        public static int AnimationOf(AnimatorStateInfo state) { return StateName == null ? 0 : (int)StateName.GetValue(state); }

        public static AudioGroup MamaSound(WolfMama mama, string which)
        {
            if (mama == null) return null;
            return which == "Roar" ? Read<AudioGroup>(MamaRoar, mama.GetComponent<WolfMamaAnimalBehavior>(), null)
                : Read<AudioGroup>(which == "Clap" ? MamaClap : MamaWow, mama.GetComponent<WolfMamaIdleBehaviors>(), null);
        }

        public static AudioVoiceLine[] MamaLines(WolfMama mama, bool woah) { return Read<AudioVoiceLine[]>(woah ? MamaWoah : MamaSensual, mama, null); }

        public static bool IsAngry(WolfMama mama) { return Read(MamaAngry, mama, false); }

        /// <summary>Moves the local player's own Wolf Mama. False while the game is not ready for it.</summary>
        public static bool PlaceMama(WolfMama mama, Vector3 position, Vector3 forward)
        {
            Handle handle;
            RigidTransformBridge bridge = mama.GetComponent<RigidTransformBridge>();
            if (bridge == null || bridge.Rigid == null || World.fakeGATManager == null || World.gat == null || !mama.TryGetHandle(out handle)) return false;
            if (bridge.Rigid.IsCarried || MamaInBed) return true;
            forward.y = 0f;
            forward = forward.sqrMagnitude < 0.001f ? Vector3.forward : forward.normalized;
            Quaternion rotation = Quaternion.LookRotation(forward, Vector3.up);
            bridge.Rigid.SetPosition(position);
            bridge.Rigid.SetRotation(rotation);
            mama.SetTransformForward(forward);
            World.fakeGATManager.SetImmediatePose(handle, position, forward, Vector3.up);
            World.gat.SetInstanceMatrix(handle, Matrix4x4.TRS(position, rotation, Vector3.one), true, true, true);
            return true;
        }
    }
}
