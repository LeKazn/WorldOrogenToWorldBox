using System;
using NeoModLoader.General;
using NeoModLoader.General.UI.Prefabs;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;

namespace WorldOrogenToWorldBox.Mod.UI
{
    /// <summary>
    /// Compact UI helper built strictly on verified NeoModLoader 1.2.2 prefabs, native WorldBox
    /// 9-sliced sprites, and Unity LayoutGroups with childControlHeight enabled throughout.
    /// </summary>
    public static class UiFactory
    {
        public static readonly Color PanelBgColor = new Color(0.08f, 0.10f, 0.14f, 0.86f);
        public static readonly Color SubPanelColor = new Color(0.12f, 0.15f, 0.21f, 0.90f);
        public static readonly Color AccentBlue = new Color(0.24f, 0.56f, 0.92f, 1f);
        public static readonly Color TextPrimary = new Color(0.95f, 0.96f, 0.98f, 1f);
        public static readonly Color TextMuted = new Color(0.72f, 0.76f, 0.82f, 1f);
        public static readonly Color TextWarning = new Color(0.98f, 0.76f, 0.26f, 1f);
        public static readonly Color TextError = new Color(0.96f, 0.36f, 0.36f, 1f);
        public static readonly Color TextSuccess = new Color(0.42f, 0.88f, 0.52f, 1f);

        public static string SafeLoc(string key, string fallback)
        {
            try
            {
                if (!string.IsNullOrEmpty(key) && LM.Has(key))
                {
                    string val = LM.Get(key);
                    if (!string.IsNullOrEmpty(val) && val != key)
                        return val;
                }
            }
            catch
            {
            }
            return fallback;
        }

        public static GameObject CreatePanel(
            Transform parent,
            string name,
            Color bgColor,
            bool vertical = true,
            float spacing = 3f,
            int padding = 4,
            string spritePath = null)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(Image));
            go.transform.SetParent(parent, false);
            var img = go.GetComponent<Image>();

            Sprite sprite = !string.IsNullOrEmpty(spritePath) ? SpriteTextureLoader.getSprite(spritePath) : null;
            if (sprite != null)
            {
                img.sprite = sprite;
                img.type = Image.Type.Sliced;
                img.color = bgColor;
            }
            else if (bgColor.a <= 0.001f)
            {
                img.color = Color.clear;
                img.raycastTarget = false;
                img.enabled = false;
            }
            else
            {
                img.color = bgColor;
            }

            if (vertical)
            {
                var vl = go.AddComponent<VerticalLayoutGroup>();
                vl.spacing = spacing;
                vl.padding = new RectOffset(padding, padding, padding, padding);
                vl.childAlignment = TextAnchor.UpperLeft;
                vl.childControlWidth = true;
                vl.childControlHeight = true;
                vl.childForceExpandWidth = true;
                vl.childForceExpandHeight = false;
            }

