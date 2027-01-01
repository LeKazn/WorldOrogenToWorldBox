using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using NeoModLoader.api;
using NeoModLoader.General;
using NeoModLoader.General.UI.Prefabs;
using UnityEngine;
using UnityEngine.UI;
using WorldOrogenCore.Discovery;
using WorldOrogenCore.Processing;
using WorldOrogenToWorldBox.Mod.WorldBoxIntegration;

namespace WorldOrogenToWorldBox.Mod.UI
{
    /// <summary>
    /// Wide NeoModLoader window providing source selection (native Windows dialogs, manual path,
    /// Imports/ folder, recent list), live 2D preview, detected layers list, 4 settings tabs,
    /// progress bar, Cancel, and Generate World button.
    /// Switches to a clean-screen generating overlay with the 10-frame pixel-art orogeny animation,
    /// localized "Generating World..." / "Generando Mundo..." title, and inline cancel confirmation.
    /// </summary>
    public sealed class ImporterWindow : AbstractWideWindow<ImporterWindow>
    {
        public const string WindowIdConst = "world_orogen_importer";
        private const string LoadingSheetResourceName = "WorldOrogenToWorldBox.Mod.Assets.orogeny_loading.png";
        private const int AnimFrameCount = 10;
        private const float AnimFrameDuration = 0.22f;

        private RectTransform _rootRt;
        private GameObject _toolbarGo;
        private GameObject _bodyRowGo;
        private GameObject _bottomBarGo;

        private GameObject _generatingPanelGo;
        private RawImage _animImage;
        private Texture2D _loadingSheetTex;
        private Image _genProgressFill;
        private Text _genStageText;
        private Text _genPercentText;
        private SimpleButton _genCancelBtn;
        private GameObject _cancelConfirmRowGo;
        private bool _isGeneratingMode;
        private float _animTimer;
        private int _animFrame;

        private TextInput _pathInput;
        private PreviewPanel _previewPanel;
        private LayerListPanel _layerListPanel;
        private SettingsTabsPanel _settingsPanel;

        private Text _statusText;
        private Image _progressFill;
        private SimpleButton _generateBtn;
        private SimpleButton _cancelBtn;

        private RecentPathsStore _recentStore;
        private DetectedExportManifest _manifest;
        private ImportSettings _settings = new ImportSettings();
        private string _currentPath;
        private int _quickCycleIndex;

        private float _lastProgressShown = -1f;
        private string _lastStatusShown = string.Empty;

