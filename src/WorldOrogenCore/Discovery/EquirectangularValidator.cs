using System;
using System.Collections.Generic;
using System.Linq;

namespace WorldOrogenCore.Discovery
{
    public enum ValidationSeverity
    {
        Info,
        Warning,
        Error
    }

    public sealed class ValidationIssue
    {
        public ValidationIssue(ValidationSeverity severity, string code, string message)
        {
            Severity = severity;
            Code = code;
            Message = message;
        }

        public ValidationSeverity Severity { get; }
        public string Code { get; }
        public string Message { get; }
    }

    public sealed class ValidationResult
    {
        public ValidationResult(IReadOnlyList<ValidationIssue> issues)
        {
            Issues = issues;
        }

        public IReadOnlyList<ValidationIssue> Issues { get; }
        public bool IsValid => !Issues.Any(i => i.Severity == ValidationSeverity.Error);
        public bool HasWarnings => Issues.Any(i => i.Severity == ValidationSeverity.Warning);
    }

    /// <summary>
    /// Validates that a World Orogen export is equirectangular, has at least one representable layer,
    /// and that the chosen WorldBox chunk dimensions are strictly smaller than the active crop region.
    /// </summary>
    public static class EquirectangularValidator
    {
        public const int ChunkSize = 64;
        public const int SoftChunkWarningThreshold = 150;
        public const int HeavyChunkWarningThreshold = 600;
        public const int MaxViable20GbChunks = 2048;
        public const double AspectRatioTolerance = 0.15;

        /// <summary>
        /// Estimates peak system RAM (GB) needed to import and simulate a WorldBox map of the given chunk size.
        /// Based on baseline Unity/WorldBox overhead (~1.5 GB) plus ~9.5 MB per 64x64 chunk.
        /// </summary>
        public static double EstimatePeakMemoryGb(int widthChunks, int heightChunks)
        {
            long totalChunks = Math.Max(0L, (long)widthChunks * heightChunks);
            return 1.5 + totalChunks * 0.0095;
        }

        public static ValidationResult ValidateManifest(DetectedExportManifest manifest)
        {
            if (manifest == null) throw new ArgumentNullException(nameof(manifest));
            var issues = new List<ValidationIssue>();

            foreach (string w in manifest.DiscoveryWarnings)
                issues.Add(new ValidationIssue(ValidationSeverity.Warning, "DiscoveryWarning", w));

            var repRasters = manifest.RepresentableLayers.Where(l => l.IsRaster).ToList();
            if (repRasters.Count == 0)
            {
                issues.Add(new ValidationIssue(
                    ValidationSeverity.Error,
                    "NoRepresentableLayers",
                    "No representable equirectangular raster layers (relief, rivers, biomes, climate, ice, or geology) were found."));
                return new ValidationResult(issues);
            }

            // Explicit projection check from README.txt
            if (manifest.Readme?.Projection != null && manifest.Readme.IsEquirectangular == false)
            {
                issues.Add(new ValidationIssue(
                    ValidationSeverity.Error,
                    "NonEquirectangularProjection",
                    $"Export projection '{manifest.Readme.Projection}' is not Equirectangular. Re-export from World Orogen using the Equirectangular projection."));
                return new ValidationResult(issues);
            }

            // Fallback aspect ratio check when README.txt is absent (warning only, non-blocking).
            if (manifest.Readme?.Projection == null && manifest.PrimaryWidth > 0 && manifest.PrimaryHeight > 0)
            {
                double ratio = (double)manifest.PrimaryWidth / manifest.PrimaryHeight;
                if (Math.Abs(ratio - 2.0) > AspectRatioTolerance)
                {
                    issues.Add(new ValidationIssue(
                        ValidationSeverity.Warning,
                        "AspectRatioNotEquirectangular",
                        $"No README.txt found and aspect ratio is {ratio:0.00}:1 (expected ~2.00:1 for equirectangular maps). You may still proceed."));
                }
            }

            // Mixed resolutions across representable layers (still supported via UV sampling).
            var distinctDims = repRasters.Select(l => (l.Width, l.Height)).Distinct().ToList();
            if (distinctDims.Count > 1)
            {
                string list = string.Join(", ", distinctDims.Select(d => $"{d.Width}x{d.Height}"));
                issues.Add(new ValidationIssue(
                    ValidationSeverity.Warning,
                    "MixedResolutions",
                    $"Representable layers have mixed resolutions ({list}). Layers will be aligned in normalized equirectangular UV coordinates."));
            }

            return new ValidationResult(issues);
        }

