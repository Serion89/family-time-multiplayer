using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace FamilyTimeMP
{
    /// <summary>What is visible while playing: chat, name tags and the status line.</summary>
    internal sealed class Hud
    {
        private const int VisibleLines = 7;
        private const float LineSeconds = 9f;
        private const float TagDistance = 70f;

        private struct Line { public string Text; public float Time; }

        private sealed class Tag
        {
            public RectTransform Root;
            public Image Bubble;
            public TextMeshProUGUI BubbleText;
            public bool Used;
            public int Metres = -1;   // markers and arrows only
            public RectTransform Arrow;
        }

        private readonly Plugin _plugin;
        private readonly List<Line> _lines = new List<Line>();
        private readonly Dictionary<object, Tag> _tags = new Dictionary<object, Tag>();
        private readonly List<object> _unused = new List<object>();
        private TMP_FontAsset _font;
        private static Sprite _round;
        private Canvas _canvas;
        private RectTransform _tagLayer;
        private TextMeshProUGUI _chat;
        private Image _chatBack;
        private Image _inputBox;
        private TMP_InputField _input;
        private Image _status;
        private TextMeshProUGUI _statusText;
        private bool _chatChanged;
        private float _nextRefresh;
        private float _nextBuild;
        private readonly Dictionary<int, object> _arrowKeys = new Dictionary<int, object>(); // one tag per player, apart from the name tag

        public Hud(Plugin plugin) { _plugin = plugin; }

        public bool IsChatOpen { get { return _inputBox != null && _inputBox.gameObject.activeSelf; } }

        public void AddLine(string text) { Add("<color=#" + "F2C879" + ">" + text + "</color>"); }

        public void AddChat(PlayerInfo player, string text)
        {
            Add("<color=#" + ModConfig.Hex(player.Color) + "><b>" + player.Name + "</b></color>  " + text);
            RemotePlayer remote = _plugin.Session.People.Find(player.Id);
            if (remote != null) remote.Say(text, 7f);
        }

        private void Add(string text)
        {
            _lines.Add(new Line { Text = text, Time = Time.unscaledTime });
            if (_lines.Count > 60) _lines.RemoveAt(0);
            _chatChanged = true;
        }

        private bool Build()
        {
            if (_canvas != null) return true;
            if (Time.unscaledTime < _nextBuild) return false;
            _nextBuild = Time.unscaledTime + 0.5f;
            _font = UiKit.FindFont();
            if (_font == null) return false; // the game has not loaded one yet
            GameObject root = new GameObject("FamilyTimeMP HUD");
            Object.DontDestroyOnLoad(root);
            _canvas = root.AddComponent<Canvas>();
            _canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            _canvas.sortingOrder = 480;
            CanvasScaler scaler = root.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920f, 1080f) / _plugin.Config.ChatScale;
            scaler.matchWidthOrHeight = 1f;
            root.AddComponent<GraphicRaycaster>();
            _tagLayer = UiKit.Area(root.transform, 0f, 0f, 0f, 0f);

            _chatBack = Box(root.transform, 560f, 210f, new Color(0f, 0f, 0f, 0.45f));
            Anchor(_chatBack.rectTransform, 0f, 0f, 28f, 190f);
            _chat = Label(_chatBack.transform, 16f, 8f, 528f, 190f, 24f, Color.white, TextAlignmentOptions.BottomLeft);
            BuildInput(root.transform);
            _status = Box(root.transform, 520f, 50f, new Color(0f, 0f, 0f, 0.55f));
            Anchor(_status.rectTransform, 0.5f, 1f, 0f, -90f);
            _statusText = Label(_status.transform, 0f, 0f, 520f, 50f, 27f, Color.white, TextAlignmentOptions.Center);
            return true;
        }

        private TextMeshProUGUI Label(Transform parent, float x, float y, float width, float height, float size, Color color, TextAlignmentOptions align)
        {
            return UiKit.Label(_font, parent, x, y, width, height, "", size, color, align);
        }

        private static void Anchor(RectTransform rect, float anchorX, float anchorY, float x, float y)
        {
            rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(anchorX, anchorY);
            rect.anchoredPosition = new Vector2(x, y);
        }

        private static Image Box(Transform parent, float width, float height, Color color)
        {
            Image image = UiKit.Area(parent, 0f, 0f, width, height).gameObject.AddComponent<Image>();
            image.sprite = Round();
            image.type = Image.Type.Sliced;
            image.color = color;
            image.raycastTarget = false;
            return image;
        }

        /// <summary>A white rounded square that stretches without distorting its corners.</summary>
        private static Sprite Round()
        {
            if (_round != null) return _round;
            const int size = 32;
            const float radius = 9f;
            Texture2D texture = new Texture2D(size, size, TextureFormat.RGBA32, false);
            Color32[] pixels = new Color32[size * size];
            for (int i = 0; i < pixels.Length; i++)
            {
                float x = i % size + 0.5f, y = i / size + 0.5f;
                float dx = Mathf.Max(0f, Mathf.Max(radius - x, x - size + radius)), dy = Mathf.Max(0f, Mathf.Max(radius - y, y - size + radius));
                pixels[i] = new Color32(255, 255, 255, (byte)Mathf.RoundToInt(Mathf.Clamp01(radius - Mathf.Sqrt(dx * dx + dy * dy) + 0.5f) * 255f));
            }
            texture.SetPixels32(pixels);
            texture.Apply();
            _round = Sprite.Create(texture, new Rect(0f, 0f, size, size), new Vector2(0.5f, 0.5f), 100f, 0, SpriteMeshType.FullRect,
                new Vector4(10f, 10f, 10f, 10f));
            return _round;
        }

        private void BuildInput(Transform parent)
        {
            _inputBox = Box(parent, 560f, 48f, new Color(0f, 0f, 0f, 0.8f));
            _inputBox.raycastTarget = true;
            Anchor(_inputBox.rectTransform, 0f, 0f, 28f, 134f);
            RectTransform view = UiKit.Area(_inputBox.transform, 16f, 4f, 528f, 40f);
            view.gameObject.AddComponent<RectMask2D>();
            TextMeshProUGUI hint = Label(view, 0f, 0f, 528f, 40f, 24f, new Color(1f, 1f, 1f, 0.5f), TextAlignmentOptions.MidlineLeft);
            hint.text = "Say something... (Enter sends, Esc cancels)";
            TextMeshProUGUI text = Label(view, 0f, 0f, 528f, 40f, 24f, Color.white, TextAlignmentOptions.MidlineLeft);
            text.richText = false;
            _input = _inputBox.gameObject.AddComponent<TMP_InputField>();
            _input.textViewport = view;
            _input.textComponent = text;
            _input.placeholder = hint;
            _input.fontAsset = _font;
            _input.pointSize = 24f;
            _input.characterLimit = 200;
            _input.customCaretColor = true;
            _input.caretColor = Color.white;
            _inputBox.gameObject.SetActive(false);
        }

        public void OpenChat()
        {
            if (!Build()) return;
            _inputBox.gameObject.SetActive(true);
            _input.text = "";
            // Next frame, or the key that opened the chat becomes its first letter.
            _plugin.RunLater(0f, delegate { if (IsChatOpen) _input.ActivateInputField(); });
            _chatChanged = true;
        }

        public void CloseChat(bool send)
        {
            string text = _input.text;
            _input.DeactivateInputField();
            _inputBox.gameObject.SetActive(false);
            _chatChanged = true;
            if (send) _plugin.Session.SendChat(text);
        }

        public void Tick()
        {
            if (!Build()) return;
            Session session = _plugin.Session;
            if (IsChatOpen && session.State != SessionState.InWorld) CloseChat(false);
            if (_chatChanged || Time.unscaledTime >= _nextRefresh)
            {
                _nextRefresh = Time.unscaledTime + 0.25f;
                _chatChanged = false;
                RefreshChat();
                string status = StatusLine(session);
                Show(_status.gameObject, status.Length > 0 && !_plugin.Menu.IsOpen);
                if (_statusText.text != status) _statusText.text = status;
            }
            UpdateTags(session);
        }

        private static void Show(GameObject target, bool visible)
        {
            if (target.activeSelf != visible) target.SetActive(visible);
        }

        private static string StatusLine(Session session)
        {
            if (session.Retry > 0 && (session.State == SessionState.Reconnecting || session.State == SessionState.Connecting))
                return "Connection lost. Reconnecting, try " + session.Retry + " of " + Session.RetryWaits.Length + "...";
            switch (session.State)
            {
                case SessionState.OpeningWorld: return "Opening your world...";
                case SessionState.Connecting: return "Connecting...";
                case SessionState.Downloading:
                    return session.Transfer.TotalMegabytes <= 0f ? "Waiting for the host's world..."
                        : "Downloading the world  " + Mathf.FloorToInt(session.Transfer.Progress * 100f) + "%";
                case SessionState.LoadingWorld: return "Loading the world...";
                case SessionState.InWorld:
                    if (session.Clock.HostIsSleeping) return "The host is asleep. A new day begins soon.";
                    return session.People.Sleepers > 0 && session.Players.Count > 1
                        ? session.People.Sleepers + " of " + session.Players.Count + " players are in bed." : "";
                default: return "";
            }
        }

        private void RefreshChat()
        {
            string text = "";
            int shown = 0;
            for (int i = _lines.Count - 1; i >= 0 && shown < VisibleLines; i--)
            {
                if (!IsChatOpen && Time.unscaledTime - _lines[i].Time > LineSeconds) break;
                text = shown == 0 ? _lines[i].Text : _lines[i].Text + "\n" + text;
                shown++;
            }
            Show(_chatBack.gameObject, shown > 0 && !_plugin.Menu.IsOpen);
            if (shown == 0 || _chat.text == text) return;
            _chat.text = text;
            float height = Mathf.Clamp(_chat.GetPreferredValues(text, 528f, 0f).y, 28f, 320f);
            _chatBack.rectTransform.sizeDelta = new Vector2(560f, height + 20f);
            _chat.rectTransform.sizeDelta = new Vector2(528f, height);
        }

        private void UpdateTags(Session session)
        {
            foreach (Tag tag in _tags.Values) tag.Used = false;
            Camera camera = Camera.main;
            if (camera != null && session.State == SessionState.InWorld && _plugin.Config.NameTags && !_plugin.Menu.IsOpen)
            {
                RemotePlayer near = session.People.Social.Target();
                foreach (RemotePlayer remote in session.People.Remotes)
                {
                    if (!remote.Visible) continue;
                    string bubble = Time.unscaledTime < remote.BubbleUntil ? remote.Bubble : "";
                    if (bubble.Length == 0 && remote == near) bubble = Hint(session);
                    UpdateTag(camera, remote, remote.Position + Vector3.up * 2.15f, remote.Info.Name, remote.Info.Color, bubble);
                }
            }
            if (camera != null && session.State == SessionState.InWorld && !_plugin.Menu.IsOpen)
                foreach (PupLine line in session.Creatures.Lines) UpdateTag(camera, line, line.Position + Vector3.up * 1.05f, "", Color.white, line.Text);
            if (camera != null && session.State == SessionState.InWorld && !_plugin.Menu.IsOpen)
                foreach (Marker marker in session.People.Markers) UpdateMarker(camera, session, marker);
            if (camera != null && session.State == SessionState.InWorld && _plugin.Config.PlayerArrows && !_plugin.Menu.IsOpen)
                foreach (RemotePlayer remote in session.People.Remotes) UpdateArrow(camera, session, remote);
            _unused.Clear();
            foreach (KeyValuePair<object, Tag> pair in _tags) if (!pair.Value.Used) _unused.Add(pair.Key);
            for (int i = 0; i < _unused.Count; i++)
            {
                Object.Destroy(_tags[_unused[i]].Root.gameObject);
                _tags.Remove(_unused[i]);
            }
        }

        private string _handOver, _highFive;

        // What the interaction key would do for the player in front.
        private string Hint(Session session)
        {
            if (_handOver == null)
            {
                _handOver = _plugin.Config.InteractKey + ": hand over";
                _highFive = _plugin.Config.InteractKey + ": high five";
            }
            return session.Items.IdInHand() != 0 ? _handOver : _highFive;
        }

        // A player who is off screen or too far for a name tag gets an arrow at the edge.
        private void UpdateArrow(Camera camera, Session session, RemotePlayer remote)
        {
            PlayerInfo me;
            if (!remote.Visible || !session.Players.TryGetValue(session.LocalId, out me)) return;
            Vector3 position = remote.Position + Vector3.up * 1.2f;
            Vector3 screen = camera.WorldToScreenPoint(position);
            bool inView = screen.z > 0.3f && screen.x > 0f && screen.x < Screen.width && screen.y > 0f && screen.y < Screen.height;
            if (inView && screen.z <= TagDistance) return;
            object key;
            if (!_arrowKeys.TryGetValue(remote.Info.Id, out key)) _arrowKeys[remote.Info.Id] = key = new object();
            Tag tag;
            if (!_tags.TryGetValue(key, out tag))
            {
                tag = new Tag { Root = UiKit.Area(_tagLayer, 0f, 0f, 0f, 0f) };
                // A ">" that turns towards the player.
                tag.Arrow = UiKit.Area(tag.Root, 0f, 0f, 0f, 0f);
                Label(tag.Arrow, -20f, 24f, 40f, 48f, 44f, Color.Lerp(remote.Info.Color, Color.white, 0.3f), TextAlignmentOptions.Center).text = ">";
                tag.Bubble = Box(tag.Root, 260f, 34f, new Color(0f, 0f, 0f, 0.55f));
                tag.Bubble.rectTransform.anchoredPosition = new Vector2(-130f, -22f);
                tag.BubbleText = Label(tag.Bubble.transform, 0f, 0f, 260f, 34f, 23f, Color.Lerp(remote.Info.Color, Color.white, 0.6f), TextAlignmentOptions.Center);
                _tags[key] = tag;
            }
            tag.Used = true;
            int metres = Mathf.RoundToInt(Vector3.Distance(me.Position, remote.Position));
            if (metres != tag.Metres)
            {
                tag.Metres = metres;
                tag.BubbleText.text = remote.Info.Name + "  " + metres + " m";
            }
            Vector2 direction = Place(tag, screen);
            tag.Arrow.localRotation = Quaternion.Euler(0f, 0f, Mathf.Atan2(direction.y, direction.x) * 57.29578f);
        }

        // Puts a tag over a point, or at the edge of the screen when the point is out of view. Returns the direction from the middle.
        private Vector2 Place(Tag tag, Vector3 screen)
        {
            float centreX = Screen.width * 0.5f, centreY = Screen.height * 0.5f, scale = _canvas.scaleFactor;
            float x = screen.x - centreX, y = screen.y - centreY;
            if (screen.z < 0f) // behind the camera the picture is mirrored
            {
                x = -x;
                y = -y;
                if (Mathf.Abs(x) < 1f && Mathf.Abs(y) < 1f) y = -1f;
            }
            float fit = Mathf.Min((centreX - 150f * scale) / Mathf.Max(1f, Mathf.Abs(x)), (centreY - 70f * scale) / Mathf.Max(1f, Mathf.Abs(y)));
            if (screen.z < 0f || fit < 1f)
            {
                x *= fit;
                y *= fit;
            }
            tag.Root.anchoredPosition = new Vector2((centreX + x) / scale, (centreY + y - Screen.height) / scale);
            return new Vector2(x, y);
        }

        // A dot in the player's colour with name and distance. Out of view it waits at the edge of the screen.
        private void UpdateMarker(Camera camera, Session session, Marker marker)
        {
            PlayerInfo owner, me;
            if (!session.Players.TryGetValue(marker.Owner, out owner) || !session.Players.TryGetValue(session.LocalId, out me)) return;
            Tag tag;
            if (!_tags.TryGetValue(marker, out tag))
            {
                tag = new Tag { Root = UiKit.Area(_tagLayer, 0f, 0f, 0f, 0f) };
                Box(tag.Root, 26f, 26f, new Color(0f, 0f, 0f, 0.75f)).rectTransform.anchoredPosition = new Vector2(-13f, 13f);
                Box(tag.Root, 18f, 18f, owner.Color).rectTransform.anchoredPosition = new Vector2(-9f, 9f);
                tag.Bubble = Box(tag.Root, 260f, 34f, new Color(0f, 0f, 0f, 0.55f));
                tag.Bubble.rectTransform.anchoredPosition = new Vector2(-130f, -18f);
                tag.BubbleText = Label(tag.Bubble.transform, 0f, 0f, 260f, 34f, 23f, Color.Lerp(owner.Color, Color.white, 0.6f), TextAlignmentOptions.Center);
                _tags[marker] = tag;
            }
            tag.Used = true;
            int metres = Mathf.RoundToInt(Vector3.Distance(me.Position, marker.Position));
            if (metres != tag.Metres)
            {
                tag.Metres = metres;
                tag.BubbleText.text = owner.Name + (marker.Label.Length > 0 ? ": " + marker.Label : "") + "  " + metres + " m";
            }
            Place(tag, camera.WorldToScreenPoint(marker.Position));
        }

        private void UpdateTag(Camera camera, object owner, Vector3 position, string name, Color color, string bubble)
        {
            Vector3 screen = camera.WorldToScreenPoint(position);
            if (screen.z < 0.3f || screen.z > TagDistance) return;
            Tag tag;
            if (!_tags.TryGetValue(owner, out tag))
            {
                tag = new Tag { Root = UiKit.Area(_tagLayer, 0f, 0f, 0f, 0f) };
                // A second text as shadow: an outline would need a changed copy of the game's font material.
                Label(tag.Root, -148f, -16f, 300f, 36f, 32f, new Color(0f, 0f, 0f, 0.75f), TextAlignmentOptions.Center).text = name;
                Label(tag.Root, -150f, -18f, 300f, 36f, 32f, Color.Lerp(color, Color.white, 0.55f), TextAlignmentOptions.Center).text = name;
                tag.Bubble = Box(tag.Root, 300f, 40f, new Color(0.98f, 0.95f, 0.9f, 0.95f));
                tag.BubbleText = Label(tag.Bubble.transform, 0f, 0f, 300f, 40f, 25f, UiKit.Ink, TextAlignmentOptions.Center);
                _tags[owner] = tag;
            }
            tag.Used = true;
            float scale = _canvas.scaleFactor;
            // The layer hangs at the top left corner of the canvas.
            tag.Root.anchoredPosition = new Vector2(screen.x / scale, (screen.y - Screen.height) / scale);
            Show(tag.Bubble.gameObject, bubble.Length > 0);
            if (bubble.Length == 0 || tag.BubbleText.text == bubble) return;
            tag.BubbleText.text = bubble;
            Vector2 size = tag.BubbleText.GetPreferredValues(bubble, 280f, 0f);
            Vector2 box = new Vector2(Mathf.Min(size.x, 280f) + 28f, size.y + 14f);
            tag.Bubble.rectTransform.sizeDelta = box;
            tag.Bubble.rectTransform.anchoredPosition = new Vector2(-box.x * 0.5f, box.y + 18f);
            tag.BubbleText.rectTransform.anchoredPosition = new Vector2(14f, -7f);
            tag.BubbleText.rectTransform.sizeDelta = new Vector2(box.x - 28f, box.y - 14f);
        }
    }
}
