using System;
using System.Collections.Generic;
using System.Globalization;
using NeoModLoader.General.UI.Prefabs;
using UnityEngine;
using UnityEngine.UI;
using WorldOrogenCore.Discovery;
using WorldOrogenCore.Processing;

namespace WorldOrogenToWorldBox.Mod.UI
{
    /// <summary>
    /// Four-tab right-hand settings panel (Size, Terrain, Biomes, Sim) driving ImportSettings.
    /// Enforces strict WorldBox chunks * 64 &lt; active crop size and shows soft warning above 150 chunks.
    /// </summary>
    public sealed class SettingsTabsPanel
    {
        private static readonly (int W, int H)[] PresetCandidates =
        {
            (4, 2), (6, 3), (8, 4), (12, 6), (16, 8), (20, 10),
            (24, 12), (30, 15), (36, 18), (44, 22), (52, 26), (60, 30), (64, 32)
        };

        private readonly Action _onSettingsChanged;
        private readonly GameObject[] _pages = new GameObject[4];
        private readonly SimpleButton[] _tabButtons = new SimpleButton[4];

        // Dynamic controls refreshed on source load or size change
        private readonly RectTransform _scrollContent;
        private readonly ScrollRect _scrollRect;
        private Text _sourceInfoText;
        private Text _widthValText;
        private Text _heightValText;
        private Text _largeWarnText;
        private Text _presetsHeader;
        private GameObject _presetsContainer;
        private Text _bankValText;
        private SliderBar _u0Slider, _u1Slider, _v0Slider, _v1Slider;
        private Text _u0Val, _u1Val, _v0Val, _v1Val;

        private DetectedExportManifest _manifest;
        private ImportSettings _settings;
        private bool _suppressCallbacks;

        public SettingsTabsPanel(Transform parent, ImportSettings initialSettings, Action onSettingsChanged)
        {
            _settings = initialSettings;
            _onSettingsChanged = onSettingsChanged;

            var container = UiFactory.CreatePanel(
                parent,
                "SettingsTabsPanel",
                Color.white,
                true,
                4f,
                5,
                spritePath: "ui/special/windowInnerSliced");
            var cle = container.AddComponent<LayoutElement>();
            cle.flexibleWidth = 1f;
            cle.flexibleHeight = 1f;

            // Tab bar
            RectTransform tabRow = UiFactory.CreateRow(container.transform, "TabBar", 20f, 3f);
            string[] labels =
            {
                UiFactory.SafeLoc("wo_tab_size", "Size"),
                UiFactory.SafeLoc("wo_tab_terrain", "Terrain"),
                UiFactory.SafeLoc("wo_tab_biomes", "Biomes"),
                UiFactory.SafeLoc("wo_tab_sim", "Sim")
            };

            for (int i = 0; i < 4; i++)
            {
                int tabIndex = i;
                var btn = UiFactory.CreateActionButton(tabRow, "Tab_" + i, labels[i], () => SelectTab(tabIndex), 50f, 18f, primary: i == 0);
                var btnLe = btn.GetComponent<LayoutElement>();
                btnLe.minWidth = 50f;
                btnLe.flexibleWidth = 1f;
                _tabButtons[i] = btn;
            }

            // Scrollable pages host
            _scrollContent = UiFactory.CreateScrollArea(container.transform, "SettingsScroll", 220f, out _scrollRect);

            _pages[0] = BuildSizePage(_scrollContent);
            _pages[1] = BuildTerrainPage(_scrollContent);
            _pages[2] = BuildBiomesPage(_scrollContent);
            _pages[3] = BuildSimPage(_scrollContent);

            SelectTab(0);
        }

        public void Bind(DetectedExportManifest manifest, ImportSettings settings)
        {
            _manifest = manifest;
            _settings = settings;
            RefreshSizeUI();
        }

        private void SelectTab(int index)
        {
            for (int i = 0; i < _pages.Length; i++)
            {
                bool active = i == index;
                _pages[i].SetActive(active);
                Sprite sp = SpriteTextureLoader.getSprite(
                    active ? "ui/special/special_buttonRed" : "ui/special/special_buttonGray");
                if (sp != null) _tabButtons[i].Background.sprite = sp;
            }

            if (_scrollContent != null)
            {
                LayoutRebuilder.ForceRebuildLayoutImmediate(_scrollContent);
            }
            if (_scrollRect != null)
            {
                _scrollRect.verticalNormalizedPosition = 1f;
            }
        }