        public static ValidationResult ValidateTargetSize(
            DetectedExportManifest manifest,
            int widthChunks,
            int heightChunks,
            double cropMinU = 0.0,
            double cropMaxU = 1.0,
            double cropMinV = 0.0,
            double cropMaxV = 1.0)
        {
            var issues = new List<ValidationIssue>(ValidateManifest(manifest).Issues);

            if (cropMinU < 0.0 || cropMaxU > 1.0 || cropMaxU <= cropMinU ||
                cropMinV < 0.0 || cropMaxV > 1.0 || cropMaxV <= cropMinV)
            {
                issues.Add(new ValidationIssue(
                    ValidationSeverity.Error,
                    "InvalidCropRegion",
                    "Crop region bounds must satisfy 0 <= min < max <= 1 for both U and V axes."));
                return new ValidationResult(issues);
            }

            int cropW = Math.Max(1, (int)Math.Round(manifest.PrimaryWidth * (cropMaxU - cropMinU)));
            int cropH = Math.Max(1, (int)Math.Round(manifest.PrimaryHeight * (cropMaxV - cropMinV)));

            if (widthChunks < 1 || heightChunks < 1)
            {
                issues.Add(new ValidationIssue(
                    ValidationSeverity.Error,
                    "InvalidChunkCount",
                    "Map width and height must each be at least 1 chunk (64 tiles)."));
            }

            int targetW = widthChunks * ChunkSize;
            int targetH = heightChunks * ChunkSize;

            if (cropW <= ChunkSize || cropH <= ChunkSize)
            {
                issues.Add(new ValidationIssue(
                    ValidationSeverity.Error,
                    "SourceRegionTooSmall",
                    $"Selected World Orogen region ({cropW}x{cropH} px) must be strictly larger than 64x64 px to generate a WorldBox map."));
            }
            else if (targetW >= cropW || targetH >= cropH)
            {
                issues.Add(new ValidationIssue(
                    ValidationSeverity.Error,
                    "TargetNotSmallerThanSource",
                    $"Target WorldBox map size ({targetW}x{targetH} tiles, {widthChunks}x{heightChunks} chunks) must be strictly smaller than the selected World Orogen region ({cropW}x{cropH} px)."));
            }

            long totalChunks = (long)widthChunks * heightChunks;
            double estGb = EstimatePeakMemoryGb(widthChunks, heightChunks);
            if (totalChunks > MaxViable20GbChunks)
            {
                issues.Add(new ValidationIssue(
                    ValidationSeverity.Warning,
                    "ExtremeMapWarning",
                    $"Extreme map ({widthChunks}x{heightChunks} = {totalChunks} chunks, {targetW}x{targetH} tiles, ~{estGb:0.0} GB peak RAM) exceeds the ~20 GB PC viability ceiling."));
            }
            else if (totalChunks > SoftChunkWarningThreshold)
            {
                issues.Add(new ValidationIssue(
                    ValidationSeverity.Warning,
                    "LargeMapWarning",
                    $"Large map ({widthChunks}x{heightChunks} = {totalChunks} chunks, {targetW}x{targetH} tiles, ~{estGb:0.0} GB peak RAM) may use significantly more RAM and CPU during simulation."));
            }

            return new ValidationResult(issues);
        }

        public static (int MaxWidthChunks, int MaxHeightChunks) GetMaxAllowedChunks(
            int sourceWidth,
            int sourceHeight,
            double cropMinU = 0.0,
            double cropMaxU = 1.0,
            double cropMinV = 0.0,
            double cropMaxV = 1.0)
        {
            int cropW = Math.Max(0, (int)Math.Round(sourceWidth * (cropMaxU - cropMinU)));
            int cropH = Math.Max(0, (int)Math.Round(sourceHeight * (cropMaxV - cropMinV)));
            int maxW = cropW > 1 ? (cropW - 1) / ChunkSize : 0;
            int maxH = cropH > 1 ? (cropH - 1) / ChunkSize : 0;
            return (maxW, maxH);
        }

        /// <summary>
        /// Computes the largest chunk dimensions inside [1..maxW] x [1..maxH] within maxChunksBudget
        /// while closely matching targetAspect.
        /// </summary>
        public static (int WidthChunks, int HeightChunks) GetRecommendedMaxChunks(
            int maxW,
            int maxH,
            double targetAspect,
            int maxChunksBudget = MaxViable20GbChunks)
        {
            if (maxW < 1 || maxH < 1 || maxChunksBudget < 1)
                return (0, 0);

            if ((long)maxW * maxH <= maxChunksBudget)
                return (maxW, maxH);

            double aspect = targetAspect > 0.05 ? Math.Min(16.0, Math.Max(0.0625, targetAspect)) : 2.0;
            double hFromBudget = Math.Sqrt(maxChunksBudget / aspect);
            double wFromBudget = hFromBudget * aspect;

            int w;
            int h;
            if (wFromBudget > maxW)
            {
                w = maxW;
                h = Math.Min(maxH, Math.Max(1, (int)Math.Floor((double)maxChunksBudget / w)));
            }
            else if (hFromBudget > maxH)
            {
                h = maxH;
                w = Math.Min(maxW, Math.Max(1, (int)Math.Floor((double)maxChunksBudget / h)));
            }
            else
            {
                w = Math.Min(maxW, Math.Max(1, (int)Math.Round(wFromBudget)));
                h = Math.Min(maxH, Math.Max(1, (int)Math.Round(hFromBudget)));
            }

            // Ensure rounding never exceeds maxChunksBudget.
            while ((long)w * h > maxChunksBudget && (w > 1 || h > 1))
            {
                if (w >= h && w > 1) w--;
                else if (h > 1) h--;
            }

            return (w, h);
        }
    }
}
