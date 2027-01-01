using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using NeoModLoader.General;
using UnityEngine;
using UnityEngine.UI;
using WorldOrogenCore.Discovery;
using WorldOrogenCore.Processing;

namespace WorldOrogenToWorldBox.Mod.UI
{
    /// <summary>
    /// Live progressive 2D preview panel rendering layer-by-layer frames (relief -> rivers ->
    /// biomes/climate -> ice/snow -> rocks/minerals) with a live progress bar, percentage readout,
    /// resampled cache for near-instant slider updates, and serialized cancellation-safe worker execution.
    /// </summary>
    public sealed class PreviewPanel
    {
        private readonly RawImage _image;
        private readonly Image _progressFill;
        private readonly Text _overlayText;
        private readonly Text _percentText;

        private readonly ProgressivePreviewSession _session = new ProgressivePreviewSession();
        private readonly SemaphoreSlim _workerGate = new SemaphoreSlim(1, 1);
        private readonly object _stateLock = new object();

        private Texture2D _texture;
        private CancellationTokenSource _activeCts;
        private int _requestId;
        private bool _dirty;
        private float _debounceTimer;
        private bool _disposed;

        private string _sourcePath;
        private DetectedExportManifest _manifest;
        private ImportSettings _settings;

        private PendingFrame? _pendingFrame;
        private PendingProgress? _pendingProgress;
        private PendingError? _pendingError;

        private int _activeTargetWChunks;
        private int _activeTargetHChunks;
        private int _activeTargetWTiles;
        private int _activeTargetHTiles;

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
            ble.preferredHeight = 152f;
            ble.minHeight = 152f;
            ble.flexibleWidth = 1f;
            ble.flexibleHeight = 0f;

            var rawGo = new GameObject("PreviewImage", typeof(RectTransform), typeof(RawImage));
            rawGo.transform.SetParent(box.transform, false);
            var rRt = rawGo.GetComponent<RectTransform>();
            rRt.anchorMin = Vector2.zero;
            rRt.anchorMax = Vector2.one;
            rRt.offsetMin = new Vector2(4f, 24f);
            rRt.offsetMax = new Vector2(-4f, -4f);

            _image = rawGo.GetComponent<RawImage>();
            _image.color = new Color(0.10f, 0.13f, 0.18f, 1f);

            var statusRow = new GameObject("PreviewStatusRow", typeof(RectTransform), typeof(HorizontalLayoutGroup));
            statusRow.transform.SetParent(box.transform, false);
            var rowRt = statusRow.GetComponent<RectTransform>();
            rowRt.anchorMin = new Vector2(0f, 0f);
            rowRt.anchorMax = new Vector2(1f, 0f);
            rowRt.pivot = new Vector2(0.5f, 0f);
            rowRt.offsetMin = new Vector2(4f, 4f);
            rowRt.offsetMax = new Vector2(-4f, 22f);

            var hl = statusRow.GetComponent<HorizontalLayoutGroup>();
            hl.spacing = 4f;
            hl.childAlignment = TextAnchor.MiddleLeft;
            hl.childControlWidth = true;
            hl.childControlHeight = true;
            hl.childForceExpandWidth = false;
            hl.childForceExpandHeight = false;

            var barBg = new GameObject("PreviewProgressBg", typeof(RectTransform), typeof(Image), typeof(LayoutElement));
            barBg.transform.SetParent(statusRow.transform, false);
            var barBgImg = barBg.GetComponent<Image>();
            Sprite bgSprite = SpriteTextureLoader.getSprite("ui/special/darkInputFieldEmpty");
            if (bgSprite != null)
            {
                barBgImg.sprite = bgSprite;
                barBgImg.type = Image.Type.Sliced;
                barBgImg.color = Color.white;
            }
            else
            {
                barBgImg.color = new Color(0.05f, 0.06f, 0.09f, 0.95f);
            }
            barBgImg.raycastTarget = false;
            var barLe = barBg.GetComponent<LayoutElement>();
            barLe.minHeight = 16f;
            barLe.preferredHeight = 16f;
            barLe.flexibleWidth = 1f;
            barLe.flexibleHeight = 0f;

