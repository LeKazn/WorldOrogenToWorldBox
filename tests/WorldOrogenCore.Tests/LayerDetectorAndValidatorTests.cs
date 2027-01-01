using System;
using System.IO;
using System.IO.Compression;
using WorldOrogenCore.Discovery;
using WorldOrogenCore.IO;
using WorldOrogenCore.Processing;
using Xunit;

namespace WorldOrogenCore.Tests
{
    public class LayerDetectorAndValidatorTests
    {
        [Fact]
        public void ZipWithReadme_PrefersDataAndDetectsSeasonsAndIgnoredLayers()
        {
            string zipPath = CreateTempZip(z =>
            {
                AddTextEntry(z, "README.txt",
                    "World Orogen export\n" +
                    "Projection: Equirectangular\n" +
                    "Size: 256 × 128 px\n" +
                    "Hillshade on the colour maps: on\n\n" +
                    "Files\n-----\n" +
                    "orogen-evolution-seed-500Myr-heightmap.png\n" +
                    "    Heightmap with sea floor — 16-bit greyscale PNG — km (sea level at 55 %): 0 = -11, 65535 = 9, linear\n");

                byte[] gray16 = PngEncoder.EncodeGray16(256, 128, new ushort[256 * 128]);
                byte[] gray8 = PngEncoder.EncodeGray8(256, 128, new byte[256 * 128]);
                byte[] rgb = PngEncoder.EncodeRgb8(256, 128, new byte[256 * 128 * 3]);

                AddBytesEntry(z, "orogen-evolution-seed-500Myr-heightmap.png", gray16);
                AddBytesEntry(z, "orogen-evolution-seed-500Myr-colormap.png", rgb);
                AddBytesEntry(z, "orogen-evolution-seed-500Myr-koppen.png", rgb);
                AddBytesEntry(z, "orogen-evolution-seed-500Myr-koppen-index-data.png", gray8);
                AddBytesEntry(z, "orogen-evolution-seed-500Myr-temperature-jan-data.png", gray16);
                AddBytesEntry(z, "orogen-evolution-seed-500Myr-temperature-year-data.png", gray16);
                AddBytesEntry(z, "orogen-evolution-seed-500Myr-temperature-jul-data.png", gray16);
                AddBytesEntry(z, "orogen-evolution-seed-500Myr-deposits-gold-data.png", gray8);
                AddBytesEntry(z, "orogen-evolution-seed-500Myr-farmLand.png", rgb);
                AddBytesEntry(z, "orogen-evolution-seed-500Myr-wind-year.png", rgb);
                AddBytesEntry(z, "orogen-evolution-seed-500Myr-clouds-year.png", rgb);
            });

            try
            {
                var manifest = WorldOrogenImporter.Inspect(zipPath);
                var validation = EquirectangularValidator.ValidateManifest(manifest);

                Assert.True(validation.IsValid);
                Assert.False(validation.HasWarnings);
                Assert.Equal(256, manifest.PrimaryWidth);
                Assert.Equal(128, manifest.PrimaryHeight);
                Assert.Equal(SeasonKind.Year, manifest.PreferredSeason);
                Assert.Contains(SeasonKind.January, manifest.AvailableSeasons);
                Assert.Contains(SeasonKind.July, manifest.AvailableSeasons);

                Assert.Equal(LayerVariant.Data8Bit, manifest.PickBest(LayerKind.Koppen, SeasonKind.Year)?.Variant);
                Assert.Equal(SeasonKind.Year, manifest.PickBest(LayerKind.Temperature, SeasonKind.Year)?.Season);
                Assert.Single(manifest.PickAllDepositMasks());
                Assert.Equal(3, System.Linq.Enumerable.Count(manifest.IgnoredLayers));
            }
            finally
            {
                if (File.Exists(zipPath)) File.Delete(zipPath);
            }
        }

        [Fact]
        public void NonEquirectangularProjectionInReadme_IsRejected()
        {
            string zipPath = CreateTempZip(z =>
            {
                AddTextEntry(z, "README.txt", "Projection: Robinson\nSize: 256 × 128 px\n");
                AddBytesEntry(z, "heightmap.png", PngEncoder.EncodeGray16(256, 128, new ushort[256 * 128]));
            });

            try
            {
                var manifest = WorldOrogenImporter.Inspect(zipPath);
                var validation = EquirectangularValidator.ValidateManifest(manifest);
                Assert.False(validation.IsValid);
                Assert.Contains(validation.Issues, i => i.Code == "NonEquirectangularProjection");
            }
            finally
            {
                if (File.Exists(zipPath)) File.Delete(zipPath);
            }
        }