            return go;
        }

        public static RectTransform CreateRow(Transform parent, string name, float height, float spacing = 3f)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(HorizontalLayoutGroup), typeof(LayoutElement));
            go.transform.SetParent(parent, false);

            var rt = go.GetComponent<RectTransform>();
            rt.sizeDelta = new Vector2(0f, height);

            var le = go.GetComponent<LayoutElement>();
            le.preferredHeight = height;
            le.minHeight = height;
            le.flexibleHeight = 0f;
            le.flexibleWidth = 1f;

            var hl = go.GetComponent<HorizontalLayoutGroup>();
            hl.spacing = spacing;
            hl.childAlignment = TextAnchor.MiddleLeft;
            hl.childControlWidth = true;
            hl.childControlHeight = true;
            hl.childForceExpandWidth = false;
            hl.childForceExpandHeight = false;

            return rt;
        }

        public static Text CreateLabel(
            Transform parent,
            string name,
            string text,
            int fontSize = 8,
            TextAnchor align = TextAnchor.MiddleLeft,
            Color? color = null,
            float height = 16f)
        {
            Text t = OT.CreateText(parent, name, fontSize, align, color ?? TextPrimary);
            t.text = text ?? string.Empty;
            t.horizontalOverflow = HorizontalWrapMode.Wrap;
            t.verticalOverflow = VerticalWrapMode.Truncate;
            t.raycastTarget = false;

            var le = t.gameObject.AddComponent<LayoutElement>();
            le.minHeight = height;
            le.preferredHeight = height;
            le.flexibleHeight = 0f;
            le.flexibleWidth = 1f;
            return t;
        }

        public static SimpleButton CreateActionButton(
            Transform parent,
            string name,
            string label,
            UnityAction onClick,
            float width = 64f,
            float height = 20f,
            bool primary = false)
        {
            var btn = UnityEngine.Object.Instantiate(SimpleButton.Prefab, parent);
            btn.name = name;
            btn.transform.localScale = Vector3.one;
            btn.Setup(onClick ?? (() => { }), null, label, new Vector2(width, height));

            Sprite bgSprite = SpriteTextureLoader.getSprite(
                primary ? "ui/special/special_buttonRed" : "ui/special/special_buttonGray");
            if (bgSprite != null)
            {
                btn.Background.sprite = bgSprite;
                btn.Background.type = Image.Type.Sliced;
            }

            if (btn.Text != null)
            {
                StretchRect(btn.Text.rectTransform, new Vector2(4f, 1f), new Vector2(-4f, -1f));
                btn.Text.fontSize = 8;
                btn.Text.resizeTextForBestFit = true;
                btn.Text.resizeTextMinSize = 6;
                btn.Text.resizeTextMaxSize = 8;
                btn.Text.supportRichText = false;
                btn.Text.raycastTarget = false;
            }

            var le = btn.GetComponent<LayoutElement>();
            if (le == null) le = btn.gameObject.AddComponent<LayoutElement>();
            le.minWidth = width;
            le.preferredWidth = width;
            le.minHeight = height;
            le.preferredHeight = height;
            le.flexibleWidth = 0f;
            le.flexibleHeight = 0f;
            return btn;
        }

        public static TextInput CreateInputBox(
            Transform parent,
            string name,
            string initialValue,
            UnityAction<string> onEndEdit,
            float width = 180f,
            float height = 20f,
            string placeholderText = null)
        {
            var input = UnityEngine.Object.Instantiate(TextInput.Prefab, parent);
            input.name = name;
            input.transform.localScale = Vector3.one;
            input.SetSize(new Vector2(width, height));
            input.Setup(initialValue ?? string.Empty, onEndEdit);

            if (input.text != null)
            {
                StretchRect(input.text.rectTransform, new Vector2(5f, 2f), new Vector2(-20f, -2f));
                input.text.resizeTextForBestFit = false;
                input.text.fontSize = 7;
                input.text.supportRichText = false;
                input.text.raycastTarget = true;
                input.text.horizontalOverflow = HorizontalWrapMode.Overflow;
                input.text.verticalOverflow = VerticalWrapMode.Truncate;
            }

            if (input.icon != null)
            {
                RectTransform iconRt = input.icon.rectTransform;
                iconRt.anchorMin = new Vector2(1f, 0.5f);
                iconRt.anchorMax = new Vector2(1f, 0.5f);
                iconRt.pivot = new Vector2(0.5f, 0.5f);
                iconRt.anchoredPosition = new Vector2(-10f, 0f);
                iconRt.sizeDelta = new Vector2(14f, 14f);
                input.icon.raycastTarget = false;
            }

            if (input.tip_button != null) input.tip_button.enabled = false;

            if (!string.IsNullOrEmpty(placeholderText) && input.input != null)
            {
                Text placeholder = OT.CreateText(input.transform, "Placeholder", 7, TextAnchor.MiddleLeft, TextMuted);
                placeholder.text = placeholderText;
                placeholder.horizontalOverflow = HorizontalWrapMode.Overflow;
                placeholder.verticalOverflow = VerticalWrapMode.Truncate;
                StretchRect(placeholder.rectTransform, new Vector2(5f, 2f), new Vector2(-20f, -2f));
                input.input.placeholder = placeholder;
            }

            var le = input.GetComponent<LayoutElement>();
            if (le == null) le = input.gameObject.AddComponent<LayoutElement>();
            le.minWidth = Math.Min(width, 100f);
            le.preferredWidth = width;
            le.minHeight = height;
            le.preferredHeight = height;
            le.flexibleWidth = 1f;
            le.flexibleHeight = 0f;
            return input;
        }

        public static NeoModLoader.General.UI.Prefabs.SwitchButton CreateToggleRow(
            Transform parent,
            string name,
            string label,
            bool initialValue,
            Action<bool> onChanged,
            out Text labelText)
        {
            RectTransform row = CreateRow(parent, name, 20f, 4f);
            labelText = CreateLabel(row, "Label", label, 8, TextAnchor.MiddleLeft, TextPrimary, 18f);

            var sw = UnityEngine.Object.Instantiate(NeoModLoader.General.UI.Prefabs.SwitchButton.Prefab, row);
            sw.name = "Toggle";
            sw.transform.localScale = Vector3.one;
            if (sw.tip_button != null) sw.tip_button.enabled = false;

            bool state = initialValue;
            sw.Setup(state, () =>
            {
                state = !state;
                onChanged?.Invoke(state);
            });

            var le = sw.GetComponent<LayoutElement>();
            if (le == null) le = sw.gameObject.AddComponent<LayoutElement>();
            le.minWidth = 52f;
            le.preferredWidth = 52f;
            le.minHeight = 18f;
            le.preferredHeight = 18f;
            le.flexibleWidth = 0f;
            le.flexibleHeight = 0f;
            return sw;
        }

        public static SliderBar CreateSliderRow(
            Transform parent,
            string name,
            string label,
            float initialValue,
            float min,
            float max,
            bool wholeNumbers,
            Func<float, string> formatValue,
            Action<float> onChanged,
            out Text valueText)
        {
            RectTransform row = CreateRow(parent, name, 22f, 4f);

            var lbl = CreateLabel(row, "Label", label, 7, TextAnchor.MiddleLeft, TextPrimary, 18f);
            var lblLe = lbl.GetComponent<LayoutElement>();
            lblLe.minWidth = 88f;
            lblLe.preferredWidth = 96f;
            lblLe.flexibleWidth = 0f;

            var bar = UnityEngine.Object.Instantiate(SliderBar.Prefab, row);
            bar.name = "Slider";
            bar.transform.localScale = Vector3.one;
            bar.SetSize(new Vector2(110f, 18f));

            // Re-anchor NML SliderBar children so the track, fill, and handle align cleanly inside a flexible layout.
            StretchRect(bar.transform.Find("Background"), new Vector2(0f, 5f), new Vector2(0f, -5f));
            StretchRect(bar.transform.Find("Fill Area"), new Vector2(4f, 5f), new Vector2(-4f, -5f));
            StretchRect(bar.transform.Find("Handle Slide Area"), new Vector2(7f, 0f), new Vector2(-7f, 0f));
            Transform handle = bar.transform.Find("Handle Slide Area/Handle");
            if (handle != null)
            {
                var handleRt = handle.GetComponent<RectTransform>();
                if (handleRt != null) handleRt.sizeDelta = new Vector2(14f, 0f);
            }
            if (bar.tip_button != null) bar.tip_button.enabled = false;

            Text valLbl = CreateLabel(row, "Value", formatValue(initialValue), 7, TextAnchor.MiddleRight, TextMuted, 18f);
            var valLe = valLbl.GetComponent<LayoutElement>();
            valLe.minWidth = 38f;
            valLe.preferredWidth = 42f;
            valLe.flexibleWidth = 0f;

            bar.Setup(initialValue, min, max, v =>
            {
                valLbl.text = formatValue(v);
                onChanged?.Invoke(v);
            }, whole_numbers: wholeNumbers);

            var barLe = bar.GetComponent<LayoutElement>();
            if (barLe == null) barLe = bar.gameObject.AddComponent<LayoutElement>();
            barLe.minWidth = 72f;
            barLe.preferredWidth = 110f;
            barLe.minHeight = 18f;
            barLe.preferredHeight = 18f;
            barLe.flexibleWidth = 1f;
            barLe.flexibleHeight = 0f;

            valueText = valLbl;
            return bar;
        }

        public static void CreateStepperRow(
            Transform parent,
            string name,
            string label,
            Func<string> valueProvider,
            Action<int> onDelta,
            out Text valueLabel)
        {
            RectTransform row = CreateRow(parent, name, 20f, 3f);
            var lbl = CreateLabel(row, "Label", label, 8, TextAnchor.MiddleLeft, TextPrimary, 18f);
            lbl.GetComponent<LayoutElement>().flexibleWidth = 1f;

            CreateActionButton(row, "Dec", "-", () => onDelta(-1), 22f, 18f);

            Text val = CreateLabel(row, "Val", valueProvider(), 8, TextAnchor.MiddleCenter, TextPrimary, 18f);
            var vle = val.GetComponent<LayoutElement>();
            vle.minWidth = 68f;
            vle.preferredWidth = 74f;
            vle.flexibleWidth = 0f;

            CreateActionButton(row, "Inc", "+", () => onDelta(1), 22f, 18f);
            valueLabel = val;
        }

        public static void CreateChunkStepperRow(
            Transform parent,
            string name,
            string label,
            Func<string> valueProvider,
            Action<int> onDelta,
            out Text valueLabel)
        {
            RectTransform row = CreateRow(parent, name, 20f, 2f);
            var lbl = CreateLabel(row, "Label", label, 8, TextAnchor.MiddleLeft, TextPrimary, 18f);
            lbl.GetComponent<LayoutElement>().flexibleWidth = 1f;

            CreateActionButton(row, "Dec4", "-4", () => onDelta(-4), 22f, 18f);
            CreateActionButton(row, "Dec1", "-", () => onDelta(-1), 18f, 18f);

            Text val = CreateLabel(row, "Val", valueProvider(), 7, TextAnchor.MiddleCenter, TextPrimary, 18f);
            var vle = val.GetComponent<LayoutElement>();
            vle.minWidth = 60f;
            vle.preferredWidth = 64f;
            vle.flexibleWidth = 0f;

            CreateActionButton(row, "Inc1", "+", () => onDelta(1), 18f, 18f);
            CreateActionButton(row, "Inc4", "+4", () => onDelta(4), 22f, 18f);
            valueLabel = val;
        }

        public static RectTransform CreateScrollArea(Transform parent, string name, float preferredHeight = 110f)
        {
            return CreateScrollArea(parent, name, preferredHeight, out _);
        }

        public static RectTransform CreateScrollArea(Transform parent, string name, float preferredHeight, out ScrollRect scrollRect)
        {
            var scrollGo = new GameObject(name, typeof(RectTransform), typeof(Image), typeof(ScrollRect), typeof(LayoutElement));
            scrollGo.transform.SetParent(parent, false);

            var bgImg = scrollGo.GetComponent<Image>();
            Sprite bgSprite = SpriteTextureLoader.getSprite("ui/special/darkInputFieldEmpty");
            if (bgSprite != null)
            {
                bgImg.sprite = bgSprite;
                bgImg.type = Image.Type.Sliced;
                bgImg.color = Color.white;
            }
            else
            {
                bgImg.color = SubPanelColor;
            }
            bgImg.raycastTarget = true;

            var le = scrollGo.GetComponent<LayoutElement>();
            le.preferredHeight = preferredHeight;
            le.minHeight = 48f;
            le.flexibleWidth = 1f;
            le.flexibleHeight = 1f;

            var viewport = new GameObject("Viewport", typeof(RectTransform), typeof(RectMask2D));
            viewport.transform.SetParent(scrollGo.transform, false);
            var vpRt = viewport.GetComponent<RectTransform>();
            StretchRect(vpRt, new Vector2(3f, 3f), new Vector2(-11f, -3f));

            // Compact permanent 7 px vertical scrollbar on the right edge.
            var sbGo = new GameObject("Scrollbar Vertical", typeof(RectTransform), typeof(Image), typeof(Scrollbar));
            sbGo.transform.SetParent(scrollGo.transform, false);
            var sbRt = sbGo.GetComponent<RectTransform>();
            sbRt.anchorMin = new Vector2(1f, 0f);
            sbRt.anchorMax = new Vector2(1f, 1f);
            sbRt.pivot = new Vector2(1f, 0.5f);
            sbRt.offsetMin = new Vector2(-10f, 3f);
            sbRt.offsetMax = new Vector2(-3f, -3f);
            sbGo.GetComponent<Image>().color = new Color(0.05f, 0.06f, 0.08f, 0.7f);

            var slidingArea = new GameObject("Sliding Area", typeof(RectTransform));
            slidingArea.transform.SetParent(sbGo.transform, false);
            StretchRect(slidingArea.transform, new Vector2(0f, 2f), new Vector2(0f, -2f));

            var handleGo = new GameObject("Handle", typeof(RectTransform), typeof(Image));
            handleGo.transform.SetParent(slidingArea.transform, false);
            StretchRect(handleGo.transform, Vector2.zero, Vector2.zero);
            var handleImg = handleGo.GetComponent<Image>();
            Sprite handleSprite = SpriteTextureLoader.getSprite("ui/special/special_buttonGray");
            if (handleSprite != null)
            {
                handleImg.sprite = handleSprite;
                handleImg.type = Image.Type.Sliced;
                handleImg.color = Color.white;
            }
            else
            {
                handleImg.color = new Color(0.55f, 0.60f, 0.68f, 0.9f);
            }

            var scrollbar = sbGo.GetComponent<Scrollbar>();
            scrollbar.direction = Scrollbar.Direction.BottomToTop;
            scrollbar.handleRect = handleGo.GetComponent<RectTransform>();
            scrollbar.targetGraphic = handleImg;

            var content = new GameObject("Content", typeof(RectTransform), typeof(VerticalLayoutGroup), typeof(ContentSizeFitter));
            content.transform.SetParent(viewport.transform, false);
            var cRt = content.GetComponent<RectTransform>();
            cRt.anchorMin = new Vector2(0f, 1f);
            cRt.anchorMax = new Vector2(1f, 1f);
            cRt.pivot = new Vector2(0.5f, 1f);
            cRt.anchoredPosition = Vector2.zero;
            cRt.sizeDelta = Vector2.zero;

            var vl = content.GetComponent<VerticalLayoutGroup>();
            vl.spacing = 3f;
            vl.padding = new RectOffset(4, 4, 4, 4);
            vl.childAlignment = TextAnchor.UpperLeft;
            vl.childControlWidth = true;
            vl.childControlHeight = true;
            vl.childForceExpandWidth = true;
            vl.childForceExpandHeight = false;

            var fitter = content.GetComponent<ContentSizeFitter>();
            fitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;
            fitter.horizontalFit = ContentSizeFitter.FitMode.Unconstrained;

            scrollRect = scrollGo.GetComponent<ScrollRect>();
            scrollRect.viewport = vpRt;
            scrollRect.content = cRt;
            scrollRect.verticalScrollbar = scrollbar;
            scrollRect.verticalScrollbarVisibility = ScrollRect.ScrollbarVisibility.Permanent;
            scrollRect.horizontal = false;
            scrollRect.vertical = true;
            scrollRect.movementType = ScrollRect.MovementType.Clamped;
            scrollRect.scrollSensitivity = 24f;

            return cRt;
        }

        private static void StretchRect(Transform t, Vector2 offsetMin, Vector2 offsetMax)
        {
            if (t == null) return;
            var rt = t.GetComponent<RectTransform>();
            if (rt == null) return;
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.offsetMin = offsetMin;
            rt.offsetMax = offsetMax;
        }
    }
}