            var fillGo = new GameObject("Fill", typeof(RectTransform), typeof(Image));
            fillGo.transform.SetParent(barBg.transform, false);
            _progressFill = fillGo.GetComponent<Image>();
            Sprite fillSprite = SpriteTextureLoader.getSprite("ui/special/windowBar");
            if (fillSprite != null)
            {
                _progressFill.sprite = fillSprite;
                _progressFill.type = Image.Type.Sliced;
            }
            _progressFill.color = UiFactory.AccentBlue;
            _progressFill.raycastTarget = false;
            _progressFill.enabled = false;
            var fillRt = _progressFill.rectTransform;
            fillRt.anchorMin = Vector2.zero;
            fillRt.anchorMax = new Vector2(0f, 1f);
            fillRt.offsetMin = new Vector2(2f, 2f);
            fillRt.offsetMax = new Vector2(-2f, -2f);

            _overlayText = OT.CreateText(barBg.transform, "Text", 7, TextAnchor.MiddleCenter, UiFactory.TextMuted);
            _overlayText.text = UiFactory.SafeLoc("wo_no_source", "Select an export");
            _overlayText.horizontalOverflow = HorizontalWrapMode.Wrap;
            _overlayText.verticalOverflow = VerticalWrapMode.Truncate;
            var tRt = _overlayText.rectTransform;
            tRt.anchorMin = Vector2.zero;
            tRt.anchorMax = Vector2.one;
            tRt.offsetMin = new Vector2(4f, 0f);
            tRt.offsetMax = new Vector2(-4f, 0f);

            _percentText = OT.CreateText(statusRow.transform, "Percent", 7, TextAnchor.MiddleRight, UiFactory.TextPrimary);
            _percentText.text = "0%";
            _percentText.horizontalOverflow = HorizontalWrapMode.Overflow;
            _percentText.verticalOverflow = VerticalWrapMode.Truncate;
            var pctLe = _percentText.gameObject.AddComponent<LayoutElement>();
            pctLe.minWidth = 32f;
            pctLe.preferredWidth = 34f;
            pctLe.minHeight = 16f;
            pctLe.preferredHeight = 16f;
            pctLe.flexibleWidth = 0f;
            pctLe.flexibleHeight = 0f;
        }

        public void Bind(string sourcePath, DetectedExportManifest manifest, ImportSettings settings)
        {
            if (!string.Equals(_sourcePath, sourcePath, StringComparison.Ordinal))
            {
                _session.ClearCache();
            }

            _sourcePath = sourcePath;
            _manifest = manifest;
            _settings = settings;
            SetProgressUi(0f, UiFactory.SafeLoc("wo_prev_relief", "Relief..."), UiFactory.TextMuted, isDone: false);
            ScheduleRefresh(immediate: true);
        }

        public void ScheduleRefresh(bool immediate = false)
        {
            if (_disposed) return;

            Interlocked.Increment(ref _requestId);
            CancelActiveOnly();

            lock (_stateLock)
            {
                _pendingFrame = null;
                _pendingProgress = null;
                _pendingError = null;
            }

            _dirty = true;
            if (immediate)
            {
                _debounceTimer = 0f;
            }
            else if (!string.IsNullOrEmpty(_sourcePath) && _settings != null && _manifest != null)
            {
                ImportSettings probe = BuildPreviewSettings(out bool valid);
                _debounceTimer = (valid && _session.CanFastReclassify(_sourcePath, probe)) ? 0.08f : 0.25f;
            }
            else
            {
                _debounceTimer = 0.25f;
            }

            if (!string.IsNullOrEmpty(_sourcePath) && _manifest != null)
            {
                SetProgressUi(0f, UiFactory.SafeLoc("wo_prev_updating", "Updating..."), UiFactory.TextMuted, isDone: false);
            }
        }