        private GameObject BuildSizePage(Transform parent)
        {
            var page = UiFactory.CreatePanel(parent, "Page_Size", Color.clear, true, 4f, 2);

            _sourceInfoText = UiFactory.CreateLabel(page.transform, "SourceInfo", UiFactory.SafeLoc("wo_no_source", "No export loaded."), 7, TextAnchor.MiddleLeft, UiFactory.TextMuted, 16f);

            UiFactory.CreateChunkStepperRow(
                page.transform, "WidthChunks",
                UiFactory.SafeLoc("wo_width_chunks", "Width (chunks)"),
                () => FormatChunkVal(_settings.WidthChunks),
                delta => AdjustChunks(delta, 0),
                out _widthValText);

            UiFactory.CreateChunkStepperRow(
                page.transform, "HeightChunks",
                UiFactory.SafeLoc("wo_height_chunks", "Height (chunks)"),
                () => FormatChunkVal(_settings.HeightChunks),
                delta => AdjustChunks(0, delta),
                out _heightValText);

            UiFactory.CreateToggleRow(
                page.transform, "LockAspect",
                UiFactory.SafeLoc("wo_lock_aspect", "Lock aspect ratio"),
                _settings.LockAspectRatio,
                v => { _settings.LockAspectRatio = v; },
                out _);

            _presetsHeader = UiFactory.CreateLabel(page.transform, "PresetsLbl", UiFactory.SafeLoc("wo_presets", "Presets"), 7, TextAnchor.MiddleLeft, UiFactory.TextMuted, 14f);
            _presetsContainer = UiFactory.CreatePanel(page.transform, "PresetsGrid", Color.clear, true, 2f, 0);
            _presetsHeader.gameObject.SetActive(false);
            _presetsContainer.SetActive(false);

            UiFactory.CreateSliderRow(
                page.transform, "LonWrap",
                UiFactory.SafeLoc("wo_lon_wrap", "Center lon"),
                (float)_settings.CenterLongitudeDeg, -180f, 180f, true,
                v => $"{v:0}°",
                v => { _settings.CenterLongitudeDeg = v; NotifyChanged(); },
                out _);

            RectTransform cropFullRow = UiFactory.CreateRow(page.transform, "CropFullRow", 20f, 4f);
            UiFactory.CreateLabel(cropFullRow, "Label", UiFactory.SafeLoc("wo_crop_full", "Full planet"), 8, TextAnchor.MiddleLeft, UiFactory.TextPrimary, 18f);
            UiFactory.CreateActionButton(cropFullRow, "ResetCrop", "100%", () =>
            {
                _suppressCallbacks = true;
                _settings.CropMinU = 0.0;
                _settings.CropMaxU = 1.0;
                _settings.CropMinV = 0.0;
                _settings.CropMaxV = 1.0;
                _u0Slider.slider.value = 0f;
                _u1Slider.slider.value = 1f;
                _v0Slider.slider.value = 0f;
                _v1Slider.slider.value = 1f;
                _u0Val.text = "0%"; _u1Val.text = "100%";
                _v0Val.text = "0%"; _v1Val.text = "100%";
                _suppressCallbacks = false;
                RefreshSizeUI();
                NotifyChanged();
            }, 54f, 18f);

            _u0Slider = UiFactory.CreateSliderRow(page.transform, "CropU0", UiFactory.SafeLoc("wo_crop_u0", "Crop left (U0)"), (float)_settings.CropMinU, 0f, 0.9f, false, v => $"{v * 100f:0}%", v => UpdateCrop(u0: v), out _u0Val);
            _u1Slider = UiFactory.CreateSliderRow(page.transform, "CropU1", UiFactory.SafeLoc("wo_crop_u1", "Crop right (U1)"), (float)_settings.CropMaxU, 0.1f, 1f, false, v => $"{v * 100f:0}%", v => UpdateCrop(u1: v), out _u1Val);
            _v0Slider = UiFactory.CreateSliderRow(page.transform, "CropV0", UiFactory.SafeLoc("wo_crop_v0", "Crop top (V0)"), (float)_settings.CropMinV, 0f, 0.9f, false, v => $"{v * 100f:0}%", v => UpdateCrop(v0: v), out _v0Val);
            _v1Slider = UiFactory.CreateSliderRow(page.transform, "CropV1", UiFactory.SafeLoc("wo_crop_v1", "Crop bottom (V1)"), (float)_settings.CropMaxV, 0.1f, 1f, false, v => $"{v * 100f:0}%", v => UpdateCrop(v1: v), out _v1Val);

            _largeWarnText = UiFactory.CreateLabel(page.transform, "LargeWarn", string.Empty, 7, TextAnchor.MiddleLeft, UiFactory.TextWarning, 28f);
            _largeWarnText.gameObject.SetActive(false);

            return page;
        }

