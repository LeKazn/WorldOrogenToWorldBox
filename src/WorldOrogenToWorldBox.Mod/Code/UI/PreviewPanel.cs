using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using NeoModLoader.General;
using UnityEngine;
using UnityEngine.UI;
using WorldOrogenCore.Discovery;
using WorldOrogenCore.Output;
using WorldOrogenCore.Processing;

namespace WorldOrogenToWorldBox.Mod.UI
{
    /// <summary>
    /// Live 2D preview panel rendering WorldOrogenCore blueprints asynchronously on a background thread
    /// into a reusable bottom-up RGBA32 Texture2D (properly flipped from PNG top-down ordering).
    /// </summary>
    public sealed class PreviewPanel
    {
        private readonly RawImage _image;
        private readonly Text _overlayText;

        private Texture2D _texture;
        private CancellationTokenSource _cts;
        private int _requestId;
        private bool _dirty;
        private float _debounceTimer;

        private string _sourcePath;
        private DetectedExportManifest _manifest;
        private ImportSettings _settings;

        public PreviewPanel(Transform parent)
        {
            var box = UiFactory.CreatePanel(
                parent,
                "PreviewPanel",
                Color.white,
                vertical: false,
                spacing: 0f,
                padding: 0,
                spritePath: "ui/special/windowInnerSliced");
            var ble = box.AddComponent<LayoutElement>();
            ble.preferredHeight = 144f;
            ble.minHeight = 144f;
            ble.flexibleWidth = 1f;
            ble.flexibleHeight = 0f;

            var rawGo = new GameObject("PreviewImage", typeof(RectTransform), typeof(RawImage));
            rawGo.transform.SetParent(box.transform, false);
            var rRt = rawGo.GetComponent<RectTransform>();
            rRt.anchorMin = Vector2.zero;
            rRt.anchorMax = Vector2.one;
            rRt.offsetMin = new Vector2(4f, 22f);
            rRt.offsetMax = new Vector2(-4f, -4f);

            _image = rawGo.GetComponent<RawImage>();
            _image.color = new Color(0.10f, 0.13f, 0.18f, 1f);

            var ovGo = new GameObject("PreviewOverlay", typeof(RectTransform), typeof(Image));
            ovGo.transform.SetParent(box.transform, false);
            var ovImg = ovGo.GetComponent<Image>();
            ovImg.color = new Color(0.04f, 0.05f, 0.08f, 0.85f);
            ovImg.raycastTarget = false;
            var ovRt = ovGo.GetComponent<RectTransform>();
            ovRt.anchorMin = new Vector2(0f, 0f);
            ovRt.anchorMax = new Vector2(1f, 0f);
            ovRt.pivot = new Vector2(0.5f, 0f);
            ovRt.offsetMin = new Vector2(4f, 4f);
            ovRt.offsetMax = new Vector2(-4f, 20f);

            _overlayText = OT.CreateText(ovGo.transform, "Text", 7, TextAnchor.MiddleCenter, UiFactory.TextMuted);
            _overlayText.text = UiFactory.SafeLoc("wo_no_source", "Select an export");
            _overlayText.horizontalOverflow = HorizontalWrapMode.Wrap;
            _overlayText.verticalOverflow = VerticalWrapMode.Truncate;
            var tRt = _overlayText.rectTransform;
            tRt.anchorMin = Vector2.zero;
            tRt.anchorMax = Vector2.one;
            tRt.offsetMin = new Vector2(4f, 0f);
            tRt.offsetMax = new Vector2(-4f, 0f);
        }

        public void Bind(string sourcePath, DetectedExportManifest manifest, ImportSettings settings)
        {
            _sourcePath = sourcePath;
            _manifest = manifest;
            _settings = settings;
            ScheduleRefresh(immediate: true);
        }

        public void ScheduleRefresh(bool immediate = false)
        {
            _dirty = true;
            _debounceTimer = immediate ? 0f : 0.25f;
        }

        public void Tick(float deltaTime)
        {
            if (!_dirty) return;
            _debounceTimer -= deltaTime;
            if (_debounceTimer <= 0f)
            {
                _dirty = false;
                TriggerRender();
            }
        }

        public void Dispose()
        {
            CancelPending();
            if (_texture != null)
            {
                UnityEngine.Object.Destroy(_texture);
                _texture = null;
            }
        }

        private void CancelPending()
        {
            try
            {
                _cts?.Cancel();
                _cts?.Dispose();
            }
            catch
            {
            }
            _cts = null;
        }

