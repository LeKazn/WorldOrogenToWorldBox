using System;
using NeoModLoader.General;
using NeoModLoader.General.UI.Prefabs;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;

namespace WorldOrogenToWorldBox.Mod.UI
{
    /// <summary>
    /// Compact UI helper built strictly on verified NeoModLoader 1.2.2 prefabs and Unity UI layouts.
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

        public static GameObject CreatePanel(Transform parent, string name, Color bgColor, bool vertical = true, float spacing = 3f, int padding = 4)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(Image));
            go.transform.SetParent(parent, false);
            var img = go.GetComponent<Image>();
            img.color = bgColor;

            if (vertical)
            {
                var vl = go.AddComponent<VerticalLayoutGroup>();
                vl.spacing = spacing;
                vl.padding = new RectOffset(padding, padding, padding, padding);
                vl.childAlignment = TextAnchor.UpperLeft;
                vl.childControlWidth = true;
                vl.childControlHeight = false;
                vl.childForceExpandWidth = true;
                vl.childForceExpandHeight = false;
            }

            return go;
        }

        public static RectTransform CreateRow(Transform parent, string name, float height, float spacing = 3f)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(HorizontalLayoutGroup), typeof(LayoutElement));
            go.transform.SetParent(parent, false);

            var le = go.GetComponent<LayoutElement>();
            le.preferredHeight = height;
            le.minHeight = height;
            le.flexibleHeight = 0f;

            var hl = go.GetComponent<HorizontalLayoutGroup>();
            hl.spacing = spacing;
            hl.childAlignment = TextAnchor.MiddleLeft;
            hl.childControlWidth = true;
            hl.childControlHeight = true;
            hl.childForceExpandWidth = false;
            hl.childForceExpandHeight = false;

            return go.GetComponent<RectTransform>();
        }

        public static Text CreateLabel(Transform parent, string name, string text, int fontSize = 8, TextAnchor align = TextAnchor.MiddleLeft, Color? color = null, float height = 14f)
        {
            Text t = OT.CreateText(parent, name, fontSize, align, color ?? TextPrimary);
            t.text = text ?? string.Empty;
            t.horizontalOverflow = HorizontalWrapMode.Wrap;
            t.verticalOverflow = VerticalWrapMode.Overflow;
            var le = t.gameObject.AddComponent<LayoutElement>();
            le.minHeight = height;
            le.preferredHeight = height;
            le.flexibleWidth = 1f;
            return t;
        }

        public static SimpleButton CreateActionButton(Transform parent, string name, string label, UnityAction onClick, float width = 64f, float height = 18f, bool primary = false)
        {
            var btn = UnityEngine.Object.Instantiate(SimpleButton.Prefab, parent);
            btn.name = name;
            btn.transform.localScale = Vector3.one;
            btn.Setup(onClick ?? (() => { }), null, label, new Vector2(width, height));
            btn.Background.sprite = SpriteTextureLoader.getSprite(
                primary ? "ui/special/special_buttonRed" : "ui/special/special_buttonGray");
            btn.Background.type = Image.Type.Sliced;

            if (btn.Text != null)
            {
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
            return btn;
        }

        public static TextInput CreateInputBox(Transform parent, string name, string initialValue, UnityAction<string> onEndEdit, float width = 180f, float height = 18f)
        {
            var input = UnityEngine.Object.Instantiate(TextInput.Prefab, parent);
            input.name = name;
            input.transform.localScale = Vector3.one;
            input.SetSize(new Vector2(width, height));
            input.Setup(initialValue ?? string.Empty, onEndEdit);
            if (input.text != null)
            {
                input.text.fontSize = 7;
                input.text.supportRichText = false;
            }
            if (input.tip_button != null) input.tip_button.enabled = false;

            var le = input.GetComponent<LayoutElement>();
            if (le == null) le = input.gameObject.AddComponent<LayoutElement>();
            le.minHeight = height;
            le.preferredHeight = height;
            le.flexibleWidth = 1f;
            return input;
        }

        public static NeoModLoader.General.UI.Prefabs.SwitchButton CreateToggleRow(Transform parent, string name, string label, bool initialValue, Action<bool> onChanged, out Text labelText)
        {
            RectTransform row = CreateRow(parent, name, 18f, 4f);
            labelText = CreateLabel(row, "Label", label, 8, TextAnchor.MiddleLeft, TextPrimary, 16f);

            var sw = UnityEngine.Object.Instantiate(NeoModLoader.General.UI.Prefabs.SwitchButton.Prefab, row);
            sw.name = "Toggle";
            sw.transform.localScale = Vector3.one;
            bool state = initialValue;
            sw.Setup(state, () =>
            {
                state = !state;
                onChanged?.Invoke(state);
            });

            var le = sw.GetComponent<LayoutElement>();
            if (le == null) le = sw.gameObject.AddComponent<LayoutElement>();
            le.minWidth = 48f;
            le.preferredWidth = 48f;
            le.minHeight = 16f;
            le.preferredHeight = 16f;
            le.flexibleWidth = 0f;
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
            RectTransform row = CreateRow(parent, name, 22f, 3f);

            var lbl = CreateLabel(row, "Label", label, 7, TextAnchor.MiddleLeft, TextPrimary, 16f);
            var lblLe = lbl.GetComponent<LayoutElement>();
            lblLe.minWidth = 82f;
            lblLe.preferredWidth = 90f;
            lblLe.flexibleWidth = 0f;

            var bar = UnityEngine.Object.Instantiate(SliderBar.Prefab, row);
            bar.name = "Slider";
            bar.transform.localScale = Vector3.one;
            bar.SetSize(new Vector2(105f, 18f));

            Text valLbl = CreateLabel(row, "Value", formatValue(initialValue), 7, TextAnchor.MiddleRight, TextMuted, 16f);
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
            barLe.minWidth = 70f;
            barLe.preferredWidth = 105f;
            barLe.minHeight = 18f;
            barLe.preferredHeight = 18f;
            barLe.flexibleWidth = 1f;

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
            RectTransform row = CreateRow(parent, name, 18f, 3f);
            var lbl = CreateLabel(row, "Label", label, 8, TextAnchor.MiddleLeft, TextPrimary, 16f);
            lbl.GetComponent<LayoutElement>().flexibleWidth = 1f;

            CreateActionButton(row, "Dec", "-", () => onDelta(-1), 22f, 16f);

            Text val = CreateLabel(row, "Val", valueProvider(), 8, TextAnchor.MiddleCenter, TextPrimary, 16f);
            var vle = val.GetComponent<LayoutElement>();
            vle.minWidth = 72f;
            vle.preferredWidth = 78f;
            vle.flexibleWidth = 0f;

            CreateActionButton(row, "Inc", "+", () => onDelta(1), 22f, 16f);
            valueLabel = val;
        }

        public static RectTransform CreateScrollArea(Transform parent, string name, float preferredHeight = 110f)
        {
            var scrollGo = new GameObject(name, typeof(RectTransform), typeof(Image), typeof(ScrollRect), typeof(LayoutElement));
            scrollGo.transform.SetParent(parent, false);
            scrollGo.GetComponent<Image>().color = SubPanelColor;

            var le = scrollGo.GetComponent<LayoutElement>();
            le.preferredHeight = preferredHeight;
            le.minHeight = 40f;
            le.flexibleWidth = 1f;
            le.flexibleHeight = 1f;

            var viewport = new GameObject("Viewport", typeof(RectTransform), typeof(Image), typeof(Mask));
            viewport.transform.SetParent(scrollGo.transform, false);
            var vpRt = viewport.GetComponent<RectTransform>();
            vpRt.anchorMin = Vector2.zero;
            vpRt.anchorMax = Vector2.one;
            vpRt.offsetMin = new Vector2(2f, 2f);
            vpRt.offsetMax = new Vector2(-2f, -2f);
            viewport.GetComponent<Image>().color = new Color(1f, 1f, 1f, 0.02f);
            viewport.GetComponent<Mask>().showMaskGraphic = false;

            var content = new GameObject("Content", typeof(RectTransform), typeof(VerticalLayoutGroup), typeof(ContentSizeFitter));
            content.transform.SetParent(viewport.transform, false);
            var cRt = content.GetComponent<RectTransform>();
            cRt.anchorMin = new Vector2(0f, 1f);
            cRt.anchorMax = new Vector2(1f, 1f);
            cRt.pivot = new Vector2(0.5f, 1f);
            cRt.anchoredPosition = Vector2.zero;
            cRt.sizeDelta = Vector2.zero;

            var vl = content.GetComponent<VerticalLayoutGroup>();
            vl.spacing = 2f;
            vl.padding = new RectOffset(3, 3, 3, 3);
            vl.childAlignment = TextAnchor.UpperLeft;
            vl.childControlWidth = true;
            vl.childControlHeight = false;
            vl.childForceExpandWidth = true;
            vl.childForceExpandHeight = false;

            var fitter = content.GetComponent<ContentSizeFitter>();
            fitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;
            fitter.horizontalFit = ContentSizeFitter.FitMode.Unconstrained;

            var sr = scrollGo.GetComponent<ScrollRect>();
            sr.viewport = vpRt;
            sr.content = cRt;
            sr.horizontal = false;
            sr.vertical = true;
            sr.movementType = ScrollRect.MovementType.Clamped;
            sr.scrollSensitivity = 16f;

            return cRt;
        }
    }
}
