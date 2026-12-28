using System;
using System.Collections.Generic;
using family;
using GAT;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace FamilyTimeMP
{
    /// <summary>
    /// Adds "Multiplayer" to the table of contents of the game's book and shows our pages in it. The book exists
    /// in the main menu and in the pause menu, and the game creates a new one each time.
    /// </summary>
    internal sealed class Menu
    {
        private const float PageWidth = 930f;
        private const int RowsPerPage = 7;

        private readonly Plugin _plugin;
        private PauseMenuBook _book;
        private UiKit _kit;
        private GameObject _page;      // what the book knows
        private Transform _content;    // replaced when something changes
        private bool _showsYou;
        private string _shown = "";
        private float _nextCheck;
        private Image _progress;
        private TextMeshProUGUI _progressText;
        private TextMeshProUGUI _messageLabel;
        private string _message = "";
        private bool _messageIsError;

        // Entered values survive a rebuild.
        private string _address, _joinPassword = "";
        private readonly List<string> _saves = new List<string>();
        private int _world;            // 0 = current or new world, 1.. = saves
        private int _firstRow;

        public Menu(Plugin plugin)
        {
            _plugin = plugin;
            _address = plugin.Config.LastAddress;
            if (_address.Length > 0 && plugin.Config.LastPort != Protocol.DefaultPort) _address += ":" + plugin.Config.LastPort;
        }

        private ModConfig Config { get { return _plugin.Config; } }
        private Session Session { get { return _plugin.Session; } }

        public bool IsOpen { get { return _page != null && _page.activeInHierarchy && !_book.IsClosing; } }

        // ------------------------------------------------------------------
        // The book
        // ------------------------------------------------------------------

        /// <summary>The key in config.ini: opens the book at our page, or closes it.</summary>
        public void Toggle()
        {
            GameSession game = GameSession.Instance;
            if (game == null) return;
            if (IsOpen)
            {
                if (game.IsPlaying) GameAccess.TogglePauseMenu();
                else _book.Back();
                return;
            }
            if (game.State == GameSessionState.Title) game.BeginFromTitle();
            else if (game.IsPlaying && (PauseMenuBook.ActiveInstance == null || PauseMenuBook.ActiveInstance.IsClosing)) GameAccess.TogglePauseMenu();
            Attach();
            if (_book != null) Open();
        }

        public void Open()
        {
            _showsYou = false;
            Refresh();
            GameAccess.ShowBookPage(_book, _page);
        }

        /// <summary>Closes the pause menu. In the main menu the book stays, because there is nothing behind it.</summary>
        public void CloseBook()
        {
            if (_book != null && !_book.IsClosing && GameSession.Instance != null && GameSession.Instance.IsPlaying && PauseMenuBook.ActiveInstance == _book)
                GameAccess.TogglePauseMenu();
        }

        private void Attach()
        {
            PauseMenuBook book = PauseMenuBook.ActiveInstance;
            if (book == null || book == _book) return;
            GameAccess.BookParts parts = GameAccess.GetBookParts(book);
            Button template = parts.MainMenu == null ? null : FindButton(parts.MainMenu, "New Game");
            TMP_InputField input = parts.NewGame == null ? null : parts.NewGame.GetComponentInChildren<TMP_InputField>(true);
            _book = book; // also after a failure, so that it is not repeated every frame
            _page = null;
            if (template == null || input == null || parts.Canvas == null)
            {
                Log.Warn("The game's menu book has changed. Multiplayer cannot be opened.");
                return;
            }
            _kit = new UiKit(template, input);

            GameObject page = new GameObject("Multiplayer");
            page.SetActive(false);
            page.layer = parts.Canvas.gameObject.layer;
            RectTransform rect = page.AddComponent<RectTransform>();
            rect.SetParent(parts.Canvas, false);
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.sizeDelta = Vector2.zero;
            _page = page;

            // The entry is a full copy, so its size follows its text like the others.
            Transform contents = template.transform.parent;
            GameObject holder = new GameObject("Holder");
            holder.SetActive(false);
            holder.transform.SetParent(contents, false);
            GameObject entry = UnityEngine.Object.Instantiate(template.gameObject, holder.transform, false);
            entry.name = "Multiplayer";
            entry.GetComponent<Image>().color = UiKit.Teal;
            entry.GetComponentInChildren<TextMeshProUGUI>(true).text = "Multiplayer";
            Button button = entry.GetComponent<Button>();
            button.onClick = new Button.ButtonClickedEvent();
            button.onClick.AddListener(Open);
            entry.transform.SetParent(contents, false);
            for (int i = 0; i < contents.childCount; i++)
            {
                if (contents.GetChild(i) != template.transform) continue;
                entry.transform.SetSiblingIndex(i + 1);
                break;
            }
            UnityEngine.Object.Destroy(holder);
            HorizontalOrVerticalLayoutGroup layout = contents.GetComponent<HorizontalOrVerticalLayoutGroup>();
            if (layout != null) layout.spacing = 4f; // room for one more line
        }

        private static Button FindButton(GameObject page, string name)
        {
            Button[] buttons = page.GetComponentsInChildren<Button>(true);
            for (int i = 0; i < buttons.Length; i++) if (buttons[i].name == name) return buttons[i];
            return null;
        }

        public void OnSessionEnded(string reason)
        {
            _message = reason;
            _messageIsError = true;
            _shown = "";
            if (reason.Length > 0 && !IsOpen) _plugin.Hud.AddLine(reason);
        }

        public void Tick()
        {
            Attach();
            if (!IsOpen)
            {
                _plugin.Lan.StopListening();
                return;
            }
            _plugin.Lan.StartListening();
            if (_progress != null)
            {
                float value = Session.State == SessionState.LoadingWorld ? 1f : Session.Transfer.Progress;
                _progress.rectTransform.sizeDelta = new Vector2(Mathf.Max(30f, 660f * value), 44f);
                _progressText.text = ProgressText();
            }
            if (Time.unscaledTime < _nextCheck) return;
            _nextCheck = Time.unscaledTime + 0.25f;
            if (!PlayerController.IsTypingInInputField && Fingerprint() != _shown) Rebuild();
        }

        // Everything on the page that can change by itself.
        private string Fingerprint()
        {
            string result = Session.State + "|" + _showsYou + "|" + _world + "|" + _firstRow + "|" + GameAccess.IsPlaying + "|" + _message + "|" + Session.Retry + Session.RouterStatus;
            if (Session.State == SessionState.Offline)
            {
                List<LanGame> games = _plugin.Lan.GetGames();
                for (int i = 0; i < games.Count; i++) result += "|" + games[i].Id + games[i].Players + games[i].WorldName + games[i].HasPassword;
            }
            else if (Session.State == SessionState.InWorld)
                foreach (PlayerInfo player in Session.Players.Values) result += "|" + player.Id + player.Name + player.IsInWorld + player.Ping / 10;
            return result;
        }

        private void Refresh()
        {
            _saves.Clear();
            List<SessionEntry> entries = SessionLibrary.LoadEntries(WorldSerializer.GetSessionsFolder());
            for (int i = 0; i < entries.Count; i++)
                if (!entries[i].name.StartsWith(Session.GuestMap, StringComparison.OrdinalIgnoreCase)) _saves.Add(entries[i].name);
            _world = Mathf.Clamp(_world, 0, _saves.Count);
            Rebuild();
        }

        private void Show(string message, bool error)
        {
            _message = message ?? "";
            _messageIsError = error;
            if (_messageLabel != null) { _messageLabel.text = _message; _messageLabel.color = error ? UiKit.Error : UiKit.Ink; }
            _shown = Fingerprint();
        }

        // ------------------------------------------------------------------
        // Pages
        // ------------------------------------------------------------------

        private void Rebuild()
        {
            Transform old = _content;
            _progress = null;
            _progressText = null;
            _messageLabel = null;
            RectTransform content = UiKit.Area(_page.transform, 0f, 0f, 2f * PageWidth, 1200f);
            content.gameObject.SetActive(false);
            _content = content;
            RectTransform left = UiKit.Area(content, 0f, 0f, PageWidth, 1200f), right = UiKit.Area(content, PageWidth, 0f, PageWidth, 1200f);
            _kit.Button(left, 0f, 0f, 200f, 120f, "Back", UiKit.Brown, delegate { if (_showsYou) { _showsYou = false; Config.Save(); Rebuild(); } else _book.Back(); });

            if (_showsYou) BuildYou(left, right);
            else if (Session.State == SessionState.InWorld) BuildSession(left, right);
            else if (Session.State != SessionState.Offline) BuildProgress(left);
            else
            {
                BuildJoin(left);
                BuildHost(right);
            }
            if (!_showsYou) _kit.Button(right, 730f, 0f, 200f, 120f, "You", UiKit.Brown, delegate { _showsYou = true; Rebuild(); });
            content.gameObject.SetActive(true);
            if (old != null) UnityEngine.Object.Destroy(old.gameObject);
            _shown = Fingerprint();
        }

        private void Heading(Transform page, string text) { _kit.Label(page, 205f, 60f, 520f, 120f, text, 84f, UiKit.Title); }

        private void Caption(Transform page, float y, string text) { _kit.Label(page, 65f, y, 800f, 56f, text, 48f, UiKit.Title); }

        private void MessageLine(Transform page, float y)
        {
            _messageLabel = _kit.Label(page, 75f, y, 780f, 110f, _message, 42f, _messageIsError ? UiKit.Error : UiKit.Ink);
        }

        private void BuildJoin(Transform page)
        {
            Heading(page, "Join a Friend");
            List<LanGame> games = _plugin.Lan.GetGames();
            if (games.Count == 0) _kit.Label(page, 90f, 210f, 750f, 200f, "Looking for friends nearby...\nNot in the same house?\nWrite down their address!", 48f, UiKit.Ink);
            for (int i = 0; i < games.Count && i < 2; i++)
            {
                LanGame game = games[i];
                bool open = game.Protocol == Protocol.Version && game.Players < game.MaxPlayers;
                string state = game.Protocol != Protocol.Version ? "other mod version" : game.Players + "/" + game.MaxPlayers + (game.HasPassword ? ", password" : "");
                _kit.Button(page, 115f, 205f + i * 112f, 700f, 104f, game.HostName + ": " + game.WorldName + " (" + state + ")", open ? UiKit.Blue : UiKit.Faded,
                    !open ? (Action)null : delegate
                    {
                        _address = game.Port == Protocol.DefaultPort ? game.Address : game.Address + ":" + game.Port;
                        if (game.HasPassword && _joinPassword.Length == 0) { Rebuild(); Show("Enter the password first, then press Join.", false); }
                        else Join();
                    }, 46f);
            }
            Caption(page, 440f, "Friend's address");
            TMP_InputField address = _kit.Input(page, 165f, 504f, 600f, 96f, _address, "100.70.1.2", 80);
            address.onValueChanged.AddListener(delegate (string value) { _address = value; });
            address.onSubmit.AddListener(delegate (string value) { Join(); });
            Caption(page, 620f, "Password");
            TMP_InputField password = _kit.Input(page, 165f, 684f, 600f, 96f, _joinPassword, "if there is one", 40);
            password.onValueChanged.AddListener(delegate (string value) { _joinPassword = value; });
            password.onSubmit.AddListener(delegate (string value) { Join(); });
            _kit.Button(page, 265f, 826f, 400f, 125f, "Join", UiKit.Green, Join);
            MessageLine(page, 965f);
        }

        private void Join()
        {
            if (!GameAccess.IsPlaying) { StartJoin(); return; }
            Ask("Leave this world and join your friend? Unsaved progress will be lost.", StartJoin);
        }

        private void StartJoin()
        {
            string error;
            _message = "";
            if (!Session.Join(_address, Protocol.DefaultPort, _joinPassword, out error)) Show(error, true);
            else Rebuild();
        }

        private static void Ask(string question, Action yes)
        {
            if (World.promptUI == null) { yes(); return; }
            World.promptUI.Prompt(true, question, delegate (bool agreed) { if (agreed) yes(); });
        }

        private void BuildHost(Transform page)
        {
            Heading(page, "Open a World");
            string world = _world > 0 ? _saves[_world - 1] : GameAccess.IsPlaying ? "The one you are in" : "A new world";
            Caption(page, 205f, "Which world?");
            _kit.Button(page, 75f, 268f, 90f, 100f, "<", UiKit.Brown, delegate { PickWorld(-1); });
            _kit.Label(page, 170f, 268f, 590f, 100f, Text.Clean(world, 30), 54f, UiKit.Ink);
            _kit.Button(page, 765f, 268f, 90f, 100f, ">", UiKit.Brown, delegate { PickWorld(1); });
            Caption(page, 385f, "Name for your friends");
            TMP_InputField name = _kit.Input(page, 165f, 448f, 600f, 96f, Config.WorldName, "Our World", 32);
            name.onEndEdit.AddListener(delegate (string value) { Config.WorldName = Text.WorldName(value); });
            Caption(page, 560f, "Password");
            TMP_InputField password = _kit.Input(page, 165f, 623f, 600f, 96f, Config.Password, "none", 40);
            password.onValueChanged.AddListener(delegate (string value) { Config.Password = value; });
            _kit.Button(page, 75f, 735f, 440f, 80f, Config.GuestsCanBuild ? "Friends may build" : "Friends only watch", Config.GuestsCanBuild ? UiKit.Blue : UiKit.Brown,
                delegate { Config.GuestsCanBuild = !Config.GuestsCanBuild; Rebuild(); }, 46f);
            _kit.Button(page, 530f, 735f, 325f, 80f, "Up to " + Config.MaxPlayers, UiKit.Blue, delegate
            {
                int[] steps = { 2, 4, 6, 8, 12, 16, 24, 32 };
                int next = 0;
                while (next < steps.Length && steps[next] <= Config.MaxPlayers) next++;
                Config.MaxPlayers = steps[next % steps.Length];
                Rebuild();
            }, 46f);
            _kit.Button(page, 75f, 825f, 780f, 72f, "Open my router automatically (UPnP): " + (Config.Upnp ? "Yes" : "No"), Config.Upnp ? UiKit.Blue : UiKit.Brown,
                delegate { Config.Upnp = !Config.Upnp; Config.Save(); Rebuild(); }, 38f);
            _kit.Button(page, 215f, 907f, 500f, 110f, "Open World", UiKit.Green, OpenWorld);
            _kit.Label(page, 75f, 1020f, 780f, 90f, "Saved as \"MP_" + Config.WorldName + "\".\nYour other saves stay as they are.", 40f, UiKit.Title);
        }

        private void PickWorld(int step)
        {
            _world = (_world + step + _saves.Count + 1) % (_saves.Count + 1);
            Rebuild();
        }

        private void OpenWorld()
        {
            bool replaces = _world > 0 && GameAccess.IsPlaying;
            Action open = delegate
            {
                string error;
                Config.Save();
                _message = "";
                WorldSource source = _world > 0 ? WorldSource.Saved : GameAccess.IsPlaying ? WorldSource.Current : WorldSource.New;
                if (!Session.Host(source, _world > 0 ? _saves[_world - 1] : "", out error)) Show(error, true);
                else Rebuild();
            };
            if (replaces) Ask("Open another world? Unsaved progress will be lost.", open);
            else open();
        }

        private void BuildYou(Transform left, Transform right)
        {
            Heading(left, "You");
            Caption(left, 230f, "Your name");
            TMP_InputField name = _kit.Input(left, 165f, 294f, 600f, 96f, Config.PlayerName, "Player", 20);
            name.onEndEdit.AddListener(delegate (string value) { Config.PlayerName = Text.PlayerName(value); });
            Caption(left, 440f, "Your shirt");
            for (int i = 0; i < ModConfig.Presets.Length; i++)
            {
                Color color = ModConfig.Presets[i];
                bool chosen = ModConfig.Hex(color) == ModConfig.Hex(Config.PlayerColor);
                _kit.Button(left, 125f + i % 4 * 175f, 510f + i / 4 * 140f, 155f, 120f, chosen ? "X" : "", color, delegate { Config.PlayerColor = color; Rebuild(); }, 64f);
            }
            if (Session.State != SessionState.Offline) _kit.Label(left, 90f, 830f, 750f, 120f, "Friends see a new name or shirt\nthe next time you join.", 42f, UiKit.Title);

            Switch(right, 280f, "Names above players", Config.NameTags, delegate { Config.NameTags = !Config.NameTags; });
            Switch(right, 450f, "Show my world to people nearby", Config.ShowOnLan, delegate { Config.ShowOnLan = !Config.ShowOnLan; });
            Switch(right, 620f, "Arrows to players out of view", Config.PlayerArrows, delegate { Config.PlayerArrows = !Config.PlayerArrows; });
            _kit.Label(right, 75f, 840f, 780f, 260f, Upper(Config.ChatKey) + " chat, " + Upper(Config.MenuKey) + " these pages, " + Upper(Config.MarkerKey)
                + " show a place\n" + Upper(Config.WaveKey) + " wave, " + Upper(Config.PointKey) + " point, " + Upper(Config.CheerKey) + " cheer, "
                + Upper(Config.SitKey) + " sit, " + Upper(Config.InteractKey) + " hand over or high five\nMultiplayer mod " + MultiplayerApi.ModVersion, 40f, UiKit.Title);
        }

        private static string Upper(string key) { return key.ToUpperInvariant(); }

        private void Switch(Transform page, float y, string text, bool on, Action flip)
        {
            Caption(page, y, text);
            _kit.Button(page, 365f, y + 66f, 200f, 96f, on ? "Yes" : "No", on ? UiKit.Green : UiKit.Brown, delegate { flip(); Rebuild(); });
        }

        private string ProgressText()
        {
            if (Session.Retry > 0 && (Session.State == SessionState.Reconnecting || Session.State == SessionState.Connecting))
                return "The connection was lost.\nTrying again, " + Session.Retry + " of " + Session.RetryWaits.Length + "...";
            switch (Session.State)
            {
                case SessionState.OpeningWorld: return "Opening your world...";
                case SessionState.Connecting: return "Knocking at " + Session.Address + "...";
                case SessionState.LoadingWorld: return "Entering the world...";
                default:
                    return Session.Transfer.TotalMegabytes <= 0f ? "Your friend gets the world ready..."
                        : "Copying the world: " + Session.Transfer.ReceivedMegabytes.ToString("0") + " of " + Session.Transfer.TotalMegabytes.ToString("0") + " MB";
            }
        }

        private void BuildProgress(Transform page)
        {
            Heading(page, Session.IsHost ? "Open a World" : "Join a Friend");
            _progressText = _kit.Label(page, 75f, 400f, 780f, 120f, ProgressText(), 52f, UiKit.Ink);
            Image track = _kit.Button(page, 135f, 540f, 660f, 44f, "", UiKit.Faded, null).GetComponent<Image>();
            _progress = _kit.Button(track.transform, 0f, 0f, 30f, 44f, "", UiKit.Green, null).GetComponent<Image>();
            // While the game loads the world there is no safe way back.
            if (Session.State != SessionState.LoadingWorld)
                _kit.Button(page, 290f, 680f, 350f, 125f, "Cancel", UiKit.Red, delegate { Session.Stop(""); Rebuild(); });
        }

        private void BuildSession(Transform left, Transform right)
        {
            bool host = Session.IsHost;
            Heading(left, Text.Clean(Session.WorldName, 18));
            float y = 220f;
            if (host)
            {
                List<string> addresses = LocalAddresses.Get();
                Caption(left, y, addresses.Count == 0 ? "You are not connected to a network." : "Tell your friends this address:");
                y += 66f;
                for (int i = 0, shown = 0; i < addresses.Count && shown < 3; i++)
                {
                    // The first one is the home network. Others only help friends when they belong to a known app;
                    // the rest are adapters of virtual machines and the like.
                    string app = LocalAddresses.VirtualNetwork(addresses[i]);
                    if (i > 0 && app == null) continue;
                    string address = Config.Port == Protocol.DefaultPort ? addresses[i] : addresses[i] + ":" + Config.Port;
                    _kit.Label(left, 75f, y, 540f, 60f, address, 58f, UiKit.Ink);
                    _kit.Label(left, 75f, y + 56f, 540f, 44f, app != null ? "anywhere, with " + app : "in the same house", 38f, UiKit.Title);
                    _kit.Button(left, 640f, y + 4f, 210f, 90f, "Copy", UiKit.Brown, delegate { GUIUtility.systemCopyBuffer = address; Show("Copied " + address, false); });
                    y += 106f;
                    shown++;
                }
                if (Session.RouterStatus.Length > 0)
                {
                    _kit.Label(left, 75f, y, 780f, 90f, Session.RouterStatus, 34f, UiKit.Title);
                    y += 90f;
                }
                y = Mathf.Max(540f, y + 8f);
            }
            else y = 300f;
            if (host) _kit.Button(left, 265f, y, 400f, 104f, "Save", UiKit.Green, delegate
            {
                Show("Saving...", false);
                Session.SaveWorld(delegate (bool ok) { Show(ok ? "Saved as \"" + Session.SaveNameFor(Session.WorldName) + "\"." : "The world could not be saved.", !ok); });
            });
            else _kit.Button(left, 265f, y, 400f, 104f, "Refresh world", UiKit.Brown, delegate { Session.RequestWorld(); CloseBook(); });
            _kit.Button(left, 265f, y + 124f, 400f, 104f, host ? "Close to friends" : "Leave", UiKit.Red, delegate
            {
                Ask(host ? "Close the world to your friends? It is saved first, and you keep playing."
                    : "Leave this world? You can come back to the same place.", delegate { _message = ""; Session.Leave(); if (IsOpen) Rebuild(); });
            });
            MessageLine(left, 965f);
            BuildPlayers(right);
        }

        private void BuildPlayers(Transform page)
        {
            Heading(page, "Family");
            List<PlayerInfo> players = new List<PlayerInfo>(Session.Players.Values);
            if (_firstRow >= players.Count) _firstRow = 0;
            for (int i = _firstRow; i < players.Count && i < _firstRow + RowsPerPage; i++)
            {
                PlayerInfo player = players[i];
                float y = 205f + (i - _firstRow) * 112f;
                _kit.Button(page, 70f, y + 14f, 56f, 64f, "", player.Color, null);
                string note = !player.IsInWorld ? "on the way" : (player.IsHost ? "host" : "") + (player.IsLocal ? player.IsHost ? ", you" : "you" : "")
                    + (player.IsHost || player.Ping < 0 ? "" : (player.IsLocal ? ", " : "") + player.Ping + " ms");
                _kit.Label(page, 145f, y - 4f, 430f, 60f, player.Name, 54f, UiKit.Ink, TextAlignmentOptions.MidlineLeft);
                _kit.Label(page, 145f, y + 48f, 430f, 44f, note, 36f, UiKit.Title, TextAlignmentOptions.MidlineLeft);
                if (player.IsLocal) continue;
                if (player.IsInWorld) _kit.Button(page, 500f, y, 170f, 92f, "Visit", UiKit.Blue, delegate { Session.TeleportToPlayer(player.Id); CloseBook(); });
                if (Session.IsHost) _kit.Button(page, 682f, y, 175f, 92f, "Kick", UiKit.Red, delegate
                {
                    Ask("Remove " + player.Name + " from the world?", delegate { Session.Kick(player.Id); if (IsOpen) Rebuild(); });
                });
            }
            if (players.Count > RowsPerPage) _kit.Button(page, 340f, 1000f, 250f, 92f, "More", UiKit.Brown, delegate
            {
                _firstRow = _firstRow + RowsPerPage >= players.Count ? 0 : _firstRow + RowsPerPage;
                Rebuild();
            });
        }
    }
}
