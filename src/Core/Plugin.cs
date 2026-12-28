using System;
using System.Collections.Generic;
using System.IO;
using GAT;
using UnityEngine;
using UnityEngine.InputSystem;

namespace FamilyTimeMP
{
    /// <summary>Entry point. RuntimeInitializeOnLoads.json makes the game call <see cref="Initialize"/> after its scene loaded.</summary>
    public sealed class Plugin : MonoBehaviour
    {
        // The game stores these reasons in a set, so an unusual value cannot clash with the game or another mod.
        private const PlayerController.ReasonToShowCursor CursorReason = (PlayerController.ReasonToShowCursor)7001;

        private struct Delayed { public float Time; public int Frame; public Action Action; }

        internal static Plugin Instance { get; private set; }

        /// <summary>FamilyTime_Data/Multiplayer: settings, log, third-party mods and player positions.</summary>
        internal static string Folder { get; private set; }

        internal ModConfig Config { get; private set; }
        internal Session Session { get; private set; }
        internal LanDiscovery Lan { get; private set; }
        internal Hud Hud { get; private set; }
        internal Menu Menu { get; private set; }

        /// <summary>Time the mod needed in the last frame, in milliseconds.</summary>
        internal float FrameCost { get; private set; }

        private readonly List<Delayed> _delayed = new List<Delayed>();
        private ModLoader _mods;
        private Key _menuKey, _chatKey, _interactKey;
        private readonly Key[] _actionKeys = new Key[5]; // marker, then the emotes in PlayerSync's order
        private bool _uiHasInput;
        private InputActionMap _blockedMap;
        private bool _errorShown;

        public static void Initialize()
        {
            if (Instance != null) return;
            GameObject root = new GameObject("FamilyTimeMP");
            DontDestroyOnLoad(root);
            root.AddComponent<Plugin>();
        }

        private void Awake()
        {
            Instance = this;
            Folder = Path.Combine(Background.DataPath, "Multiplayer");
            Directory.CreateDirectory(Folder);
            Log.Open(Path.Combine(Folder, "multiplayer.log"));
            Log.Info("Family Time Multiplayer " + MultiplayerApi.ModVersion + ", protocol " + Protocol.Version + ", API " + MultiplayerApi.ApiVersion);
            Config = new ModConfig(Path.Combine(Folder, "config.ini"));
            _menuKey = ParseKey(Config.MenuKey, Key.F4);
            _chatKey = ParseKey(Config.ChatKey, Key.T);
            _actionKeys[0] = ParseKey(Config.MarkerKey, Key.G);
            _actionKeys[PlayerSync.Wave] = ParseKey(Config.WaveKey, Key.Z);
            _actionKeys[PlayerSync.Point] = ParseKey(Config.PointKey, Key.X);
            _actionKeys[PlayerSync.Cheer] = ParseKey(Config.CheerKey, Key.C);
            _actionKeys[PlayerSync.Sit] = ParseKey(Config.SitKey, Key.V);
            _interactKey = ParseKey(Config.InteractKey, Key.H);
            Lan = new LanDiscovery();
            _mods = new ModLoader();
            Session = new Session(Config, _mods, Lan);
            MultiplayerApi.Session = Session;
            Hud = new Hud(this);
            Menu = new Menu(this);
            Session.Notice += Hud.AddLine;
            Session.Chat += Hud.AddChat;
            Session.Ended += Menu.OnSessionEnded;
            WorldTransfer.DeleteGuestFiles(); // left over from a crash
            _mods.LoadAll(Path.Combine(Folder, "Mods"));
        }

        private static Key ParseKey(string name, Key fallback)
        {
            try { return (Key)Enum.Parse(typeof(Key), name, true); }
            catch (ArgumentException)
            {
                Log.Warn("Unknown key in config.ini: " + name);
                return fallback;
            }
        }

        /// <summary>Runs an action on the main thread after some time, at the earliest in the next frame.</summary>
        internal void RunLater(float seconds, Action action)
        {
            _delayed.Add(new Delayed { Time = Time.unscaledTime + seconds, Frame = Time.frameCount, Action = action });
        }

        private void Update()
        {
            float start = Time.realtimeSinceStartup;
            try
            {
                RunDelayed();
                Session.Tick(Time.unscaledDeltaTime);
                PupLedger.Tick();
                ReadKeys();
                UpdateInputOwner();
                Hud.Tick();
                Menu.Tick();
            }
            catch (Exception ex)
            {
                // Once is enough: the same error would fill the log 60 times per second.
                if (!_errorShown) Log.Error("Update failed", ex);
                _errorShown = true;
            }
            FrameCost = (Time.realtimeSinceStartup - start) * 1000f;
            Background.KeepRunning(Session.State != SessionState.Offline);
            _mods.Update();
        }