        protected override void Init()
        {
            _recentStore = new RecentPathsStore(ModBootstrap.ModFolderPath);

            // Hide default inner scroll view so our fixed two-column layout owns the full window interior.
            Transform defaultScroll = BackgroundTransform.Find("Scroll View");
            if (defaultScroll != null)
                defaultScroll.gameObject.SetActive(false);

            // Disable WorldBox's stock scroll fade gradient so it never overlaps the bottom bar.
            Transform gradient = BackgroundTransform.Find("Scrollgradient");
            if (gradient != null)
            {
                foreach (Graphic graphic in gradient.GetComponentsInChildren<Graphic>(true))
                    graphic.enabled = false;
            }

            GameObject root = UiFactory.CreatePanel(BackgroundTransform, "ImporterRoot", Color.clear, true, 5f, 6);
            _rootRt = root.GetComponent<RectTransform>();
            _rootRt.anchorMin = Vector2.zero;
            _rootRt.anchorMax = Vector2.one;
            _rootRt.offsetMin = new Vector2(12f, 12f);
            _rootRt.offsetMax = new Vector2(-12f, -16f);

            // 1. Source selector toolbar
            RectTransform toolbar = UiFactory.CreateRow(root.transform, "SourceToolbar", 22f, 4f);
            _toolbarGo = toolbar.gameObject;
            UiFactory.CreateActionButton(toolbar, "PickFolder", UiFactory.SafeLoc("wo_btn_folder", "Folder"), OnPickFolder, 56f, 20f);
            UiFactory.CreateActionButton(toolbar, "PickZip", UiFactory.SafeLoc("wo_btn_zip", "ZIP / PNG"), OnPickFile, 60f, 20f);
            UiFactory.CreateActionButton(toolbar, "QuickImports", UiFactory.SafeLoc("wo_btn_imports", "Imports/"), OnCycleImportsFolder, 56f, 20f);
            UiFactory.CreateActionButton(toolbar, "RecentBtn", UiFactory.SafeLoc("wo_btn_recent", "Recent"), OnCycleRecent, 58f, 20f);
            _pathInput = UiFactory.CreateInputBox(
                toolbar,
                "PathInput",
                string.Empty,
                p => LoadSource(p),
                220f,
                20f,
                UiFactory.SafeLoc("wo_path_placeholder", "Path to folder, .zip, or .png..."));
            UiFactory.CreateActionButton(toolbar, "LoadBtn", UiFactory.SafeLoc("wo_btn_load", "Load"), () => LoadSource(_pathInput.input.text), 54f, 20f, primary: true);

            // 2. Main two-column body
            RectTransform bodyRow = UiFactory.CreateRow(root.transform, "BodyColumns", 248f, 6f);
            _bodyRowGo = bodyRow.gameObject;
            var bodyLe = bodyRow.GetComponent<LayoutElement>();
            bodyLe.minHeight = 180f;
            bodyLe.preferredHeight = 250f;
            bodyLe.flexibleHeight = 1f;
            bodyLe.flexibleWidth = 1f;
            var bodyHl = bodyRow.GetComponent<HorizontalLayoutGroup>();
            bodyHl.childControlWidth = true;
            bodyHl.childControlHeight = true;
            bodyHl.childForceExpandWidth = false;
            bodyHl.childForceExpandHeight = true;

            GameObject leftCol = UiFactory.CreatePanel(bodyRow, "LeftColumn", Color.clear, true, 5f, 0);
            var leftLe = leftCol.AddComponent<LayoutElement>();
            leftLe.minWidth = 256f;
            leftLe.preferredWidth = 256f;
            leftLe.flexibleWidth = 0f;
            leftLe.flexibleHeight = 1f;

            _previewPanel = new PreviewPanel(leftCol.transform);
            _layerListPanel = new LayerListPanel(leftCol.transform, OnPreviewSettingsChanged);

            GameObject rightCol = UiFactory.CreatePanel(bodyRow, "RightColumn", Color.clear, true, 0f, 0);
            var rightLe = rightCol.AddComponent<LayoutElement>();
            rightLe.minWidth = 300f;
            rightLe.flexibleWidth = 1f;
            rightLe.flexibleHeight = 1f;

            _settingsPanel = new SettingsTabsPanel(rightCol.transform, _settings, OnPreviewSettingsChanged);

            // 3. Bottom progress & action bar
            RectTransform bottomRow = UiFactory.CreateRow(root.transform, "BottomBar", 22f, 4f);
            _bottomBarGo = bottomRow.gameObject;

            GameObject barBg = new GameObject("ProgressBarBg", typeof(RectTransform), typeof(Image), typeof(LayoutElement));
            barBg.transform.SetParent(bottomRow, false);
            var barBgImg = barBg.GetComponent<Image>();
            Sprite barBgSprite = SpriteTextureLoader.getSprite("ui/special/darkInputFieldEmpty");
            if (barBgSprite != null)
            {
                barBgImg.sprite = barBgSprite;
                barBgImg.type = Image.Type.Sliced;
                barBgImg.color = Color.white;
            }
            else
            {
                barBgImg.color = new Color(0.05f, 0.06f, 0.09f, 0.95f);
            }
            var barLe = barBg.GetComponent<LayoutElement>();
            barLe.minWidth = 180f;
            barLe.minHeight = 20f;
            barLe.preferredHeight = 20f;
            barLe.flexibleWidth = 1f;
            barLe.flexibleHeight = 0f;

            GameObject fillGo = new GameObject("Fill", typeof(RectTransform), typeof(Image));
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
            RectTransform fillRt = fillGo.GetComponent<RectTransform>();
            fillRt.anchorMin = Vector2.zero;
            fillRt.anchorMax = new Vector2(0f, 1f);
            fillRt.offsetMin = new Vector2(2f, 2f);
            fillRt.offsetMax = new Vector2(-2f, -2f);

            _statusText = OT.CreateText(barBg.transform, "StatusText", 7, TextAnchor.MiddleCenter, UiFactory.TextPrimary);
            _statusText.text = UiFactory.SafeLoc("wo_status_ready", "Ready.");
            _statusText.horizontalOverflow = HorizontalWrapMode.Wrap;
            _statusText.verticalOverflow = VerticalWrapMode.Truncate;
            RectTransform stRt = _statusText.rectTransform;
            stRt.anchorMin = Vector2.zero;
            stRt.anchorMax = Vector2.one;
            stRt.offsetMin = new Vector2(6f, 0f);
            stRt.offsetMax = new Vector2(-6f, 0f);

            UiFactory.CreateActionButton(bottomRow, "PreviewBtn", UiFactory.SafeLoc("wo_btn_preview", "Preview"), () => _previewPanel?.ScheduleRefresh(true), 64f, 20f);
            _cancelBtn = UiFactory.CreateActionButton(bottomRow, "CancelBtn", UiFactory.SafeLoc("wo_btn_cancel", "Cancel"), OnCancelClicked, 60f, 20f);
            _generateBtn = UiFactory.CreateActionButton(bottomRow, "GenerateBtn", UiFactory.SafeLoc("wo_btn_generate", "Generate World"), OnGenerateClicked, 92f, 20f, primary: true);

            // 4. Clean-screen generating overlay (hidden until generation begins)
            BuildGeneratingPanel(root.transform);

            SetBusyUi(false);
            SetGeneratingMode(WorldBoxWorldBuilder.Instance != null && WorldBoxWorldBuilder.Instance.IsBusy);
            LayoutRebuilder.ForceRebuildLayoutImmediate(_rootRt);
        }

