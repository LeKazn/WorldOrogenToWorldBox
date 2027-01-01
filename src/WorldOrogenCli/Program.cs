using System;
using System.Globalization;
using System.IO;
using System.Linq;
using WorldOrogenCore.Discovery;
using WorldOrogenCore.Output;
using WorldOrogenCore.Processing;

namespace WorldOrogenCli
{
    internal static class Program
    {
        private static int Main(string[] args)
        {
            if (args.Length < 2)
            {
                PrintUsage();
                return 1;
            }

            string cmd = args[0].ToLowerInvariant();
            string path = args[1];

            try
            {
                return cmd switch
                {
                    "inspect" => RunInspect(path),
                    "convert" => RunConvert(path, args),
                    _ => UnknownCommand(cmd)
                };
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"Error: {ex.Message}");
                return 2;
            }
        }

        private static int RunInspect(string path)
        {
            var manifest = WorldOrogenImporter.Inspect(path);
            var validation = EquirectangularValidator.ValidateManifest(manifest);

            Console.WriteLine($"Source     : {manifest.DisplayName}");
            Console.WriteLine($"Path       : {manifest.SourcePath}");
            Console.WriteLine($"Dimensions : {manifest.PrimaryWidth} x {manifest.PrimaryHeight} px");
            if (manifest.Readme?.Projection != null)
                Console.WriteLine($"Projection : {manifest.Readme.Projection}");
            else
                Console.WriteLine("Projection : (no README.txt)");

            if (manifest.AvailableSeasons.Count > 0)
                Console.WriteLine($"Seasons    : {string.Join(", ", manifest.AvailableSeasons)} (preferred: {manifest.PreferredSeason})");

            var (maxW, maxH) = EquirectangularValidator.GetMaxAllowedChunks(manifest.PrimaryWidth, manifest.PrimaryHeight);
            Console.WriteLine($"Max chunks : {maxW} x {maxH} ({maxW * 64} x {maxH * 64} tiles, strictly < source)");

            Console.WriteLine("\nRepresentable Layers:");
            foreach (var l in manifest.RepresentableLayers)
            {
                string extra = l.MetalKey != null ? $" [{l.MetalKey}]" : "";
                string season = l.Season != SeasonKind.None ? $" ({l.Season})" : "";
                string dims = l.IsRaster ? $"{l.Width}x{l.Height}" : "vector";
                Console.WriteLine($"  + {l.FileName} -> {l.Family}/{l.Kind}{extra}{season} [{l.Variant}, {dims}]");
            }

            if (manifest.IgnoredLayers.Any())
            {
                Console.WriteLine("\nIgnored Layers (not representable in WorldBox):");
                foreach (var l in manifest.IgnoredLayers)
                    Console.WriteLine($"  - {l.FileName} -> {l.Kind}");
            }

            Console.WriteLine($"\nValidation: {(validation.IsValid ? "VALID" : "INVALID")}");
            foreach (var i in validation.Issues)
                Console.WriteLine($"  [{i.Severity}] {i.Code}: {i.Message}");

            return validation.IsValid ? 0 : 3;
        }

