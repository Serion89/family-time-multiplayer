using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using family;
using GAT;
using UnityEngine;

namespace FamilyTimeMP
{
    /// <summary>
    /// Every use of the game's private members, in one place. A game update can only break the mod here:
    /// a missing member is logged once by name at startup and its feature falls back or turns off.
    /// </summary>
    internal static partial class GameAccess
    {
        private const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

        private static readonly FieldInfo PlayerYaw = Field(typeof(PlayerController), "yaw");
        private static readonly FieldInfo PlayerPitch = Field(typeof(PlayerController), "pitch");
        private static readonly FieldInfo PlayerCrouch = Field(typeof(PlayerController), "_isCrouching");
        private static readonly FieldInfo PlayerSprint = Field(typeof(PlayerController), "_isSprinting");
        private static readonly FieldInfo DayNumber = Field(typeof(DayManager), "day");
        private static readonly FieldInfo DayStart = Field(typeof(DayManager), "startTimeOfDay");
        private static readonly FieldInfo DayEnd = Field(typeof(DayManager), "endTimeOfDay");
        private static readonly FieldInfo DayTimer = Field(typeof(DayManager), "timer");
        private static readonly FieldInfo DayMoving = Field(typeof(DayManager), "isMoving");
        private static readonly FieldInfo DayLength = Field(typeof(DayManager), "targetLength");
        private static readonly MethodInfo DayApply = Method(typeof(DayManager), "ApplyCurrentTimeOfDay");
        private static readonly FieldInfo ActivePlans = Field(typeof(BuildPlanManager), "activeBuildPlans");
        private static readonly FieldInfo PlanCreated = Field(typeof(BuildPlanManager), "onBuildPlanCreated");
        private static readonly FieldInfo CachedCreatures = Field(typeof(GATChunkManager), "cachedInstances");
        private static readonly FieldInfo Release = Field(typeof(WorldSerializer), "releaseSettings");
        private static readonly MethodInfo SaveSections = Method(typeof(WorldSerializer), "SaveSectionsRoutine");
        private static readonly MethodInfo StartOperation = Method(typeof(WorldSerializer), "StartOperation");
        private static readonly FieldInfo Registrations = Field(typeof(WorldSerializer), "registrations");
        private static readonly FieldInfo RegistrationsById = Field(typeof(WorldSerializer), "registrationsById");
        private static readonly FieldInfo BookCanvas = Field(typeof(PauseMenuBook), "bookCanvas");
        private static readonly FieldInfo BookMainMenu = Field(typeof(PauseMenuBook), "mainMenu");
        private static readonly FieldInfo BookNewGame = Field(typeof(PauseMenuBook), "newGame");
        private static readonly MethodInfo BookShowPage = Method(typeof(PauseMenuBook), "ShowPage");
        private static readonly MethodInfo PauseToggle = Method(typeof(PlayerController), "TogglePauseMenu");
        private static readonly FieldInfo LoadSucceeded = Field(typeof(WorldSerializer.LoadReport), "<Succeeded>k__BackingField");
        private static readonly FieldInfo MenuMessage = Field(typeof(GameSession), "pendingMenuMessage");

        private static FieldInfo Field(Type type, string name)
        {
            FieldInfo field = type.GetField(name, Any);
            if (field == null) Log.Warn("This game version has no " + type.Name + "." + name + ".");
            return field;
        }

        private static MethodInfo Method(Type type, string name)
        {
            MethodInfo method = type.GetMethod(name, Any);
            if (method == null) Log.Warn("This game version has no " + type.Name + "." + name + "().");
            return method;
        }

        private static T Read<T>(FieldInfo field, object target, T fallback)
        {
            return field == null || target == null ? fallback : (T)field.GetValue(target);
        }

        private static void Write(FieldInfo field, object target, object value)
        {
            if (field != null) field.SetValue(target, value);
        }

        // ---- Session ----

        public static bool LastLoadSucceeded
        {
            get
            {
                WorldSerializer serializer = World.worldSerializer;
                return serializer != null && serializer.LastLoadReport != null && Read(LoadSucceeded, serializer.LastLoadReport, true);
            }
        }

        public static bool IsPlaying
        {
            get { return GameSession.Instance != null && GameSession.Instance.IsPlaying; }
        }

