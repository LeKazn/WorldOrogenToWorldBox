using System;
using System.Collections.Generic;
using NeoModLoader.General.UI.Prefabs;
using UnityEngine;
using UnityEngine.UI;
using WorldOrogenCore.Discovery;
using WorldOrogenCore.Processing;

namespace WorldOrogenToWorldBox.Mod.UI
{
    /// <summary>
    /// Displays detected World Orogen layers (Data/Colour/Vector/Ignored badges), per-layer enable toggles,
    /// and a season selector when multiple seasonal exports are present.
    /// </summary>
    public sealed class LayerListPanel
    {
        private readonly RectTransform _content;
        private readonly ScrollRect _scrollRect;
        private readonly Text _seasonValueText;
        private readonly SimpleButton _seasonButton;
        private readonly Action _onChanged;

        private DetectedExportManifest _manifest;
        private ImportSettings _settings;

        public LayerListPanel(Transform parent, Action onChanged)
        {
            _onChanged = onChanged;

            var container = UiFactory.CreatePanel(
                parent,
                "LayerListPanel",
                Color.white,
                true,
                3f,
                5,
                spritePath: "ui/special/windowInnerSliced");
            var cle = container.AddComponent<LayoutElement>();
            cle.flexibleWidth = 1f;
            cle.flexibleHeight = 1f;
            cle.minHeight = 96f;

            RectTransform headerRow = UiFactory.CreateRow(container.transform, "HeaderRow", 18f, 4f);
            UiFactory.CreateLabel(headerRow, "Header", UiFactory.SafeLoc("wo_layers_header", "Detected Layers"), 8, TextAnchor.MiddleLeft, UiFactory.TextPrimary, 16f);

            _seasonButton = UiFactory.CreateActionButton(headerRow, "SeasonBtn", FormatSeason(SeasonKind.Year), CycleSeason, 58f, 16f);
            _seasonValueText = _seasonButton.Text;
            _seasonButton.gameObject.SetActive(false);

            _content = UiFactory.CreateScrollArea(container.transform, "LayersScroll", 78f, out _scrollRect);
            Rebuild();
        }

        public void Bind(DetectedExportManifest manifest, ImportSettings settings)
        {
            _manifest = manifest;
            _settings = settings;
            Rebuild();
        }

        private void CycleSeason()
        {
            if (_manifest == null || _settings == null || _manifest.AvailableSeasons.Count <= 1)
                return;

            int idx = -1;
            for (int i = 0; i < _manifest.AvailableSeasons.Count; i++)
            {
                if (_manifest.AvailableSeasons[i] == _settings.Season)
                {
                    idx = i;
                    break;
                }
            }
            int next = (idx + 1) % _manifest.AvailableSeasons.Count;
            _settings.Season = _manifest.AvailableSeasons[next];
            _seasonValueText.text = FormatSeason(_settings.Season);
            _onChanged?.Invoke();
        }