        public void Tick(float deltaTime)
        {
            if (!_dirty || _disposed) return;
            _debounceTimer -= deltaTime;
            if (_debounceTimer <= 0f)
            {
                _dirty = false;
                TriggerRender();
            }
        }

        public void Dispose()
        {
            _disposed = true;
            Interlocked.Increment(ref _requestId);
            CancelActiveOnly();
            _session.ClearCache();

            if (_texture != null)
            {
                UnityEngine.Object.Destroy(_texture);
                _texture = null;
            }
        }

        public void CancelPending()
        {
            _dirty = false;
            Interlocked.Increment(ref _requestId);
            CancelActiveOnly();
            lock (_stateLock)
            {
                _pendingFrame = null;
                _pendingProgress = null;
                _pendingError = null;
            }
        }

        private void CancelActiveOnly()
        {
            var cts = Interlocked.Exchange(ref _activeCts, null);
            if (cts == null) return;
            try
            {
                // Cancel only; worker owns Dispose() in finally so no ObjectDisposedException race occurs.
                cts.Cancel();
            }
            catch
            {
            }
        }

        private ImportSettings BuildPreviewSettings(out bool valid)
        {
            var (maxW, maxH) = EquirectangularValidator.GetMaxAllowedChunks(
                _manifest.PrimaryWidth, _manifest.PrimaryHeight,
                _settings.CropMinU, _settings.CropMaxU, _settings.CropMinV, _settings.CropMaxV);

            if (maxW < 1 || maxH < 1)
            {
                valid = false;
                return null;
            }

            valid = true;
            // Aspect-preserving preview cap up to 6x3 chunks (384x192) for sharper live feedback.
            double scale = Math.Min(1.0, Math.Min(6.0 / Math.Max(1, _settings.WidthChunks), 3.0 / Math.Max(1, _settings.HeightChunks)));
            int prevW = Math.Max(1, Math.Min(Math.Min(6, maxW), (int)Math.Round(_settings.WidthChunks * scale)));
            int prevH = Math.Max(1, Math.Min(Math.Min(3, maxH), (int)Math.Round(_settings.HeightChunks * scale)));

            return new ImportSettings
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
                DeepOceanMaxKm = _settings.DeepOceanMaxKm,
                CloseOceanMaxKm = _settings.CloseOceanMaxKm,
                BeachMaxKm = _settings.BeachMaxKm,
                BeachWidthTiles = _settings.BeachWidthTiles,
                SoilLowMaxKm = _settings.SoilLowMaxKm,
                SoilHighMaxKm = _settings.SoilHighMaxKm,
                HillsMaxKm = _settings.HillsMaxKm,
                MountainsMaxKm = _settings.MountainsMaxKm,
                SnowLineKm = _settings.SnowLineKm,
                EnableSummit = _settings.EnableSummit,
                RiverDetail = 0f,
                MaxRiverWidthTiles = _settings.MaxRiverWidthTiles,
                RiverBankStyle = _settings.RiverBankStyle,
                EnableThematicBiomes = _settings.EnableThematicBiomes,
                EnableSeaIce = _settings.EnableSeaIce,
                PolarPermafrostSnowThreshold = _settings.PolarPermafrostSnowThreshold,
                MineralDensity = 0f,
                SpawnVolcanicFeatures = false,
                FloraDensity = 0f,
                SpawnWildlife = false,
                Seed = _settings.Seed
            };
        }

        private void TriggerRender()
        {
            if (string.IsNullOrEmpty(_sourcePath) || _manifest == null || _settings == null)
            {
                SetProgressUi(0f, UiFactory.SafeLoc("wo_no_source", "Select an export"), UiFactory.TextMuted, isDone: false);
                return;
            }

            ImportSettings previewSettings = BuildPreviewSettings(out bool valid);
            if (!valid)
            {
                SetProgressUi(0f, UiFactory.SafeLoc("wo_err_invalid_size", "Region too small (<= 64 px)."), UiFactory.TextError, isDone: false);
                return;
            }

            int myId = Interlocked.Increment(ref _requestId);
            CancelActiveOnly();

            var cts = new CancellationTokenSource();
            _activeCts = cts;
            CancellationToken ct = cts.Token;

            string path = _sourcePath;
            int targetWChunks = _settings.WidthChunks;
            int targetHChunks = _settings.HeightChunks;
            int targetWTiles = _settings.WidthTiles;
            int targetHTiles = _settings.HeightTiles;

            _activeTargetWChunks = targetWChunks;
            _activeTargetHChunks = targetHChunks;
            _activeTargetWTiles = targetWTiles;
            _activeTargetHTiles = targetHTiles;

            SetProgressUi(0.01f, UiFactory.SafeLoc("wo_status_previewing", "Rendering preview..."), UiFactory.TextMuted, isDone: false);

            Task.Run(() =>
            {
                bool acquired = false;
                try
                {
                    _workerGate.Wait(ct);
                    acquired = true;

                    if (myId != Volatile.Read(ref _requestId) || ct.IsCancellationRequested)
                        return;

                    _session.BuildProgressive(path, previewSettings, update =>
                    {
                        if (myId != Volatile.Read(ref _requestId) || ct.IsCancellationRequested)
                            return;

                        byte[] flipped = null;
                        if (update.RgbaTopDown != null)
                        {
                            flipped = FlipRowsVertical(update.RgbaTopDown, update.WidthTiles, update.HeightTiles);
                        }

                        lock (_stateLock)
                        {
                            if (myId != Volatile.Read(ref _requestId)) return;

                            _pendingProgress = new PendingProgress(myId, update.Progress01, update.StageKey, update.StageFallback, update.IsFinal);
                            if (flipped != null)
                            {
                                _pendingFrame = new PendingFrame(
                                    myId,
                                    update.WidthTiles,
                                    update.HeightTiles,
                                    flipped,
                                    update.RiverTiles,
                                    update.LakeTiles,
                                    update.Progress01,
                                    update.StageKey,
                                    update.StageFallback,
                                    update.IsFinal,
                                    targetWChunks,
                                    targetHChunks,
                                    targetWTiles,
                                    targetHTiles);
                            }
                        }
                    }, ct);
                }
                catch (OperationCanceledException)
                {
                    // Expected when user changes settings rapidly.
                }
                catch (Exception ex)
                {
                    lock (_stateLock)
                    {
                        if (myId == Volatile.Read(ref _requestId))
                        {
                            _pendingError = new PendingError(myId, ex.GetBaseException().Message ?? "Preview error");
                        }
                    }
                }
                finally
                {
                    if (acquired)
                    {
                        _workerGate.Release();
                    }
                    Interlocked.CompareExchange(ref _activeCts, null, cts);
                    cts.Dispose();
                }
            });
        }

        public void ApplyPendingTexture()
        {
            int currentId = Volatile.Read(ref _requestId);
            PendingFrame? frame = null;
            PendingProgress? progress = null;
            PendingError? error = null;

            lock (_stateLock)
            {
                if (_pendingFrame.HasValue)
                {
                    frame = _pendingFrame;
                    _pendingFrame = null;
                }
                if (_pendingProgress.HasValue)
                {
                    progress = _pendingProgress;
                    _pendingProgress = null;
                }
                if (_pendingError.HasValue)
                {
                    error = _pendingError;
                    _pendingError = null;
                }
            }

            if (error.HasValue && error.Value.RequestId == currentId)
            {
                SetProgressUi(0f, error.Value.Message, UiFactory.TextError, isDone: false);
                return;
            }

            if (frame.HasValue && frame.Value.RequestId == currentId)
            {
                var f = frame.Value;
                if (_texture == null || _texture.width != f.W || _texture.height != f.H)
                {
                    if (_texture != null) UnityEngine.Object.Destroy(_texture);
                    _texture = new Texture2D(f.W, f.H, TextureFormat.RGBA32, false);
                    _texture.filterMode = FilterMode.Point;
                    _texture.wrapMode = TextureWrapMode.Clamp;
                    _image.texture = _texture;
                    _image.color = Color.white;
                }

                _texture.LoadRawTextureData(f.RgbaBottomUp);
                _texture.Apply(updateMipmaps: false, makeNoLongerReadable: false);

                if (f.IsFinal)
                {
                    string summary = $"{f.TargetWChunks}x{f.TargetHChunks} ch ({f.TargetWTiles}x{f.TargetHTiles})";
                    SetProgressUi(1f, summary, UiFactory.TextPrimary, isDone: true);
                    return;
                }
            }

            if (progress.HasValue && progress.Value.RequestId == currentId)
            {
                var p = progress.Value;
                if (p.IsFinal)
                {
                    string summary = $"{_activeTargetWChunks}x{_activeTargetHChunks} ch ({_activeTargetWTiles}x{_activeTargetHTiles})";
                    SetProgressUi(1f, summary, UiFactory.TextPrimary, isDone: true);
                }
                else
                {
                    string label = UiFactory.SafeLoc(p.StageKey, p.StageFallback);
                    SetProgressUi(p.Progress01, label, UiFactory.TextMuted, isDone: false);
                }
            }
        }

        private void SetProgressUi(float fraction, string message, Color textColor, bool isDone)
        {
            float clamped = Mathf.Clamp01(fraction);
            if (_progressFill != null)
            {
                _progressFill.enabled = clamped > 0.001f;
                _progressFill.color = isDone ? UiFactory.TextSuccess : UiFactory.AccentBlue;
                RectTransform rt = _progressFill.rectTransform;
                rt.anchorMax = new Vector2(clamped, 1f);
            }
            if (_overlayText != null)
            {
                _overlayText.color = textColor;
                _overlayText.text = message ?? string.Empty;
            }
            if (_percentText != null)
            {
                _percentText.text = $"{Mathf.RoundToInt(clamped * 100f)}%";
            }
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

        private readonly struct PendingProgress
        {
            public readonly int RequestId;
            public readonly float Progress01;
            public readonly string StageKey;
            public readonly string StageFallback;
            public readonly bool IsFinal;

            public PendingProgress(int requestId, float progress01, string stageKey, string stageFallback, bool isFinal)
            {
                RequestId = requestId;
                Progress01 = progress01;
                StageKey = stageKey;
                StageFallback = stageFallback;
                IsFinal = isFinal;
            }
        }

        private readonly struct PendingFrame
        {
            public readonly int RequestId;
            public readonly int W;
            public readonly int H;
            public readonly byte[] RgbaBottomUp;
            public readonly int Rivers;
            public readonly int Lakes;
            public readonly float Progress01;
            public readonly string StageKey;
            public readonly string StageFallback;
            public readonly bool IsFinal;
            public readonly int TargetWChunks;
            public readonly int TargetHChunks;
            public readonly int TargetWTiles;
            public readonly int TargetHTiles;

            public PendingFrame(
                int requestId,
                int w,
                int h,
                byte[] rgbaBottomUp,
                int rivers,
                int lakes,
                float progress01,
                string stageKey,
                string stageFallback,
                bool isFinal,
                int targetWChunks,
                int targetHChunks,
                int targetWTiles,
                int targetHTiles)
            {
                RequestId = requestId;
                W = w;
                H = h;
                RgbaBottomUp = rgbaBottomUp;
                Rivers = rivers;
                Lakes = lakes;
                Progress01 = progress01;
                StageKey = stageKey;
                StageFallback = stageFallback;
                IsFinal = isFinal;
                TargetWChunks = targetWChunks;
                TargetHChunks = targetHChunks;
                TargetWTiles = targetWTiles;
                TargetHTiles = targetHTiles;
            }
        }

        private readonly struct PendingError
        {
            public readonly int RequestId;
            public readonly string Message;

            public PendingError(int requestId, string message)
            {
                RequestId = requestId;
                Message = message;
            }
        }
    }
}