        private void RunDelayed()
        {
            for (int i = 0; i < _delayed.Count; i++)
            {
                Delayed d = _delayed[i];
                if (Time.unscaledTime < d.Time || Time.frameCount <= d.Frame) continue;
                _delayed.RemoveAt(i--);
                d.Action();
            }
        }

        private void ReadKeys()
        {
            Keyboard keyboard = Keyboard.current;
            if (keyboard == null) return;
            bool typing = PlayerController.IsTypingInInputField;
            if (Hud.IsChatOpen)
            {
                if (keyboard[Key.Enter].wasPressedThisFrame || keyboard[Key.NumpadEnter].wasPressedThisFrame) Hud.CloseChat(true);
                else if (keyboard[Key.Escape].wasPressedThisFrame) Hud.CloseChat(false);
                return;
            }
            // Letters go to the text field. Function keys always work.
            if (typing && _menuKey < Key.F1) return;
            if (keyboard[_menuKey].wasPressedThisFrame) Menu.Toggle();
            else if (!typing && Session.State == SessionState.InWorld && GameAccess.IsPlaying && !PlayerController.showCursor.value)
            {
                // showCursor covers the book, prompts and every other menu of the game.
                if (keyboard[_chatKey].wasPressedThisFrame) Hud.OpenChat();
                else ReadActionKeys(keyboard);
            }
        }

        private void ReadActionKeys(Keyboard keyboard)
        {
            if (keyboard[_interactKey].wasPressedThisFrame && !GameUses(_interactKey))
            {
                Session.People.Social.Interact();
                return;
            }
            for (int i = 0; i < _actionKeys.Length; i++)
            {
                if (!keyboard[_actionKeys[i]].wasPressedThisFrame || GameUses(_actionKeys[i])) continue;
                if (i == 0) PointAtView();
                else if (Session.People.StartEmote(i)) Hud.AddLine(i == PlayerSync.Wave ? "You wave." : i == PlayerSync.Point ? "You point."
                    : i == PlayerSync.Cheer ? "You cheer." : "You sit down.");
                return;
            }
        }

        // The player can give the game's actions other keys. Then the game keeps the key.
        private static bool GameUses(Key key)
        {
            PlayerController player = World.playerController;
            if (player == null) return false;
            string name = key.ToString();
            string path = "<Keyboard>/" + char.ToLowerInvariant(name[0]) + name.Substring(1);
            InputActionMap map = player.InputActionsAsset.FindActionMap("User", false);
            if (map == null) return false;
            foreach (InputBinding binding in map.bindings)
                if (string.Equals(binding.effectivePath, path, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        private void PointAtView()
        {
            Camera camera = Camera.main;
            World.HitInfo hit;
            if (camera != null && World.Raycast(camera.transform.position, camera.transform.forward, 150f, out hit))
                Session.People.PlaceMarker(hit.point, Session.People.Social.Describe(camera.transform.position, hit));
        }

        // While the chat is open the game must not react to the keyboard. The book does this by itself.
        private void UpdateInputOwner()
        {
            PlayerController player = World.playerController;
            bool wanted = Hud.IsChatOpen;
            if (wanted != _uiHasInput)
            {
                _uiHasInput = wanted;
                if (wanted)
                {
                    PlayerController.showCursor.Add(CursorReason);
                    InputActionMap map = player == null || !player.isActiveAndEnabled ? null : player.InputActionsAsset.FindActionMap("User", false);
                    if (map != null && map.enabled)
                    {
                        map.Disable();
                        _blockedMap = map;
                    }
                }
                else
                {
                    PlayerController.showCursor.Remove(CursorReason);
                    if (_blockedMap != null && player != null && player.isActiveAndEnabled) _blockedMap.Enable();
                    _blockedMap = null;
                }
            }
            if (!wanted && Session.InHostWorld && player != null && player.isActiveAndEnabled)
            {
                // A quicksave here would overwrite the guest's own quicksave with the host's world.
                DisableAction(player, "User/QuickSave");
                DisableAction(player, "User/QuickLoad");
            }
        }

        private static void DisableAction(PlayerController player, string name)
        {
            InputAction action = player.InputActionsAsset.FindAction(name, false);
            if (action != null && action.enabled) action.Disable();
        }

        private void OnApplicationQuit()
        {
            Session.Quit();
            Lan.StopListening();
        }
    }
}