        private void BuildGeneratingPanel(Transform root)
        {
            _generatingPanelGo = new GameObject("GeneratingOverlay", typeof(RectTransform), typeof(VerticalLayoutGroup), typeof(LayoutElement));
            _generatingPanelGo.transform.SetParent(root, false);

            var genLe = _generatingPanelGo.GetComponent<LayoutElement>();
            genLe.flexibleWidth = 1f;
            genLe.flexibleHeight = 1f;

            var vl = _generatingPanelGo.GetComponent<VerticalLayoutGroup>();
            vl.childAlignment = TextAnchor.MiddleCenter;
            vl.childControlWidth = true;
            vl.childControlHeight = true;
            vl.childForceExpandWidth = false;
            vl.childForceExpandHeight = false;
            vl.spacing = 8f;
            vl.padding = new RectOffset(16, 16, 16, 16);

            // Centered 10-frame pixel-art orogeny animation (104:108 aspect ratio)
            var animGo = new GameObject("OrogenyAnim", typeof(RectTransform), typeof(RawImage), typeof(LayoutElement));
            animGo.transform.SetParent(_generatingPanelGo.transform, false);
            _animImage = animGo.GetComponent<RawImage>();
            _animImage.raycastTarget = false;
            _loadingSheetTex = LoadLoadingSpritesheet();
            if (_loadingSheetTex != null)
            {
                _animImage.texture = _loadingSheetTex;
                _animImage.color = Color.white;
                _animImage.uvRect = new Rect(0f, 0f, 1f / AnimFrameCount, 1f);
            }
            else
            {
                _animImage.color = Color.clear;
            }
            var animLe = animGo.GetComponent<LayoutElement>();
            animLe.minWidth = 125f;
            animLe.preferredWidth = 125f;
            animLe.minHeight = 130f;
            animLe.preferredHeight = 130f;
            animLe.flexibleWidth = 0f;
            animLe.flexibleHeight = 0f;

            // Main title directly below animation: "Generando Mundo..." / "Generating World..."
            Text titleLbl = OT.CreateText(_generatingPanelGo.transform, "GenTitle", 11, TextAnchor.MiddleCenter, UiFactory.TextPrimary);
            titleLbl.text = UiFactory.SafeLoc("wo_gen_title", "Generating World...");
            titleLbl.horizontalOverflow = HorizontalWrapMode.Overflow;
            titleLbl.verticalOverflow = VerticalWrapMode.Truncate;
            titleLbl.raycastTarget = false;
            var titleLe = titleLbl.gameObject.AddComponent<LayoutElement>();
            titleLe.minWidth = 240f;
            titleLe.preferredWidth = 280f;
            titleLe.minHeight = 20f;
            titleLe.preferredHeight = 22f;
            titleLe.flexibleWidth = 0f;
            titleLe.flexibleHeight = 0f;

            // Compact centered progress row with bar + percentage readout
            var progRowGo = new GameObject("GenProgressRow", typeof(RectTransform), typeof(HorizontalLayoutGroup), typeof(LayoutElement));
            progRowGo.transform.SetParent(_generatingPanelGo.transform, false);
            var progRowLe = progRowGo.GetComponent<LayoutElement>();
            progRowLe.minWidth = 260f;
            progRowLe.preferredWidth = 280f;
            progRowLe.minHeight = 18f;
            progRowLe.preferredHeight = 18f;
            progRowLe.flexibleWidth = 0f;
            progRowLe.flexibleHeight = 0f;

            var progHl = progRowGo.GetComponent<HorizontalLayoutGroup>();
            progHl.spacing = 4f;
            progHl.childAlignment = TextAnchor.MiddleCenter;
            progHl.childControlWidth = true;
            progHl.childControlHeight = true;
            progHl.childForceExpandWidth = false;
            progHl.childForceExpandHeight = false;

            var barBgGo = new GameObject("GenBarBg", typeof(RectTransform), typeof(Image), typeof(LayoutElement));
            barBgGo.transform.SetParent(progRowGo.transform, false);
            var barBgImg = barBgGo.GetComponent<Image>();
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
            var barLe = barBgGo.GetComponent<LayoutElement>();
            barLe.minWidth = 200f;
            barLe.minHeight = 18f;
            barLe.preferredHeight = 18f;
            barLe.flexibleWidth = 1f;
            barLe.flexibleHeight = 0f;

            var fillGo = new GameObject("Fill", typeof(RectTransform), typeof(Image));
            fillGo.transform.SetParent(barBgGo.transform, false);
            _genProgressFill = fillGo.GetComponent<Image>();
            Sprite fillSprite = SpriteTextureLoader.getSprite("ui/special/windowBar");
            if (fillSprite != null)
            {
                _genProgressFill.sprite = fillSprite;
                _genProgressFill.type = Image.Type.Sliced;
            }
            _genProgressFill.color = UiFactory.AccentBlue;
            _genProgressFill.raycastTarget = false;
            _genProgressFill.enabled = false;
            var fillRt = _genProgressFill.rectTransform;
            fillRt.anchorMin = Vector2.zero;
            fillRt.anchorMax = new Vector2(0f, 1f);
            fillRt.offsetMin = new Vector2(2f, 2f);
            fillRt.offsetMax = new Vector2(-2f, -2f);

            _genStageText = OT.CreateText(barBgGo.transform, "GenStage", 7, TextAnchor.MiddleCenter, UiFactory.TextPrimary);
            _genStageText.text = UiFactory.SafeLoc("wo_status_generating", "Building blueprint...");
            _genStageText.horizontalOverflow = HorizontalWrapMode.Wrap;
            _genStageText.verticalOverflow = VerticalWrapMode.Truncate;
            _genStageText.raycastTarget = false;
            var stageRt = _genStageText.rectTransform;
            stageRt.anchorMin = Vector2.zero;
            stageRt.anchorMax = Vector2.one;
            stageRt.offsetMin = new Vector2(4f, 0f);
            stageRt.offsetMax = new Vector2(-4f, 0f);

            _genPercentText = OT.CreateText(progRowGo.transform, "GenPercent", 7, TextAnchor.MiddleRight, UiFactory.TextPrimary);
            _genPercentText.text = "0%";
            _genPercentText.horizontalOverflow = HorizontalWrapMode.Overflow;
            _genPercentText.verticalOverflow = VerticalWrapMode.Truncate;
            _genPercentText.raycastTarget = false;
            var pctLe = _genPercentText.gameObject.AddComponent<LayoutElement>();
            pctLe.minWidth = 34f;
            pctLe.preferredWidth = 36f;
            pctLe.minHeight = 18f;
            pctLe.preferredHeight = 18f;
            pctLe.flexibleWidth = 0f;
            pctLe.flexibleHeight = 0f;

            // Cancel button (reveals inline confirmation row when clicked)
            _genCancelBtn = UiFactory.CreateActionButton(
                _generatingPanelGo.transform,
                "GenCancelBtn",
                UiFactory.SafeLoc("wo_btn_cancel", "Cancel"),
                () => SetCancelConfirmVisible(true),
                82f,
                20f);

            // Inline cancel confirmation prompt
            _cancelConfirmRowGo = new GameObject("CancelConfirmRow", typeof(RectTransform), typeof(HorizontalLayoutGroup), typeof(LayoutElement));
            _cancelConfirmRowGo.transform.SetParent(_generatingPanelGo.transform, false);
            var confirmLe = _cancelConfirmRowGo.GetComponent<LayoutElement>();
            confirmLe.minHeight = 22f;
            confirmLe.preferredHeight = 22f;
            confirmLe.flexibleWidth = 0f;
            confirmLe.flexibleHeight = 0f;

            var confirmHl = _cancelConfirmRowGo.GetComponent<HorizontalLayoutGroup>();
            confirmHl.spacing = 6f;
            confirmHl.childAlignment = TextAnchor.MiddleCenter;
            confirmHl.childControlWidth = true;
            confirmHl.childControlHeight = true;
            confirmHl.childForceExpandWidth = false;
            confirmHl.childForceExpandHeight = false;

            Text promptLbl = OT.CreateText(_cancelConfirmRowGo.transform, "ConfirmPrompt", 8, TextAnchor.MiddleCenter, UiFactory.TextWarning);
            promptLbl.text = UiFactory.SafeLoc("wo_cancel_confirm_msg", "Cancel world generation?");
            promptLbl.horizontalOverflow = HorizontalWrapMode.Overflow;
            promptLbl.verticalOverflow = VerticalWrapMode.Truncate;
            promptLbl.raycastTarget = false;
            var promptLe = promptLbl.gameObject.AddComponent<LayoutElement>();
            promptLe.minHeight = 20f;
            promptLe.preferredHeight = 20f;
            promptLe.flexibleWidth = 0f;
            promptLe.flexibleHeight = 0f;

            UiFactory.CreateActionButton(
                _cancelConfirmRowGo.transform,
                "ConfirmCancelYes",
                UiFactory.SafeLoc("wo_cancel_confirm_yes", "Yes, cancel"),
                OnConfirmCancelClicked,
                78f,
                20f,
                primary: true);

            UiFactory.CreateActionButton(
                _cancelConfirmRowGo.transform,
                "ConfirmCancelNo",
                UiFactory.SafeLoc("wo_cancel_confirm_no", "Continue"),
                () => SetCancelConfirmVisible(false),
                72f,
                20f);

            _cancelConfirmRowGo.SetActive(false);
            _generatingPanelGo.SetActive(false);
        }