        /// <summary>True while a world is being loaded or generated. Events raised now are not player actions.</summary>
        public static bool IsLoading
        {
            get
            {
                WorldSerializer serializer = World.worldSerializer;
                return serializer == null || serializer.isLoadingInProgress
                    || (GameSession.Instance != null && GameSession.Instance.State == GameSessionState.Loading);
            }
        }

        public static bool IsSerializerBusy
        {
            get { return World.worldSerializer == null || World.worldSerializer.IsBusy; }
        }

        /// <summary>The number in the game's release label. Worlds of different builds are not compatible. 0 when unknown.</summary>
        public static int GameBuild
        {
            get
            {
                object settings = Read<object>(Release, World.worldSerializer, null);
                if (settings == null) return 0;
                FieldInfo build = settings.GetType().GetField("build", Any);
                return build == null ? 0 : Convert.ToInt32(build.GetValue(settings));
            }
        }

        /// <summary>Reloads the scene, which is how the game itself returns to its menu.</summary>
        public static void ReturnToMenu(string message)
        {
            GameSession session = GameSession.Instance;
            if (session == null) return;
            if (!string.IsNullOrEmpty(message)) Write(MenuMessage, null, message);
            UnityEngine.SceneManagement.SceneManager.LoadScene(session.gameObject.scene.name);
        }

        // ---- The menu book ----

        public struct BookParts
        {
            public RectTransform Canvas;
            public GameObject MainMenu, NewGame;
        }

        public static BookParts GetBookParts(PauseMenuBook book)
        {
            return new BookParts { Canvas = Read<RectTransform>(BookCanvas, book, null), MainMenu = Read<GameObject>(BookMainMenu, book, null), NewGame = Read<GameObject>(BookNewGame, book, null) };
        }

        public static void ShowBookPage(PauseMenuBook book, GameObject page)
        {
            if (BookShowPage != null) BookShowPage.Invoke(book, new object[] { page });
        }

        /// <summary>Opens or closes the book while playing.</summary>
        public static void TogglePauseMenu()
        {
            if (PauseToggle != null && World.playerController != null) PauseToggle.Invoke(World.playerController, null);
        }

        // ---- Player ----

        public static float Yaw(PlayerController player) { return Read(PlayerYaw, player, 0f); }
        public static float Pitch(PlayerController player) { return Read(PlayerPitch, player, 0f); }
        public static bool Crouching(PlayerController player) { return Read(PlayerCrouch, player, false); }
        public static bool Sprinting(PlayerController player) { return Read(PlayerSprint, player, false); }

        // ---- Time ----

        public struct DayState
        {
            public int Day;
            public float Start, End, Timer;
            public bool Moving;
        }

        public static bool CanControlTime
        {
            get { return DayNumber != null && DayStart != null && DayEnd != null && DayTimer != null && DayMoving != null && DayApply != null; }
        }

        public static DayState GetDay(DayManager manager)
        {
            return new DayState
            {
                Day = manager.Day,
                Start = Read(DayStart, manager, 6f),
                End = Read(DayEnd, manager, 18f),
                Timer = Read(DayTimer, manager, 0f),
                Moving = Read(DayMoving, manager, true)
            };
        }

        public static void SetDay(DayManager manager, DayState state)
        {
            Write(DayNumber, manager, state.Day);
            Write(DayStart, manager, state.Start);
            Write(DayEnd, manager, state.End);
            Write(DayTimer, manager, Mathf.Clamp(state.Timer, 0f, Read(DayLength, manager, 600f)));
            Write(DayMoving, manager, state.Moving);
            DayApply.Invoke(manager, null);
        }

        // ---- Building ----

        public static BuildPlanManager.BuildPlan FindPlan(int template, Vector3Int cell, BuildPart.Rotation rotation)
        {
            List<BuildPlanManager.BuildPlan> plans = Read<List<BuildPlanManager.BuildPlan>>(ActivePlans, World.buildPlanManager, null);
            if (plans == null) return null;
            for (int i = 0; i < plans.Count; i++)
            {
                if (plans[i].templateIndex == template && plans[i].gridPosition == cell && plans[i].rotation == rotation) return plans[i];
            }
            return null;
        }