        private GameObject BuildTerrainPage(Transform parent)
        {
            var page = UiFactory.CreatePanel(parent, "Page_Terrain", Color.clear, true, 4f, 2);

            UiFactory.CreateSliderRow(page.transform, "SeaLevel", UiFactory.SafeLoc("wo_sea_level", "Sea level (km)"), (float)_settings.SeaLevelOffsetKm, -2.0f, 2.0f, false, v => $"{v:+0.0;-0.0;0.0}", v => { _settings.SeaLevelOffsetKm = v; NotifyChanged(); }, out _);

            Text beachVal = null;
            UiFactory.CreateStepperRow(page.transform, "BeachWidth", UiFactory.SafeLoc("wo_beach_width", "Beach width"), () => _settings.BeachWidthTiles.ToString(CultureInfo.InvariantCulture), d =>
            {
                _settings.BeachWidthTiles = Mathf.Clamp(_settings.BeachWidthTiles + d, 0, 3);
                if (beachVal != null) beachVal.text = _settings.BeachWidthTiles.ToString(CultureInfo.InvariantCulture);
                NotifyChanged();
            }, out beachVal);

            UiFactory.CreateSliderRow(page.transform, "HillsKm", UiFactory.SafeLoc("wo_hills_km", "Hills (km)"), (float)_settings.HillsMaxKm, 1.5f, 4.0f, false, v => $"{v:0.0}", v => { _settings.HillsMaxKm = v; NotifyChanged(); }, out _);
            UiFactory.CreateSliderRow(page.transform, "MountainsKm", UiFactory.SafeLoc("wo_mountains_km", "Mountains (km)"), (float)_settings.MountainsMaxKm, 2.5f, 5.5f, false, v => $"{v:0.0}", v => { _settings.MountainsMaxKm = v; NotifyChanged(); }, out _);
            UiFactory.CreateSliderRow(page.transform, "SnowLineKm", UiFactory.SafeLoc("wo_snow_line_km", "Snow line (km)"), (float)_settings.SnowLineKm, 2.0f, 6.0f, false, v => $"{v:0.0}", v => { _settings.SnowLineKm = v; NotifyChanged(); }, out _);
            UiFactory.CreateToggleRow(page.transform, "EnableSummit", UiFactory.SafeLoc("wo_summit_enable", "Enable summit peaks"), _settings.EnableSummit, v => { _settings.EnableSummit = v; NotifyChanged(); }, out _);

            UiFactory.CreateSliderRow(page.transform, "RiverDetail", UiFactory.SafeLoc("wo_river_detail", "River detail"), _settings.RiverDetail, 0f, 1f, false, v => $"{v * 100f:0}%", v => { _settings.RiverDetail = v; NotifyChanged(); }, out _);

            Text rwVal = null;
            UiFactory.CreateStepperRow(page.transform, "RiverWidth", UiFactory.SafeLoc("wo_river_width", "Max river width"), () => _settings.MaxRiverWidthTiles.ToString(CultureInfo.InvariantCulture), d =>
            {
                _settings.MaxRiverWidthTiles = Mathf.Clamp(_settings.MaxRiverWidthTiles + d, 1, 3);
                if (rwVal != null) rwVal.text = _settings.MaxRiverWidthTiles.ToString(CultureInfo.InvariantCulture);
                NotifyChanged();
            }, out rwVal);

            RectTransform bankRow = UiFactory.CreateRow(page.transform, "BankStyleRow", 20f, 3f);
            UiFactory.CreateLabel(bankRow, "Label", UiFactory.SafeLoc("wo_river_banks", "River banks"), 8, TextAnchor.MiddleLeft, UiFactory.TextPrimary, 18f);
            SimpleButton bankBtn = UiFactory.CreateActionButton(bankRow, "CycleBank", FormatBank(_settings.RiverBankStyle), CycleBankStyle, 82f, 18f);
            _bankValText = bankBtn.Text;

            return page;
        }