        private Texture2D LoadLoadingSpritesheet()
        {
            byte[] pngBytes = null;
            try
            {
                Assembly asm = typeof(ImporterWindow).Assembly;
                using (Stream resStream = asm.GetManifestResourceStream(LoadingSheetResourceName))
                {
                    if (resStream != null)
                    {
                        using (var ms = new MemoryStream())
                        {
                            resStream.CopyTo(ms);
                            pngBytes = ms.ToArray();
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                ModEntry.LogWarning("Could not read embedded loading spritesheet: " + ex.Message);
            }

            if (pngBytes == null && !string.IsNullOrEmpty(ModBootstrap.ModFolderPath))
            {
                try
                {
                    string diskPath = Path.Combine(ModBootstrap.ModFolderPath, "Assets", "orogeny_loading.png");
                    if (File.Exists(diskPath))
                        pngBytes = File.ReadAllBytes(diskPath);
                }
                catch (Exception ex)
                {
                    ModEntry.LogWarning("Could not read disk loading spritesheet: " + ex.Message);
                }
            }

            if (pngBytes == null || pngBytes.Length == 0)
            {
                ModEntry.LogWarning("Loading spritesheet orogeny_loading.png not found.");
                return null;
            }

            var tex = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            if (!ImageConversion.LoadImage(tex, pngBytes, markNonReadable: false))
            {
                UnityEngine.Object.Destroy(tex);
                ModEntry.LogWarning("Failed to decode orogeny_loading.png spritesheet.");
                return null;
            }
            tex.filterMode = FilterMode.Point;
            tex.wrapMode = TextureWrapMode.Clamp;
            return tex;
        }

        public void RefreshLoadingSpritesheet()
        {
            if (_loadingSheetTex != null)
            {
                UnityEngine.Object.Destroy(_loadingSheetTex);
                _loadingSheetTex = null;
            }

            _loadingSheetTex = LoadLoadingSpritesheet();
            if (_animImage == null)
                return;

            if (_loadingSheetTex != null)
            {
                _animImage.texture = _loadingSheetTex;
                _animImage.color = Color.white;
                _animImage.uvRect = new Rect(_animFrame / (float)AnimFrameCount, 0f, 1f / AnimFrameCount, 1f);
            }
            else
            {
                _animImage.texture = null;
                _animImage.color = Color.clear;
            }
        }

        private void OnEnable()
        {
            if (Initialized)
            {
                bool busy = WorldBoxWorldBuilder.Instance != null && WorldBoxWorldBuilder.Instance.IsBusy;
                SetGeneratingMode(busy);
                if (_rootRt != null)
                {
                    LayoutRebuilder.ForceRebuildLayoutImmediate(_rootRt);
                }
            }
        }

        private void Update()
        {
            if (!Initialized) return;

            if (_isGeneratingMode)
            {
                if (_loadingSheetTex != null && _animImage != null)
                {
                    _animTimer += Time.unscaledDeltaTime;
                    if (_animTimer >= AnimFrameDuration)
                    {
                        while (_animTimer >= AnimFrameDuration)
                        {
                            _animTimer -= AnimFrameDuration;
                            _animFrame = (_animFrame + 1) % AnimFrameCount;
                        }
                        _animImage.uvRect = new Rect(_animFrame / (float)AnimFrameCount, 0f, 1f / AnimFrameCount, 1f);
                    }
                }
            }
            else if (_previewPanel != null)
            {
                _previewPanel.Tick(Time.unscaledDeltaTime);
                _previewPanel.ApplyPendingTexture();
            }

            var builder = WorldBoxWorldBuilder.Instance;
            if (builder != null && builder.IsBusy)
            {
                if (Math.Abs(builder.CurrentProgress - _lastProgressShown) > 0.001f ||
                    !string.Equals(builder.CurrentStatus, _lastStatusShown, StringComparison.Ordinal))
                {
                    SetProgress(builder.CurrentProgress, builder.CurrentStatus);
                }
            }
        }

        private void OnDestroy()
        {
            _previewPanel?.Dispose();
            if (_loadingSheetTex != null)
            {
                UnityEngine.Object.Destroy(_loadingSheetTex);
                _loadingSheetTex = null;
            }
        }

        private void OnPickFolder()
        {
            string startDir = GetDefaultBrowseDir();
            string picked = NativeWindowsDialogs.PickFolder(UiFactory.SafeLoc("wo_btn_folder", "Select World Orogen Folder"), startDir);
            if (!string.IsNullOrEmpty(picked))
                LoadSource(picked);
        }

        private void OnPickFile()
        {
            string startDir = GetDefaultBrowseDir();
            string picked = NativeWindowsDialogs.PickFile(UiFactory.SafeLoc("wo_btn_zip", "Select World Orogen ZIP / PNG"), startDir);
            if (!string.IsNullOrEmpty(picked))
                LoadSource(picked);
        }

        private void OnCycleImportsFolder()
        {
            List<string> entries = RecentPathsStore.GetImportsFolderEntries(ModBootstrap.ImportsFolderPath);
            if (entries.Count == 0)
            {
                SetProgress(0f, "Imports/ is empty: " + ModBootstrap.ImportsFolderPath);
                return;
            }
            string picked = entries[_quickCycleIndex % entries.Count];
            _quickCycleIndex++;
            LoadSource(picked);
        }

        private void OnCycleRecent()
        {
            if (_recentStore.Paths.Count == 0)
            {
                SetProgress(0f, "No recent exports.");
                return;
            }
            string picked = _recentStore.Paths[_quickCycleIndex % _recentStore.Paths.Count];
            _quickCycleIndex++;
            LoadSource(picked);
        }

        private void LoadSource(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            path = path.Trim().Trim('"');

            _pathInput.input.text = path;
            SetProgress(0f, UiFactory.SafeLoc("wo_status_loading_source", "Inspecting export..."));

            try
            {
                DetectedExportManifest manifest = WorldOrogenImporter.Inspect(path);
                ValidationResult validation = EquirectangularValidator.ValidateManifest(manifest);

                _currentPath = path;
                _manifest = manifest;
                _settings.Season = manifest.PreferredSeason;
                _settings.DisabledEntryPaths = null;

                var (maxW, maxH) = EquirectangularValidator.GetMaxAllowedChunks(manifest.PrimaryWidth, manifest.PrimaryHeight);
                if (maxW >= 1 && maxH >= 1)
                {
                    _settings.WidthChunks = Math.Min(Math.Max(1, Math.Min(8, maxW)), maxW);
                    _settings.HeightChunks = Math.Min(Math.Max(1, Math.Min(4, maxH)), maxH);
                    if (_settings.LockAspectRatio && manifest.PrimaryHeight > 0)
                    {
                        double ratio = (double)manifest.PrimaryWidth / manifest.PrimaryHeight;
                        _settings.HeightChunks = Mathf.Clamp(Mathf.RoundToInt((float)(_settings.WidthChunks / ratio)), 1, maxH);
                    }
                }

                _recentStore.Add(path);
                _layerListPanel.Bind(_manifest, _settings);
                _settingsPanel.Bind(_manifest, _settings);
                _previewPanel.Bind(_currentPath, _manifest, _settings);

                if (!validation.IsValid)
                {
                    string firstErr = validation.Issues.Count > 0 ? validation.Issues[0].Message : UiFactory.SafeLoc("wo_err_no_layers", "Invalid export.");
                    SetProgress(0f, firstErr);
                }
                else if (validation.HasWarnings)
                {
                    string firstWarn = string.Empty;
                    foreach (var issue in validation.Issues)
                    {
                        if (issue.Severity == ValidationSeverity.Warning)
                        {
                            firstWarn = issue.Message;
                            break;
                        }
                    }
                    SetProgress(0f, firstWarn);
                }
                else
                {
                    SetProgress(0f, UiFactory.SafeLoc("wo_status_ready", "Ready."));
                }
            }
            catch (Exception ex)
            {
                ModEntry.LogError("Failed to inspect export '" + path + "': " + ex);
                SetProgress(0f, "Error: " + ex.Message);
            }
        }

        private void OnPreviewSettingsChanged()
        {
            _previewPanel?.ScheduleRefresh(immediate: false);
        }

        private void OnGenerateClicked()
        {
            if (_manifest == null || string.IsNullOrEmpty(_currentPath))
            {
                SetProgress(0f, UiFactory.SafeLoc("wo_no_source", "Select an export first."));
                return;
            }

            ValidationResult val = EquirectangularValidator.ValidateTargetSize(
                _manifest, _settings.WidthChunks, _settings.HeightChunks,
                _settings.CropMinU, _settings.CropMaxU, _settings.CropMinV, _settings.CropMaxV);

            if (!val.IsValid)
            {
                string errMsg = UiFactory.SafeLoc("wo_err_invalid_size", "Invalid settings.");
                foreach (var issue in val.Issues)
                {
                    if (issue.Severity == ValidationSeverity.Error)
                    {
                        errMsg = issue.Message;
                        break;
                    }
                }
                SetProgress(0f, errMsg);
                return;
            }

            SetBusyUi(true);
            SetGeneratingMode(true);
            SetProgress(0f, UiFactory.SafeLoc("wo_status_generating", "Building blueprint..."));

            WorldBoxWorldBuilder.Instance.StartGenerate(
                _currentPath,
                _settings,
                (p, stage) => SetProgress(p, stage),
                (ok, msg) =>
                {
                    SetBusyUi(false);
                    SetGeneratingMode(false);
                    SetProgress(ok ? 1f : _lastProgressShown, msg);
                });
        }

        private void OnCancelClicked()
        {
            if (WorldBoxWorldBuilder.Instance == null || !WorldBoxWorldBuilder.Instance.IsBusy)
                return;
            SetGeneratingMode(true);
            SetCancelConfirmVisible(true);
        }

        private void OnConfirmCancelClicked()
        {
            SetCancelConfirmVisible(false);
            WorldBoxWorldBuilder.Instance?.Cancel();
            SetProgress(_lastProgressShown, UiFactory.SafeLoc("wo_status_cancelled", "Import cancelled."));
        }

        private void SetGeneratingMode(bool generating)
        {
            _isGeneratingMode = generating;
            if (generating)
            {
                _previewPanel?.CancelPending();
                _animTimer = 0f;
                _animFrame = 0;
                if (_animImage != null)
                {
                    _animImage.uvRect = new Rect(0f, 0f, 1f / AnimFrameCount, 1f);
                }
            }

            SetCancelConfirmVisible(false);

            if (_toolbarGo != null) _toolbarGo.SetActive(!generating);
            if (_bodyRowGo != null) _bodyRowGo.SetActive(!generating);
            if (_bottomBarGo != null) _bottomBarGo.SetActive(!generating);
            if (_generatingPanelGo != null) _generatingPanelGo.SetActive(generating);

            if (_rootRt != null)
            {
                LayoutRebuilder.ForceRebuildLayoutImmediate(_rootRt);
            }
        }

        private void SetCancelConfirmVisible(bool visible)
        {
            if (_genCancelBtn != null) _genCancelBtn.gameObject.SetActive(!visible);
            if (_cancelConfirmRowGo != null) _cancelConfirmRowGo.SetActive(visible);
        }

        private void SetBusyUi(bool busy)
        {
            _generateBtn?.SetInteractable(!busy);
            _cancelBtn?.SetInteractable(busy);
        }

        private void SetProgress(float fraction, string message)
        {
            float clamped = Mathf.Clamp01(fraction);
            _lastProgressShown = clamped;
            _lastStatusShown = message ?? string.Empty;

            if (_progressFill != null)
            {
                _progressFill.enabled = clamped > 0.001f;
                RectTransform rt = _progressFill.rectTransform;
                rt.anchorMax = new Vector2(clamped, 1f);
            }
            if (_statusText != null)
            {
                _statusText.text = _lastStatusShown;
            }

            if (_genProgressFill != null)
            {
                _genProgressFill.enabled = clamped > 0.001f;
                RectTransform grt = _genProgressFill.rectTransform;
                grt.anchorMax = new Vector2(clamped, 1f);
            }
            if (_genStageText != null)
            {
                _genStageText.text = _lastStatusShown;
            }
            if (_genPercentText != null)
            {
                _genPercentText.text = $"{Mathf.RoundToInt(clamped * 100f)}%";
            }
        }

        private string GetDefaultBrowseDir()
        {
            if (!string.IsNullOrEmpty(_currentPath))
            {
                string dir = Directory.Exists(_currentPath) ? _currentPath : Path.GetDirectoryName(_currentPath);
                if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir)) return dir;
            }
            if (!string.IsNullOrEmpty(ModBootstrap.ImportsFolderPath) && Directory.Exists(ModBootstrap.ImportsFolderPath))
                return ModBootstrap.ImportsFolderPath;
            return Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        }
    }
}
