using System;
using System.Collections.Generic;
using System.IO;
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
    /// </summary>
    public sealed class ImporterWindow : AbstractWideWindow<ImporterWindow>
    {
        public const string WindowIdConst = "world_orogen_importer";

        private RectTransform _rootRt;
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
            SetBusyUi(false);

            LayoutRebuilder.ForceRebuildLayoutImmediate(_rootRt);
        }

        private void OnEnable()
        {
            if (Initialized && _rootRt != null)
            {
                LayoutRebuilder.ForceRebuildLayoutImmediate(_rootRt);
            }
        }

        private void Update()
        {
            if (!Initialized) return;

            if (_previewPanel != null)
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
            WorldBoxWorldBuilder.Instance.StartGenerate(
                _currentPath,
                _settings,
                (p, stage) => SetProgress(p, stage),
                (ok, msg) =>
                {
                    SetBusyUi(false);
                    SetProgress(ok ? 1f : _lastProgressShown, msg);
                });
        }

        private void OnCancelClicked()
        {
            WorldBoxWorldBuilder.Instance?.Cancel();
            SetProgress(_lastProgressShown, UiFactory.SafeLoc("wo_status_cancelled", "Import cancelled."));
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