        private static int RunConvert(string path, string[] args)
        {
            var settings = new ImportSettings();
            string? outWbox = null;
            string? outPreview = null;

            for (int i = 2; i < args.Length; i++)
            {
                string flag = args[i];
                switch (flag)
                {
                    case "--chunks":
                        var dims = RequireArg(args, ++i, flag).ToLowerInvariant().Split('x');
                        if (dims.Length != 2 ||
                            !int.TryParse(dims[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int cw) ||
                            !int.TryParse(dims[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int ch))
                            throw new ArgumentException($"Invalid --chunks value. Expected WxH (e.g. 8x4).");
                        settings.WidthChunks = cw;
                        settings.HeightChunks = ch;
                        break;

                    case "--out":
                        outWbox = RequireArg(args, ++i, flag);
                        break;

                    case "--preview":
                        outPreview = RequireArg(args, ++i, flag);
                        break;

                    case "--lon":
                        settings.CenterLongitudeDeg = double.Parse(RequireArg(args, ++i, flag), CultureInfo.InvariantCulture);
                        break;

                    case "--crop":
                        var parts = RequireArg(args, ++i, flag).Split(',');
                        if (parts.Length != 4)
                            throw new ArgumentException("Invalid --crop value. Expected minU,minV,maxU,maxV (0..1).");
                        settings.CropMinU = double.Parse(parts[0], CultureInfo.InvariantCulture);
                        settings.CropMinV = double.Parse(parts[1], CultureInfo.InvariantCulture);
                        settings.CropMaxU = double.Parse(parts[2], CultureInfo.InvariantCulture);
                        settings.CropMaxV = double.Parse(parts[3], CultureInfo.InvariantCulture);
                        break;

                    case "--thematic":
                        settings.EnableThematicBiomes = true;
                        break;

                    case "--river-detail":
                        settings.RiverDetail = float.Parse(RequireArg(args, ++i, flag), CultureInfo.InvariantCulture);
                        break;

                    case "--sea-level":
                        settings.SeaLevelOffsetKm = double.Parse(RequireArg(args, ++i, flag), CultureInfo.InvariantCulture);
                        break;

                    case "--season":
                        string s = RequireArg(args, ++i, flag).ToLowerInvariant();
                        settings.Season = s switch
                        {
                            "year" => SeasonKind.Year,
                            "jan" or "january" => SeasonKind.January,
                            "jul" or "july" => SeasonKind.July,
                            _ => throw new ArgumentException($"Invalid season '{s}'. Use year, jan, or jul.")
                        };
                        break;

                    case "--seed":
                        settings.Seed = int.Parse(RequireArg(args, ++i, flag), CultureInfo.InvariantCulture);
                        break;

                    case "--name":
                        settings.WorldName = RequireArg(args, ++i, flag);
                        break;

                    default:
                        throw new ArgumentException($"Unknown option: {flag}");
                }
            }

            if (string.IsNullOrWhiteSpace(outWbox))
                throw new ArgumentException("Missing required --out <file.wbox> argument.");

            var progress = new Progress<ImportProgress>(p =>
                Console.WriteLine($"[{Math.Round(p.Fraction * 100),3}%] {p.Stage}"));

            var blueprint = WorldOrogenImporter.BuildBlueprint(path, settings, progress);
            byte[] wboxBytes = WboxSerializer.SerializeToWboxBytes(blueprint);

            string? wboxDir = Path.GetDirectoryName(Path.GetFullPath(outWbox));
            if (!string.IsNullOrEmpty(wboxDir)) Directory.CreateDirectory(wboxDir);
            File.WriteAllBytes(outWbox, wboxBytes);
            Console.WriteLine($"Saved .wbox    : {outWbox} ({wboxBytes.Length:N0} bytes)");

            if (!string.IsNullOrWhiteSpace(outPreview))
            {
                byte[] previewPng = PreviewRenderer.RenderPng(blueprint);
                string? prevDir = Path.GetDirectoryName(Path.GetFullPath(outPreview));
                if (!string.IsNullOrEmpty(prevDir)) Directory.CreateDirectory(prevDir);
                File.WriteAllBytes(outPreview, previewPng);
                Console.WriteLine($"Saved preview  : {outPreview} ({previewPng.Length:N0} bytes)");
            }

            var st = blueprint.Stats;
            Console.WriteLine("\n=== Blueprint Summary ===");
            Console.WriteLine($"Size           : {blueprint.WidthChunks}x{blueprint.HeightChunks} chunks ({blueprint.WidthTiles}x{blueprint.HeightTiles} tiles)");
            Console.WriteLine($"Land / Ocean   : {st.LandTiles:N0} / {st.OceanTiles:N0} tiles");
            Console.WriteLine($"Rivers / Lakes : {st.RiverTiles:N0} / {st.LakeTiles:N0} tiles");
            Console.WriteLine($"Frozen tiles   : {st.FrozenTiles:N0}");
            Console.WriteLine($"Minerals       : {st.MineralCount:N0} ({string.Join(", ", st.MineralCounts.Select(kv => $"{kv.Key}={kv.Value}"))})");
            Console.WriteLine($"Volcanic       : {st.VolcanicCount:N0}");
            Console.WriteLine($"Flora / Fauna  : {st.FloraCount:N0} / {st.WildlifeCount:N0}");
            Console.WriteLine($"Active layers  : {string.Join(" | ", st.ActiveLayersSummary)}");
            if (st.IgnoredLayersSummary.Count > 0)
                Console.WriteLine($"Ignored layers : {string.Join(" | ", st.IgnoredLayersSummary)}");
            foreach (string w in st.Warnings)
                Console.WriteLine($"[Warning] {w}");

            return 0;
        }

        private static string RequireArg(string[] args, int idx, string flag)
        {
            if (idx >= args.Length)
                throw new ArgumentException($"Option {flag} expects a value.");
            return args[idx];
        }

        private static int UnknownCommand(string cmd)
        {
            Console.Error.WriteLine($"Unknown command: {cmd}");
            PrintUsage();
            return 1;
        }

        private static void PrintUsage()
        {
            Console.WriteLine("WorldOrogenCli — Offline World Orogen to WorldBox (.wbox) converter");
            Console.WriteLine();
            Console.WriteLine("Usage:");
            Console.WriteLine("  WorldOrogenCli inspect <folder|export.zip|layer.png>");
            Console.WriteLine("  WorldOrogenCli convert <folder|export.zip|layer.png> --chunks WxH --out map.wbox [options]");
            Console.WriteLine();
            Console.WriteLine("Options:");
            Console.WriteLine("  --preview <file.png>     Write a 2D WorldBox-palette preview PNG");
            Console.WriteLine("  --lon <deg>              Center longitude wrap (-180..+180)");
            Console.WriteLine("  --crop u0,v0,u1,v1       Normalized crop box (0..1)");
            Console.WriteLine("  --thematic               Enable special/thematic biomes");
            Console.WriteLine("  --river-detail <0..1>    River preservation threshold (default 0.5)");
            Console.WriteLine("  --sea-level <km>         Sea level offset in km (default 0)");
            Console.WriteLine("  --season year|jan|jul    Preferred season for seasonal layers");
            Console.WriteLine("  --seed <int>             Deterministic seed (default 42)");
            Console.WriteLine("  --name <text>            Override world name in mapStats");
        }
    }
}