        private void Rebuild()
        {
            for (int i = _content.childCount - 1; i >= 0; i--)
                UnityEngine.Object.Destroy(_content.GetChild(i).gameObject);

            if (_manifest == null || _settings == null)
            {
                _seasonButton.gameObject.SetActive(false);
                UiFactory.CreateLabel(_content, "Empty", UiFactory.SafeLoc("wo_no_source", "Select a World Orogen export."), 7, TextAnchor.MiddleLeft, UiFactory.TextMuted, 16f);
                LayoutRebuilder.ForceRebuildLayoutImmediate(_content);
                if (_scrollRect != null) _scrollRect.verticalNormalizedPosition = 1f;
                return;
            }

            bool showSeason = _manifest.AvailableSeasons.Count > 1;
            _seasonButton.gameObject.SetActive(showSeason);
            if (showSeason)
            {
                _seasonValueText.text = FormatSeason(_settings.Season);
            }

            foreach (var layer in _manifest.AllLayers)
            {
                bool isIgnored = !layer.IsRepresentable;
                bool isEnabled = !isIgnored && (_settings.DisabledEntryPaths == null || !_settings.DisabledEntryPaths.Contains(layer.RelativePath));

                RectTransform row = UiFactory.CreateRow(_content, "Layer_" + layer.FileName, 18f, 3f);

                if (!isIgnored)
                {
                    string capturedPath = layer.RelativePath;
                    Text btnLabel = null;
                    SimpleButton toggle = UiFactory.CreateActionButton(row, "Chk", isEnabled ? "ON" : "OFF", null, 28f, 16f, primary: isEnabled);
                    btnLabel = toggle.Text;
                    toggle.Button.onClick.RemoveAllListeners();
                    toggle.Button.onClick.AddListener(() =>
                    {
                        if (_settings.DisabledEntryPaths == null)
                            _settings.DisabledEntryPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                        bool nowDisabled = _settings.DisabledEntryPaths.Contains(capturedPath);
                        if (nowDisabled)
                            _settings.DisabledEntryPaths.Remove(capturedPath);
                        else
                            _settings.DisabledEntryPaths.Add(capturedPath);

                        bool enabledNow = !_settings.DisabledEntryPaths.Contains(capturedPath);
                        if (btnLabel != null) btnLabel.text = enabledNow ? "ON" : "OFF";
                        Sprite sp = SpriteTextureLoader.getSprite(
                            enabledNow ? "ui/special/special_buttonRed" : "ui/special/special_buttonGray");
                        if (sp != null) toggle.Background.sprite = sp;
                        _onChanged?.Invoke();
                    });
                }
                else
                {
                    var dash = UiFactory.CreateLabel(row, "Dash", "-", 7, TextAnchor.MiddleCenter, UiFactory.TextMuted, 16f);
                    var dle = dash.GetComponent<LayoutElement>();
                    dle.minWidth = 28f;
                    dle.preferredWidth = 28f;
                    dle.flexibleWidth = 0f;
                }

                string nameText = ShortenFileName(layer.FileName);
                Color nameColor = isIgnored ? UiFactory.TextMuted : UiFactory.TextPrimary;
                var nameLbl = UiFactory.CreateLabel(row, "Name", nameText, 7, TextAnchor.MiddleLeft, nameColor, 16f);
                nameLbl.horizontalOverflow = HorizontalWrapMode.Wrap;
                nameLbl.GetComponent<LayoutElement>().flexibleWidth = 1f;

                string badge = GetBadge(layer);
                Color badgeColor = isIgnored ? UiFactory.TextMuted : (layer.Variant == LayerVariant.Data16Bit ? UiFactory.TextSuccess : UiFactory.AccentBlue);
                var badgeLbl = UiFactory.CreateLabel(row, "Badge", badge, 6, TextAnchor.MiddleRight, badgeColor, 16f);
                var ble = badgeLbl.GetComponent<LayoutElement>();
                ble.minWidth = 44f;
                ble.preferredWidth = 48f;
                ble.flexibleWidth = 0f;
            }

            LayoutRebuilder.ForceRebuildLayoutImmediate(_content);
            if (_scrollRect != null) _scrollRect.verticalNormalizedPosition = 1f;
        }

        private static string GetBadge(DetectedLayer layer)
        {
            if (!layer.IsRepresentable) return UiFactory.SafeLoc("wo_badge_ignored", "SKIPPED");
            switch (layer.Variant)
            {
                case LayerVariant.Data16Bit: return UiFactory.SafeLoc("wo_badge_data16", "DATA 16b");
                case LayerVariant.Data8Bit: return UiFactory.SafeLoc("wo_badge_data8", "DATA 8b");
                case LayerVariant.VectorData: return UiFactory.SafeLoc("wo_badge_vector", "VECTOR");
                default: return UiFactory.SafeLoc("wo_badge_colour", "COLOUR");
            }
        }

        private static string FormatSeason(SeasonKind season)
        {
            switch (season)
            {
                case SeasonKind.January: return UiFactory.SafeLoc("wo_season_jan", "Jan");
                case SeasonKind.July: return UiFactory.SafeLoc("wo_season_jul", "Jul");
                default: return UiFactory.SafeLoc("wo_season_year", "Year");
            }
        }

        private static string ShortenFileName(string name)
        {
            if (string.IsNullOrEmpty(name)) return string.Empty;
            if (name.Length <= 26) return name;
            return "..." + name.Substring(name.Length - 23);
        }
    }
}