        private GameObject BuildBiomesPage(Transform parent)
        {
            var page = UiFactory.CreatePanel(parent, "Page_Biomes", Color.clear, true, 4f, 2);

            UiFactory.CreateToggleRow(page.transform, "Thematic", UiFactory.SafeLoc("wo_thematic_biomes", "Special/thematic biomes"), _settings.EnableThematicBiomes, v => { _settings.EnableThematicBiomes = v; NotifyChanged(); }, out _);
            UiFactory.CreateToggleRow(page.transform, "SeaIce", UiFactory.SafeLoc("wo_sea_ice", "Polar sea ice"), _settings.EnableSeaIce, v => { _settings.EnableSeaIce = v; NotifyChanged(); }, out _);
            UiFactory.CreateSliderRow(page.transform, "Minerals", UiFactory.SafeLoc("wo_mineral_density", "Mineral density"), _settings.MineralDensity, 0f, 1f, false, v => $"{v * 100f:0}%", v => { _settings.MineralDensity = v; NotifyChanged(); }, out _);
            UiFactory.CreateSliderRow(page.transform, "Flora", UiFactory.SafeLoc("wo_flora_density", "Flora density"), _settings.FloraDensity, 0f, 1f, false, v => $"{v * 100f:0}%", v => { _settings.FloraDensity = v; NotifyChanged(); }, out _);

            return page;
        }

        private GameObject BuildSimPage(Transform parent)
        {
            var page = UiFactory.CreatePanel(parent, "Page_Sim", Color.clear, true, 4f, 2);

            UiFactory.CreateToggleRow(page.transform, "VolcanicOn", UiFactory.SafeLoc("wo_spawn_volcanic", "Volcanoes & geysers"), _settings.SpawnVolcanicFeatures, v => { _settings.SpawnVolcanicFeatures = v; }, out _);
            UiFactory.CreateToggleRow(page.transform, "WildlifeOn", UiFactory.SafeLoc("wo_spawn_wildlife", "Spawn wildlife"), _settings.SpawnWildlife, v => { _settings.SpawnWildlife = v; }, out _);
            UiFactory.CreateSliderRow(page.transform, "WildlifeDens", UiFactory.SafeLoc("wo_wildlife_density", "Wildlife density"), _settings.WildlifeDensity, 0f, 1f, false, v => $"{v * 100f:0}%", v => { _settings.WildlifeDensity = v; }, out _);
            UiFactory.CreateToggleRow(page.transform, "PreserveLaws", UiFactory.SafeLoc("wo_preserve_laws", "Preserve WO borders (Laws)"), _settings.PreserveOrogenWorldLaws, v => { _settings.PreserveOrogenWorldLaws = v; }, out _);
            UiFactory.CreateToggleRow(page.transform, "ForeverCold", UiFactory.SafeLoc("wo_forever_cold", "Forever Cold world law"), _settings.EnableForeverColdLaw, v => { _settings.EnableForeverColdLaw = v; }, out _);

            RectTransform seedRow = UiFactory.CreateRow(page.transform, "SeedRow", 22f, 4f);
            var seedLbl = UiFactory.CreateLabel(seedRow, "Label", UiFactory.SafeLoc("wo_seed", "Seed"), 8, TextAnchor.MiddleLeft, UiFactory.TextPrimary, 18f);
            seedLbl.GetComponent<LayoutElement>().minWidth = 60f;
            seedLbl.GetComponent<LayoutElement>().flexibleWidth = 0f;

            UiFactory.CreateInputBox(seedRow, "SeedInput", _settings.Seed.ToString(CultureInfo.InvariantCulture), val =>
            {
                if (int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed))
                {
                    _settings.Seed = parsed;
                    NotifyChanged();
                }
            }, 120f, 20f);

            return page;
        }

