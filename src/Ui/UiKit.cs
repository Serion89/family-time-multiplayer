using System;
using GAT;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace FamilyTimeMP
{
    /// <summary>
    /// Builds pages for the game's own book out of copies of its buttons and input fields, so they look, sound and
    /// behave like the rest of the menu. Positions count from the top left corner of the parent, in book units
    /// (the open book is 1860 x 1200).
    /// </summary>
    internal sealed class UiKit
    {
        public static readonly Color Title = new Color(0.567f, 0.430f, 0.197f);
        public static readonly Color Ink = new Color(0.300f, 0.225f, 0.100f);
        public static readonly Color Error = new Color(0.650f, 0.100f, 0.050f);
        public static readonly Color Green = new Color(0.140f, 0.640f, 0.117f);
        public static readonly Color Brown = new Color(0.631f, 0.478f, 0.220f);
        public static readonly Color Blue = new Color(0.220f, 0.453f, 0.631f);
        public static readonly Color Red = new Color(0.631f, 0.315f, 0.220f);
        public static readonly Color Teal = new Color(0.060f, 0.560f, 0.560f);
        public static readonly Color Faded = new Color(0.640f, 0.570f, 0.430f);

        public readonly TMP_FontAsset Font;
        private readonly Button _button;
        private readonly TMP_InputField _input;

        public UiKit(Button buttonTemplate, TMP_InputField inputTemplate)
        {
            _button = buttonTemplate;
            _input = inputTemplate;
            Font = buttonTemplate.GetComponentInChildren<TextMeshProUGUI>(true).font;
        }

        /// <summary>The game's handwriting font, or any other when it is missing.</summary>
        public static TMP_FontAsset FindFont()
        {
            TMP_FontAsset[] loaded = Resources.FindObjectsOfTypeAll<TMP_FontAsset>();
            for (int i = 0; i < loaded.Length; i++) if (loaded[i].name.StartsWith("Neuton")) return loaded[i];
            return loaded.Length > 0 ? loaded[0] : TMP_Settings.defaultFontAsset;
        }

        private static void Place(RectTransform rect, Transform parent, float x, float y, float width, float height)
        {
            rect.SetParent(parent, false);
            rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0f, 1f);
            rect.anchoredPosition = new Vector2(x, -y);
            rect.sizeDelta = new Vector2(width, height);
        }

        public static RectTransform Area(Transform parent, float x, float y, float width, float height)
        {
            GameObject area = new GameObject("Area");
            area.layer = parent.gameObject.layer; // the camera of the book only sees one layer
            RectTransform rect = area.AddComponent<RectTransform>();
            Place(rect, parent, x, y, width, height);
            return rect;
        }

        public static TextMeshProUGUI Label(TMP_FontAsset font, Transform parent, float x, float y, float width, float height, string text, float size,
            Color color, TextAlignmentOptions align)
        {
            TextMeshProUGUI label = Area(parent, x, y, width, height).gameObject.AddComponent<TextMeshProUGUI>();
            label.font = font;
            label.fontSize = size;
            label.color = color;
            label.alignment = align;
            label.text = text;
            label.raycastTarget = false;
            return label;
        }

        public TextMeshProUGUI Label(Transform parent, float x, float y, float width, float height, string text, float size, Color color,
            TextAlignmentOptions align = TextAlignmentOptions.Center)
        {
            return Label(Font, parent, x, y, width, height, text, size, color, align);
        }

        /// <summary>The parent has to be inactive. Otherwise the click sound attaches itself to the old click event.</summary>
        public Button Button(Transform parent, float x, float y, float width, float height, string text, Color color, Action onClick, float size = 0f)
        {
            GameObject copy = UnityEngine.Object.Instantiate(_button.gameObject, parent, false);
            for (int i = copy.transform.childCount - 1; i >= 0; i--) UnityEngine.Object.DestroyImmediate(copy.transform.GetChild(i).gameObject);
            LayoutGroup layout = copy.GetComponent<LayoutGroup>();
            if (layout != null) UnityEngine.Object.DestroyImmediate(layout);
            copy.name = text;
            Place(copy.GetComponent<RectTransform>(), parent, x, y, width, height);
            copy.GetComponent<Image>().color = color;
            Button button = copy.GetComponent<Button>();
            button.onClick = new Button.ButtonClickedEvent();
            if (onClick != null) button.onClick.AddListener(delegate { onClick(); });
            else button.enabled = false;
            Label(copy.transform, 14f, -4f, width - 28f, height, text, size > 0f ? size : Mathf.Min(72f, height * 0.58f), Color.white);
            return button;
        }

        public TMP_InputField Input(Transform parent, float x, float y, float width, float height, string value, string hint, int maxLength)
        {
            GameObject copy = UnityEngine.Object.Instantiate(_input.gameObject, parent, false);
            copy.name = hint;
            Place(copy.GetComponent<RectTransform>(), parent, x, y, width, height);
            TMP_InputField input = copy.GetComponent<TMP_InputField>();
            TMP_SelectionCaret oldCaret = copy.GetComponentInChildren<TMP_SelectionCaret>(true);
            if (oldCaret != null) UnityEngine.Object.DestroyImmediate(oldCaret.gameObject);
            input.onValueChanged = new TMP_InputField.OnChangeEvent();
            input.onEndEdit = new TMP_InputField.SubmitEvent();
            input.onSubmit = new TMP_InputField.SubmitEvent();
            input.contentType = TMP_InputField.ContentType.Standard;
            input.characterLimit = maxLength;
            input.textComponent.richText = false;
            TMP_Text placeholder = input.placeholder as TMP_Text;
            if (placeholder != null) placeholder.text = hint;
            input.interactable = true;
            input.SetTextWithoutNotify(value);
            return input;
        }
    }
}
