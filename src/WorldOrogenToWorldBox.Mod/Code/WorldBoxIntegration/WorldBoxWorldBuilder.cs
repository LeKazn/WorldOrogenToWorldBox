using System;
using System.Collections;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using WorldOrogenCore.Output;
using WorldOrogenCore.Processing;

namespace WorldOrogenToWorldBox.Mod.WorldBoxIntegration
{
    /// <summary>
    /// Orchestrates background blueprint generation, main-thread SaveManager.loadMapFromBytes,
    /// SmoothLoader completion wait, and frame-budgeted PostLoadPopulator coroutine.
    /// </summary>
    public sealed class WorldBoxWorldBuilder : MonoBehaviour
    {
        public static WorldBoxWorldBuilder Instance { get; private set; }

        public bool IsBusy { get; private set; }
        public float CurrentProgress { get; private set; }
        public string CurrentStatus { get; private set; } = string.Empty;

        private CancellationTokenSource _cts;
        private Coroutine _activeCoroutine;
        private volatile bool _cancelRequested;

        private void Awake()
        {
            if (Instance == null)
                Instance = this;
        }

        private void OnDestroy()
        {
            Cancel();
            if (Instance == this)
                Instance = null;
        }

        public void StartGenerate(
            string sourcePath,
            ImportSettings settings,
            Action<float, string> onProgress,
            Action<bool, string> onCompleted)
        {
            if (IsBusy)
            {
                ModEntry.LogWarning("An import is already running.");
                return;
            }

            if (string.IsNullOrWhiteSpace(sourcePath))
            {
                onCompleted?.Invoke(false, "Source path is empty.");
                return;
            }

            ImportSettings snapshot = CloneSettings(settings);
            _cancelRequested = false;
            _cts = new CancellationTokenSource();
            IsBusy = true;
            CurrentProgress = 0f;
            CurrentStatus = "Starting...";

            _activeCoroutine = StartCoroutine(RunImportCoroutine(sourcePath, snapshot, _cts.Token, onProgress, onCompleted));
        }

        public void Cancel()
        {
            _cancelRequested = true;
            try
            {
                _cts?.Cancel();
            }
            catch
            {
            }
        }