        [Fact]
        public void MissingReadmeWithNon2To1Aspect_WarnsButAllowsProceeding()
        {
            string dir = CreateTempDir();
            try
            {
                File.WriteAllBytes(Path.Combine(dir, "heightmap.png"), PngEncoder.EncodeGray16(200, 200, new ushort[200 * 200]));
                var manifest = WorldOrogenImporter.Inspect(dir);
                var validation = EquirectangularValidator.ValidateManifest(manifest);
                Assert.True(validation.IsValid);
                Assert.Contains(validation.Issues, i => i.Code == "AspectRatioNotEquirectangular" && i.Severity == ValidationSeverity.Warning);
            }
            finally
            {
                Directory.Delete(dir, true);
            }
        }

        [Theory]
        [InlineData("heightmap.png")]
        [InlineData("koppen.png")]
        [InlineData("landmask.png")]
        [InlineData("colormap.png")]
        [InlineData("rivers.png")]
        public void SinglePngExport_SucceedsWithOneRepresentableLayer(string fileName)
        {
            string dir = CreateTempDir();
            try
            {
                string path = Path.Combine(dir, fileName);
                byte[] bytes = fileName.Contains("heightmap")
                    ? PngEncoder.EncodeGray16(256, 128, new ushort[256 * 128])
                    : fileName.Contains("landmask")
                        ? PngEncoder.EncodeGray8(256, 128, new byte[256 * 128])
                        : PngEncoder.EncodeRgba8(256, 128, new byte[256 * 128 * 4]);
                File.WriteAllBytes(path, bytes);

                var manifest = WorldOrogenImporter.Inspect(path);
                var validation = EquirectangularValidator.ValidateTargetSize(manifest, 2, 1);
                Assert.True(validation.IsValid);

                var blueprint = WorldOrogenImporter.BuildBlueprint(path, new ImportSettings { WidthChunks = 2, HeightChunks = 1 });
                Assert.Equal(128, blueprint.WidthTiles);
                Assert.Equal(64, blueprint.HeightTiles);
            }
            finally
            {
                Directory.Delete(dir, true);
            }
        }

        [Fact]
        public void TargetSize_MustBeStrictlySmallerThanSource()
        {
            string dir = CreateTempDir();
            try
            {
                string path = Path.Combine(dir, "heightmap.png");
                File.WriteAllBytes(path, PngEncoder.EncodeGray16(256, 128, new ushort[256 * 128]));
                var manifest = WorldOrogenImporter.Inspect(path);

                // 4x2 chunks == 256x128 tiles == source size -> MUST fail strict < rule
                var eqResult = EquirectangularValidator.ValidateTargetSize(manifest, 4, 2);
                Assert.False(eqResult.IsValid);
                Assert.Contains(eqResult.Issues, i => i.Code == "TargetNotSmallerThanSource");

                // 2x1 chunks == 128x64 tiles < 256x128 -> valid
                var okResult = EquirectangularValidator.ValidateTargetSize(manifest, 2, 1);
                Assert.True(okResult.IsValid);
            }
            finally
            {
                Directory.Delete(dir, true);
            }
        }