        private void AdjustChunks(int dW, int dH)
        {
            if (_manifest == null) return;
            var (maxW, maxH) = GetMaxChunks();
            if (maxW < 1 || maxH < 1) return;

            double aspect = GetCurrentAspectRatio();
            int nextW = Mathf.Clamp(_settings.WidthChunks + dW, 1, maxW);
            int nextH = Mathf.Clamp(_settings.HeightChunks + dH, 1, maxH);

            if (_settings.LockAspectRatio)
            {
                if (dW != 0)
                    nextH = Mathf.Clamp(Mathf.RoundToInt((float)(nextW / aspect)), 1, maxH);
                else if (dH != 0)
                    nextW = Mathf.Clamp(Mathf.RoundToInt((float)(nextH * aspect)), 1, maxW);
            }

            _settings.WidthChunks = nextW;
            _settings.HeightChunks = nextH;
            RefreshSizeUI();
            NotifyChanged();
        }

        private void UpdateCrop(float? u0 = null, float? u1 = null, float? v0 = null, float? v1 = null)
        {
            if (_suppressCallbacks) return;
            double newU0 = u0.HasValue ? u0.Value : _settings.CropMinU;
            double newU1 = u1.HasValue ? u1.Value : _settings.CropMaxU;
            double newV0 = v0.HasValue ? v0.Value : _settings.CropMinV;
            double newV1 = v1.HasValue ? v1.Value : _settings.CropMaxV;

            if (newU1 <= newU0 + 0.05) newU1 = Math.Min(1.0, newU0 + 0.05);
            if (newV1 <= newV0 + 0.05) newV1 = Math.Min(1.0, newV0 + 0.05);

            _settings.CropMinU = newU0;
            _settings.CropMaxU = newU1;
            _settings.CropMinV = newV0;
            _settings.CropMaxV = newV1;
            RefreshSizeUI();
            NotifyChanged();
        }

        private void CycleBankStyle()
        {
            _settings.RiverBankStyle = _settings.RiverBankStyle switch
            {
                RiverBankStyle.None => RiverBankStyle.FertileSoil,
                RiverBankStyle.FertileSoil => RiverBankStyle.Sand,
                _ => RiverBankStyle.None
            };
            if (_bankValText != null) _bankValText.text = FormatBank(_settings.RiverBankStyle);
            NotifyChanged();
        }

        private void RefreshSizeUI()
        {
            if (_manifest != null)
            {
                var (maxW, maxH) = GetMaxChunks();
                if (maxW >= 1 && maxH >= 1)
                {
                    _settings.WidthChunks = Mathf.Clamp(_settings.WidthChunks, 1, maxW);
                    _settings.HeightChunks = Mathf.Clamp(_settings.HeightChunks, 1, maxH);
                }

                string fmt = UiFactory.SafeLoc("wo_source_info", "Source: {0} ({1}x{2} px)");
                _sourceInfoText.text = string.Format(CultureInfo.InvariantCulture, fmt, _manifest.DisplayName, _manifest.PrimaryWidth, _manifest.PrimaryHeight);
                RebuildPresets(maxW, maxH);
            }
            else
            {
                _sourceInfoText.text = UiFactory.SafeLoc("wo_no_source", "No export loaded.");
            }

            _widthValText.text = FormatChunkVal(_settings.WidthChunks);
            _heightValText.text = FormatChunkVal(_settings.HeightChunks);

            long totalChunks = (long)_settings.WidthChunks * _settings.HeightChunks;
            double estGb = EquirectangularValidator.EstimatePeakMemoryGb(_settings.WidthChunks, _settings.HeightChunks);
            bool showWarn = totalChunks > EquirectangularValidator.SoftChunkWarningThreshold;
            _largeWarnText.gameObject.SetActive(showWarn);
            if (showWarn)
            {
                if (totalChunks > EquirectangularValidator.MaxViable20GbChunks)
                {
                    _largeWarnText.color = UiFactory.TextError;
                    string warnFmt = UiFactory.SafeLoc("wo_extreme_map_warn", "Extreme ({0} ch, ~{1:0.0} GB): exceeds ~20 GB RAM ceiling!");
                    _largeWarnText.text = string.Format(CultureInfo.InvariantCulture, warnFmt, totalChunks, estGb);
                }
                else if (totalChunks >= EquirectangularValidator.HeavyChunkWarningThreshold)
                {
                    _largeWarnText.color = UiFactory.TextWarning;
                    string warnFmt = UiFactory.SafeLoc("wo_very_large_map_warn", "Very large ({0} ch, ~{1:0.0} GB RAM): needs 16-20 GB PC.");
                    _largeWarnText.text = string.Format(CultureInfo.InvariantCulture, warnFmt, totalChunks, estGb);
                }
                else
                {
                    _largeWarnText.color = UiFactory.TextWarning;
                    string warnFmt = UiFactory.SafeLoc("wo_large_map_warn", "Large map ({0} ch, ~{1:0.0} GB RAM) uses extra RAM/CPU.");
                    _largeWarnText.text = string.Format(CultureInfo.InvariantCulture, warnFmt, totalChunks, estGb);
                }
            }
        }