        private IEnumerator RunImportCoroutine(
            string sourcePath,
            ImportSettings settings,
            CancellationToken ct,
            Action<float, string> onProgress,
            Action<bool, string> onCompleted)
        {
            float workerFraction = 0f;
            string workerStage = "Building blueprint...";
            object progLock = new object();

            IProgress<ImportProgress> progressSink = new InlineProgress(p =>
            {
                lock (progLock)
                {
                    workerFraction = p.Fraction;
                    workerStage = p.Stage;
                }
            });

            Task<GeneratedPayload> buildTask = Task.Run(() =>
            {
                WorldBlueprint bp = WorldOrogenImporter.BuildBlueprint(sourcePath, settings, progressSink, ct);
                ct.ThrowIfCancellationRequested();
                progressSink.Report(new ImportProgress(0.98f, "Compressing .wbox payload..."));
                byte[] bytes = WboxSerializer.SerializeToWboxBytes(bp);
                // Keep only lightweight post-load plan so tile/biome/frozen arrays are immediately GC-eligible.
                var plan = new PostLoadPlan(
                    bp.WidthChunks,
                    bp.HeightChunks,
                    bp.WidthTiles,
                    bp.HeightTiles,
                    bp.Minerals,
                    bp.VolcanicFeatures,
                    bp.Flora,
                    bp.Wildlife,
                    bp.Stats);
                return new GeneratedPayload(plan, bytes);
            }, ct);

            while (!buildTask.IsCompleted)
            {
                if (_cancelRequested)
                {
                    Finish(false, "Import cancelled.", onProgress, onCompleted);
                    yield break;
                }

                float f;
                string s;
                lock (progLock)
                {
                    f = workerFraction;
                    s = workerStage;
                }

                Report(f * 0.55f, s, onProgress);
                yield return null;
            }

            if (buildTask.IsCanceled || _cancelRequested)
            {
                Finish(false, "Import cancelled.", onProgress, onCompleted);
                yield break;
            }

            if (buildTask.IsFaulted)
            {
                Exception ex = buildTask.Exception != null ? buildTask.Exception.GetBaseException() : new Exception("Unknown build error");
                ModEntry.LogError("World Orogen generation failed: " + ex);
                Finish(false, "Error: " + ex.Message, onProgress, onCompleted);
                yield break;
            }

            GeneratedPayload payload = buildTask.Result;
            PostLoadPlan plan = payload.Plan;
            if ((long)plan.WidthChunks * plan.HeightChunks >= 400)
            {
                GC.Collect();
            }

            Report(0.58f, "Loading world into WorldBox...", onProgress);

            try
            {
                SaveManager.loadMapFromBytes(payload.WboxBytes);
            }
            catch (Exception ex)
            {
                ModEntry.LogError("SaveManager.loadMapFromBytes failed: " + ex);
                Finish(false, "Failed to load .wbox: " + ex.Message, onProgress, onCompleted);
                yield break;
            }
            finally
            {
                payload.WboxBytes = null;
            }

            // Allow SmoothLoader to spin up cleanly before waiting for map load completion.
            yield return null;
            yield return null;

            while (SmoothLoader.isLoading())
            {
                if (_cancelRequested)
                {
                    Finish(false, "Import cancelled (terrain already loaded).", onProgress, onCompleted);
                    yield break;
                }
                Report(0.62f, "Initializing WorldBox chunks...", onProgress);
                yield return null;
            }

            // Settle frames for World.world tile caches and managers.
            yield return null;
            yield return null;

            if (MapBox.width != plan.WidthTiles || MapBox.height != plan.HeightTiles)
            {
                ModEntry.LogWarning($"Loaded map dimensions ({MapBox.width}x{MapBox.height}) differ from blueprint ({plan.WidthTiles}x{plan.HeightTiles}).");
            }

            Report(0.65f, "Populating minerals, flora, and wildlife...", onProgress);

            yield return PostLoadPopulator.PopulateCoroutine(
                plan.HeightTiles,
                plan.Minerals,
                plan.VolcanicFeatures,
                plan.Flora,
                plan.Wildlife,
                () => _cancelRequested,
                (p, stage) => Report(p, stage, onProgress),
                msg => ModEntry.LogInfo(msg),
                warn => ModEntry.LogWarning(warn));

            if (_cancelRequested)
            {
                Finish(false, "Import cancelled during population.", onProgress, onCompleted);
                yield break;
            }

            var st = plan.Stats;
            string doneMsg = $"World ready ({plan.WidthChunks}x{plan.HeightChunks} chunks, {st.MineralCount} minerals, {st.VolcanicCount} volcanic, {st.FloraCount} flora, {st.WildlifeCount} wildlife).";
            ModEntry.LogInfo(doneMsg);
            Finish(true, doneMsg, onProgress, onCompleted);
        }

        private void Report(float frac, string stage, Action<float, string> onProgress)
        {
            CurrentProgress = Mathf.Clamp01(frac);
            CurrentStatus = stage ?? string.Empty;
            onProgress?.Invoke(CurrentProgress, CurrentStatus);
        }

        private void Finish(bool success, string message, Action<float, string> onProgress, Action<bool, string> onCompleted)
        {
            CurrentProgress = success ? 1f : CurrentProgress;
            CurrentStatus = message ?? string.Empty;
            IsBusy = false;
            _activeCoroutine = null;

            try
            {
                _cts?.Dispose();
            }
            catch
            {
            }
            _cts = null;

            onProgress?.Invoke(CurrentProgress, CurrentStatus);
            onCompleted?.Invoke(success, CurrentStatus);
        }