        /// <summary>
        /// Shows another player's blueprint. Only the game itself hears of it: other mods act on the blueprints of
        /// their own player, and a change to this one would stay on a single machine.
        /// </summary>
        public static bool ShowPlan(int template, Vector3Int cell, BuildPart.Rotation rotation)
        {
            BuildPlanManager manager = World.buildPlanManager;
            Action<BuildPlanManager.BuildPlan> all = Read<Action<BuildPlanManager.BuildPlan>>(PlanCreated, manager, null), game = null;
            if (all == null) return manager.CreateBuildPlan(template, cell, rotation, 1f);
            foreach (Delegate listener in all.GetInvocationList())
                if (listener.Method.DeclaringType.Assembly == typeof(BuildPlanManager).Assembly) game += (Action<BuildPlanManager.BuildPlan>)listener;
            PlanCreated.SetValue(manager, game);
            try { return manager.CreateBuildPlan(template, cell, rotation, 1f); }
            finally { PlanCreated.SetValue(manager, all); }
        }

        public static List<BuildPlanManager.BuildPlan> PlansAt(Vector3Int cell)
        {
            List<BuildPlanManager.BuildPlan> plans = Read<List<BuildPlanManager.BuildPlan>>(ActivePlans, World.buildPlanManager, null);
            return plans == null ? new List<BuildPlanManager.BuildPlan>() : plans.FindAll(delegate (BuildPlanManager.BuildPlan p) { return p.gridPosition == cell; });
        }

        // ---- Hands ----

        private static readonly FieldInfo HandSlot = Field(typeof(HandService), "handSlot");
        private static readonly FieldInfo CarrySlots = Field(typeof(HandService), "carrySlots");
        private static FieldInfo _slotRigid;

        /// <summary>The items in the player's hands, without the new list the game's own method makes every call.</summary>
        public static void CarriedRigids(HandService hand, List<RigidTransform> into)
        {
            into.Clear();
            if (hand == null) return;
            if (HandSlot == null || CarrySlots == null)
            {
                into.AddRange(hand.CollectAllCarriedRigids());
                return;
            }
            if (hand.HandCarriedRigid != null) into.Add(hand.HandCarriedRigid);
            IList slots = CarrySlots.GetValue(hand) as IList;
            for (int i = 0; slots != null && i < slots.Count; i++)
            {
                object slot = slots[i];
                if (slot == null) continue;
                if (_slotRigid == null) _slotRigid = Field(slot.GetType(), "activeRigid");
                RigidTransform body = Read<RigidTransform>(_slotRigid, slot, null);
                if (body != null) into.Add(body);
            }
        }

        // ---- Saving ----

        /// <summary>
        /// Saves the world to any path without the fade, the sound and the "last save" bookkeeping of a normal save.
        /// Falls back to a normal save under <paramref name="fallbackName"/> when the game changed.
        /// </summary>
        public static void SaveQuietly(string path, string fallbackName, Action<bool, string> done)
        {
            WorldSerializer serializer = World.worldSerializer;
            if (SaveSections == null || StartOperation == null || SaveSections.GetParameters().Length != 3 || StartOperation.GetParameters().Length != 3)
            {
                string normalPath = Path.Combine(WorldSerializer.GetSessionsFolder(), fallbackName + WorldSerializer.SaveExtension);
                serializer.Save(fallbackName, delegate (bool ok) { done(ok, normalPath); });
                return;
            }
            Action<bool> callback = delegate (bool ok) { done(ok, path); };
            object routine = SaveSections.Invoke(serializer, new object[] { fallbackName, null, path });
            StartOperation.Invoke(serializer, new object[] { routine, callback, false });
        }

        /// <summary>
        /// Removes a section that was registered with WorldSerializer.Register. Without this the game would report
        /// the section as missing in every normal save.
        /// </summary>
        public static void UnregisterSection(string id)
        {
            WorldSerializer serializer = World.worldSerializer;
            IDictionary byId = Read<IDictionary>(RegistrationsById, serializer, null);
            IList list = Read<IList>(Registrations, serializer, null);
            if (byId == null || list == null || !byId.Contains(id)) return;
            list.Remove(byId[id]);
            byId.Remove(id);
        }

        public static bool CanEmbedSection { get { return Registrations != null && RegistrationsById != null; } }
    }
}