        private void RebuildPresets(int maxW, int maxH)
        {
            Transform gridT = _presetsContainer.transform;
            for (int i = gridT.childCount - 1; i >= 0; i--)
                UnityEngine.Object.Destroy(gridT.GetChild(i).gameObject);

            var entries = new List<(int W, int H, string Label, bool Primary)>();
            foreach (var p in PresetCandidates)
            {
                if (p.W > maxW || p.H > maxH) continue;
                entries.Add((p.W, p.H, $"{p.W}x{p.H}", false));
            }

            var (recW, recH) = EquirectangularValidator.GetRecommendedMaxChunks(
                maxW, maxH, GetCurrentAspectRatio(), EquirectangularValidator.MaxViable20GbChunks);
            if (recW >= 1 && recH >= 1)
            {
                bool exists = false;
                for (int i = 0; i < entries.Count; i++)
                {
                    if (entries[i].W == recW && entries[i].H == recH)
                    {
                        exists = true;
                        break;
                    }
                }
                if (!exists)
                {
                    string maxFmt = UiFactory.SafeLoc("wo_preset_max", "Max {0}x{1}");
                    entries.Add((recW, recH, string.Format(CultureInfo.InvariantCulture, maxFmt, recW, recH), true));
                }
            }

            const int perRow = 4;
            RectTransform currentRow = null;
            for (int i = 0; i < entries.Count; i++)
            {
                if (i % perRow == 0)
                {
                    currentRow = UiFactory.CreateRow(gridT, "PresetRow_" + (i / perRow), 18f, 2f);
                }

                var e = entries[i];
                int pw = e.W;
                int ph = e.H;
                SimpleButton btn = UiFactory.CreateActionButton(currentRow, $"P_{pw}x{ph}", e.Label, () =>
                {
                    _settings.WidthChunks = pw;
                    _settings.HeightChunks = ph;
                    RefreshSizeUI();
                    NotifyChanged();
                }, 54f, 16f, primary: e.Primary);
                var le = btn.GetComponent<LayoutElement>();
                le.minWidth = 42f;
                le.flexibleWidth = 1f;
            }

            bool hasPresets = entries.Count > 0;
            if (_presetsHeader != null) _presetsHeader.gameObject.SetActive(hasPresets);
            if (_presetsContainer != null) _presetsContainer.SetActive(hasPresets);
            if (_scrollContent != null) LayoutRebuilder.ForceRebuildLayoutImmediate(_scrollContent);
        }

        private (int MaxW, int MaxH) GetMaxChunks()
        {
            if (_manifest == null) return (0, 0);
            return EquirectangularValidator.GetMaxAllowedChunks(
                _manifest.PrimaryWidth, _manifest.PrimaryHeight,
                _settings.CropMinU, _settings.CropMaxU, _settings.CropMinV, _settings.CropMaxV);
        }

        private double GetCurrentAspectRatio()
        {
            if (_manifest == null || _manifest.PrimaryHeight <= 0) return 2.0;
            double cw = _manifest.PrimaryWidth * (_settings.CropMaxU - _settings.CropMinU);
            double ch = _manifest.PrimaryHeight * (_settings.CropMaxV - _settings.CropMinV);
            return ch > 0.0 ? Math.Max(0.25, Math.Min(4.0, cw / ch)) : 2.0;
        }

        private void NotifyChanged()
        {
            if (!_suppressCallbacks)
                _onSettingsChanged?.Invoke();
        }

        private static string FormatChunkVal(int chunks)
            => $"{chunks} ({chunks * EquirectangularValidator.ChunkSize})";

        private static string FormatBank(RiverBankStyle style) => style switch
        {
            RiverBankStyle.None => UiFactory.SafeLoc("wo_bank_none", "None"),
            RiverBankStyle.Sand => UiFactory.SafeLoc("wo_bank_sand", "Sand"),
            _ => UiFactory.SafeLoc("wo_bank_fertile", "Fertile soil")
        };
    }
}