        private void TriggerRender()
        {
            if (string.IsNullOrEmpty(_sourcePath) || _manifest == null || _settings == null)
            {
                _overlayText.text = UiFactory.SafeLoc("wo_no_source", "Select an export");
                return;
            }

            var (maxW, maxH) = EquirectangularValidator.GetMaxAllowedChunks(
                _manifest.PrimaryWidth, _manifest.PrimaryHeight,
                _settings.CropMinU, _settings.CropMaxU, _settings.CropMinV, _settings.CropMaxV);

            if (maxW < 1 || maxH < 1)
            {
                _overlayText.text = UiFactory.SafeLoc("wo_err_invalid_size", "Region too small (<= 64 px).");
                return;
            }

            // Cap preview resolution to at most 4x2 chunks (256x128) for fast live feedback.
            int prevW = Math.Max(1, Math.Min(4, Math.Min(maxW, _settings.WidthChunks)));
            int prevH = Math.Max(1, Math.Min(2, Math.Min(maxH, _settings.HeightChunks)));

            ImportSettings previewSettings = new ImportSettings
            {
                WidthChunks = prevW,
                HeightChunks = prevH,
                CenterLongitudeDeg = _settings.CenterLongitudeDeg,
                CropMinU = _settings.CropMinU,
                CropMaxU = _settings.CropMaxU,
                CropMinV = _settings.CropMinV,
                CropMaxV = _settings.CropMaxV,
                Season = _settings.Season,
                DisabledEntryPaths = _settings.DisabledEntryPaths != null
                    ? new HashSet<string>(_settings.DisabledEntryPaths, StringComparer.OrdinalIgnoreCase)
                    : null,
                SeaLevelOffsetKm = _settings.SeaLevelOffsetKm,
                BeachWidthTiles = _settings.BeachWidthTiles,
                HillsMaxKm = _settings.HillsMaxKm,
                MountainsMaxKm = _settings.MountainsMaxKm,
                SnowLineKm = _settings.SnowLineKm,
                EnableSummit = _settings.EnableSummit,
                RiverDetail = _settings.RiverDetail,
                MaxRiverWidthTiles = _settings.MaxRiverWidthTiles,
                RiverBankStyle = _settings.RiverBankStyle,
                EnableThematicBiomes = _settings.EnableThematicBiomes,
                EnableSeaIce = _settings.EnableSeaIce,
                MineralDensity = _settings.MineralDensity,
                FloraDensity = 0f,
                SpawnWildlife = false,
                Seed = _settings.Seed
            };

            CancelPending();
            _cts = new CancellationTokenSource();
            CancellationToken ct = _cts.Token;
            int myId = ++_requestId;
            string path = _sourcePath;
            _overlayText.text = UiFactory.SafeLoc("wo_status_previewing", "Rendering preview...");

            Task.Run(() =>
            {
                var bp = WorldOrogenImporter.BuildBlueprint(path, previewSettings, null, ct);
                byte[] topDownRgba = PreviewRenderer.RenderRgba8(bp, showMinerals: true);
                byte[] flipped = FlipRowsVertical(topDownRgba, bp.WidthTiles, bp.HeightTiles);
                return (bp.WidthTiles, bp.HeightTiles, flipped, bp.Stats.RiverTiles, bp.Stats.LakeTiles);
            }, ct).ContinueWith(t =>
            {
                // Marshal texture updates onto Unity main thread via queue consumed by Tick / Sync.
                lock (_completedLock)
                {
                    if (myId != _requestId) return;
                    if (t.IsCanceled) return;
                    if (t.IsFaulted)
                    {
                        _pendingError = t.Exception?.GetBaseException().Message ?? "Preview error";
                        return;
                    }
                    _pendingResult = t.Result;
                }
            });
        }

        private readonly object _completedLock = new object();
        private (int W, int H, byte[] Rgba, int Rivers, int Lakes)? _pendingResult;
        private string _pendingError;

        public void ApplyPendingTexture()
        {
            (int W, int H, byte[] Rgba, int Rivers, int Lakes)? ready = null;
            string err = null;
            lock (_completedLock)
            {
                if (_pendingResult.HasValue)
                {
                    ready = _pendingResult;
                    _pendingResult = null;
                }
                if (_pendingError != null)
                {
                    err = _pendingError;
                    _pendingError = null;
                }
            }

            if (err != null)
            {
                _overlayText.color = UiFactory.TextError;
                _overlayText.text = err;
                return;
            }

            if (!ready.HasValue) return;
            var res = ready.Value;

            if (_texture == null || _texture.width != res.W || _texture.height != res.H)
            {
                if (_texture != null) UnityEngine.Object.Destroy(_texture);
                _texture = new Texture2D(res.W, res.H, TextureFormat.RGBA32, false);
                _texture.filterMode = FilterMode.Point;
                _texture.wrapMode = TextureWrapMode.Clamp;
                _image.texture = _texture;
                _image.color = Color.white;
            }

            _texture.LoadRawTextureData(res.Rgba);
            _texture.Apply(updateMipmaps: false, makeNoLongerReadable: false);
            _overlayText.color = UiFactory.TextPrimary;
            _overlayText.text = $"{_settings.WidthChunks}x{_settings.HeightChunks} ch ({_settings.WidthTiles}x{_settings.HeightTiles}) | R:{res.Rivers} L:{res.Lakes}";
        }

        private static byte[] FlipRowsVertical(byte[] srcRgba, int w, int h)
        {
            int stride = w * 4;
            byte[] dst = new byte[srcRgba.Length];
            for (int y = 0; y < h; y++)
            {
                int srcOff = y * stride;
                int dstOff = (h - 1 - y) * stride;
                Buffer.BlockCopy(srcRgba, srcOff, dst, dstOff, stride);
            }
            return dst;
        }
    }
}