        [Fact]
        public void RamEstimation_RecommendedMaxChunks_AndExtremeMapWarning()
        {
            Assert.True(EquirectangularValidator.EstimatePeakMemoryGb(64, 32) > 20.0);
            Assert.True(EquirectangularValidator.EstimatePeakMemoryGb(8, 4) < 3.0);

            Assert.Equal((63, 31), EquirectangularValidator.GetRecommendedMaxChunks(63, 31, 2.0));
            Assert.Equal((64, 32), EquirectangularValidator.GetRecommendedMaxChunks(127, 63, 2.0));
            Assert.Equal((31, 15), EquirectangularValidator.GetRecommendedMaxChunks(31, 15, 2.0));
            Assert.Equal((45, 45), EquirectangularValidator.GetRecommendedMaxChunks(127, 127, 1.0));

            // ExtremeMapWarning triggers above 2048 chunks while remaining non-blocking (warning only).
            var manifest = new DetectedExportManifest(
                "test",
                "test",
                null,
                new[] { new DetectedLayer("heightmap.png", "heightmap.png", LayerFamily.Relief, LayerKind.Heightmap, LayerVariant.Data16Bit, SeasonKind.None, 8192, 4096, 16, 0, 1024L, null, OrogenLayerCatalog.HeightmapScale) },
                Array.Empty<SeasonKind>(),
                SeasonKind.None,
                8192,
                4096,
                Array.Empty<string>());
            var res = EquirectangularValidator.ValidateTargetSize(manifest, 80, 40);
            Assert.True(res.IsValid);
            Assert.Contains(res.Issues, i => i.Code == "ExtremeMapWarning" && i.Severity == ValidationSeverity.Warning);
        }

        [Fact]
        public void WoodAndDepositFiltering_DetectsWoodAsRepresentableAndIgnoresNonWorldBoxDeposits()
        {
            string dir = CreateTempDir();
            try
            {
                byte[] gray8 = PngEncoder.EncodeGray8(128, 64, new byte[128 * 64]);
                File.WriteAllBytes(Path.Combine(dir, "orogen-heightmap-data.png"), PngEncoder.EncodeGray16(128, 64, new ushort[128 * 64]));
                File.WriteAllBytes(Path.Combine(dir, "orogen-age-fuel-wood-data.png"), gray8);
                File.WriteAllBytes(Path.Combine(dir, "orogen-deposits-platinum-data.png"), gray8);
                File.WriteAllBytes(Path.Combine(dir, "orogen-age-stone-obsidian-data.png"), gray8);
                File.WriteAllBytes(Path.Combine(dir, "orogen-deposits-salt-data.png"), gray8);
                File.WriteAllBytes(Path.Combine(dir, "orogen-deposits-oil-gas-data.png"), gray8);
                File.WriteAllBytes(Path.Combine(dir, "orogen-age-fuel-coal-data.png"), gray8);

                var manifest = WorldOrogenImporter.Inspect(dir);

                var wood = manifest.PickBest(LayerKind.WoodDeposit, SeasonKind.Year);
                Assert.NotNull(wood);
                Assert.True(wood!.IsRepresentable);
                Assert.Equal(LayerFamily.ClimateBiome, wood.Family);

                var masks = manifest.PickAllDepositMasks();
                Assert.Equal(2, masks.Count);
                Assert.Contains(masks, m => m.MetalKey == "platinum");
                Assert.Contains(masks, m => m.MetalKey == "age-stone-obsidian");

                var ignoredNames = System.Linq.Enumerable.ToList(
                    System.Linq.Enumerable.Select(
                        System.Linq.Enumerable.Where(manifest.AllLayers, l => l.Kind == LayerKind.IgnoredDeposit),
                        l => l.FileName));
                Assert.Contains("orogen-deposits-salt-data.png", ignoredNames);
                Assert.Contains("orogen-deposits-oil-gas-data.png", ignoredNames);
                Assert.Contains("orogen-age-fuel-coal-data.png", ignoredNames);
            }
            finally
            {
                Directory.Delete(dir, true);
            }
        }

        private static string CreateTempDir()
        {
            string dir = Path.Combine(Path.GetTempPath(), $"wo_test_{Guid.NewGuid():N}");
            Directory.CreateDirectory(dir);
            return dir;
        }

        private static string CreateTempZip(Action<ZipArchive> populate)
        {
            string path = Path.Combine(Path.GetTempPath(), $"wo_test_{Guid.NewGuid():N}.zip");
            using (var fs = File.Create(path))
            using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
            {
                populate(zip);
            }
            return path;
        }

        private static void AddTextEntry(ZipArchive zip, string name, string content)
        {
            var entry = zip.CreateEntry(name);
            using var writer = new StreamWriter(entry.Open());
            writer.Write(content);
        }

        private static void AddBytesEntry(ZipArchive zip, string name, byte[] bytes)
        {
            var entry = zip.CreateEntry(name);
            using var s = entry.Open();
            s.Write(bytes, 0, bytes.Length);
        }
    }
}