        private static ImportSettings CloneSettings(ImportSettings src)
        {
            return new ImportSettings
            {
                WidthChunks = src.WidthChunks,
                HeightChunks = src.HeightChunks,
                LockAspectRatio = src.LockAspectRatio,
                CenterLongitudeDeg = src.CenterLongitudeDeg,
                CropMinU = src.CropMinU,
                CropMaxU = src.CropMaxU,
                CropMinV = src.CropMinV,
                CropMaxV = src.CropMaxV,
                Season = src.Season,
                DisabledEntryPaths = src.DisabledEntryPaths != null
                    ? new HashSet<string>(src.DisabledEntryPaths, StringComparer.OrdinalIgnoreCase)
                    : null,
                SeaLevelOffsetKm = src.SeaLevelOffsetKm,
                DeepOceanMaxKm = src.DeepOceanMaxKm,
                CloseOceanMaxKm = src.CloseOceanMaxKm,
                BeachMaxKm = src.BeachMaxKm,
                BeachWidthTiles = src.BeachWidthTiles,
                SoilLowMaxKm = src.SoilLowMaxKm,
                SoilHighMaxKm = src.SoilHighMaxKm,
                HillsMaxKm = src.HillsMaxKm,
                MountainsMaxKm = src.MountainsMaxKm,
                SnowLineKm = src.SnowLineKm,
                EnableSummit = src.EnableSummit,
                RiverDetail = src.RiverDetail,
                MaxRiverWidthTiles = src.MaxRiverWidthTiles,
                RiverBankStyle = src.RiverBankStyle,
                EnableThematicBiomes = src.EnableThematicBiomes,
                EnableSeaIce = src.EnableSeaIce,
                PolarPermafrostSnowThreshold = src.PolarPermafrostSnowThreshold,
                MineralDensity = src.MineralDensity,
                SpawnVolcanicFeatures = src.SpawnVolcanicFeatures,
                FloraDensity = src.FloraDensity,
                SpawnWildlife = src.SpawnWildlife,
                WildlifeDensity = src.WildlifeDensity,
                PreserveOrogenWorldLaws = src.PreserveOrogenWorldLaws,
                EnableForeverColdLaw = src.EnableForeverColdLaw,
                Seed = src.Seed,
                WorldName = src.WorldName
            };
        }

        private sealed class PostLoadPlan
        {
            public readonly int WidthChunks;
            public readonly int HeightChunks;
            public readonly int WidthTiles;
            public readonly int HeightTiles;
            public readonly IReadOnlyList<MineralPlacement> Minerals;
            public readonly IReadOnlyList<VolcanicFeaturePlacement> VolcanicFeatures;
            public readonly IReadOnlyList<FloraPlacement> Flora;
            public readonly IReadOnlyList<WildlifePlacement> Wildlife;
            public readonly BlueprintStats Stats;

            public PostLoadPlan(
                int widthChunks,
                int heightChunks,
                int widthTiles,
                int heightTiles,
                IReadOnlyList<MineralPlacement> minerals,
                IReadOnlyList<VolcanicFeaturePlacement> volcanicFeatures,
                IReadOnlyList<FloraPlacement> flora,
                IReadOnlyList<WildlifePlacement> wildlife,
                BlueprintStats stats)
            {
                WidthChunks = widthChunks;
                HeightChunks = heightChunks;
                WidthTiles = widthTiles;
                HeightTiles = heightTiles;
                Minerals = minerals;
                VolcanicFeatures = volcanicFeatures;
                Flora = flora;
                Wildlife = wildlife;
                Stats = stats;
            }
        }

        private sealed class GeneratedPayload
        {
            public readonly PostLoadPlan Plan;
            public byte[] WboxBytes;

            public GeneratedPayload(PostLoadPlan plan, byte[] wboxBytes)
            {
                Plan = plan;
                WboxBytes = wboxBytes;
            }
        }

        private sealed class InlineProgress : IProgress<ImportProgress>
        {
            private readonly Action<ImportProgress> _callback;
            public InlineProgress(Action<ImportProgress> callback) { _callback = callback; }
            public void Report(ImportProgress value) { _callback?.Invoke(value); }
        }
    }
}
