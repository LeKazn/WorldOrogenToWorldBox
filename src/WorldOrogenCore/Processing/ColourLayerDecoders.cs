using System;
using WorldOrogenCore.Discovery;

namespace WorldOrogenCore.Processing
{
    /// <summary>
    /// Decodes World Orogen Colour PNG layers (exact nearest-RGB palette matching for Köppen/Rocks/Metals
    /// and calibrated heuristics for Terrain ColourMap, Satellite, and Climate Colour fallbacks).
    /// </summary>
    public static class ColourLayerDecoders
    {
        public static byte DecodeKoppenRgb(byte r, byte g, byte b)
        {
            int bestIdx = 0;
            int bestDist = int.MaxValue;
            var classes = OrogenLayerCatalog.KoppenClasses;
            for (int i = 0; i < classes.Length; i++)
            {
                int dr = r - classes[i].R;
                int dg = g - classes[i].G;
                int db = b - classes[i].B;
                int dist = dr * dr + dg * dg + db * db;
                if (dist < bestDist)
                {
                    bestDist = dist;
                    bestIdx = i;
                    if (dist == 0) break;
                }
            }
            return (byte)bestIdx;
        }

        public static byte DecodeRockRgb(byte r, byte g, byte b)
        {
            int bestIdx = 0;
            int bestDist = int.MaxValue;
            var rocks = OrogenLayerCatalog.RockTypes;
            for (int i = 0; i < rocks.Length; i++)
            {
                int dr = r - rocks[i].R;
                int dg = g - rocks[i].G;
                int db = b - rocks[i].B;
                int dist = dr * dr + dg * dg + db * db;
                if (dist < bestDist)
                {
                    bestDist = dist;
                    bestIdx = i;
                    if (dist == 0) break;
                }
            }
            return (byte)bestIdx;
        }

        /// <summary>
        /// Decodes a pixel from a combined Colour deposits map to its closest metal index (1-based) and richness 0..1.
        /// Returns 0 if pixel is neutral/background/low-saturation terrain.
        /// </summary>
        public static (byte MetalIndex1Based, float Richness01) DecodeDepositRgb(byte r, byte g, byte b, byte a)
        {
            if (a < 20) return (0, 0f);
            int max = Math.Max(r, Math.Max(g, b));
            int min = Math.Min(r, Math.Min(g, b));
            int sat = max - min;
            if (sat < 35 && max < 180) return (0, 0f);

            int bestIdx = -1;
            int bestDist = int.MaxValue;
            var metals = OrogenLayerCatalog.Metals;
            for (int i = 0; i < metals.Length; i++)
            {
                int dr = r - metals[i].R;
                int dg = g - metals[i].G;
                int db = b - metals[i].B;
                int dist = dr * dr + dg * dg + db * db;
                if (dist < bestDist)
                {
                    bestDist = dist;
                    bestIdx = i;
                }
            }

            if (bestIdx < 0 || bestDist > 6000) return (0, 0f);
            float richness = Math.Min(1f, Math.Max(0f, (1f - bestDist / 6000f) * (a / 255f)));
            return ((byte)(bestIdx + 1), richness);
        }

        /// <summary>
        /// Heuristic decoder for World Orogen Terrain ColourMap when no Data heightmap exists.
        /// </summary>
        public static (bool IsLand, float ApproxElevationKm, bool IsRiverOrLake) DecodeColorMapPixel(byte r, byte g, byte b)
        {
            float lum = (0.2126f * r + 0.7152f * g + 0.0722f * b) / 255f;

            // World Orogen river line blue: rgb(30, 90, 210)
            if (ColorDistSq(r, g, b, 30, 90, 210) < 2800)
                return (true, 0.25f, true);

            // Ocean blues: blue channel clearly dominates red and green
            if (b > r + 18 && b > g + 6)
            {
                float depth = -0.2f - (1f - lum) * 7.5f;
                return (false, depth, false);
            }

            // High snow/ice peaks
            if (lum > 0.84f && Math.Abs(r - g) < 18 && Math.Abs(g - b) < 18)
                return (true, 5.0f + (lum - 0.84f) * 15f, false);

            // Greens -> lowlands (0.05..1.2 km)
            if (g >= r && g > b + 8)
            {
                float elev = 0.08f + Math.Max(0f, Math.Min(1f, (lum - 0.22f) / 0.55f)) * 1.15f;
                return (true, elev, false);
            }

            // Browns / tans / ochre -> uplands to mountains
            if (r >= g && g >= b)
            {
                float elev = lum > 0.62f ? 0.5f + (lum - 0.62f) * 2.5f : 1.4f + (0.62f - lum) * 4.5f;
                return (true, Math.Max(0.1f, Math.Min(4.8f, elev)), false);
            }

            // Neutral greys -> mountains/rock
            float rockElev = 2.6f + Math.Max(0f, Math.Min(1f, (lum - 0.35f) / 0.5f)) * 2.4f;
            return (true, rockElev, false);
        }

        /// <summary>
        /// Calibrated decoder for World Orogen Satellite RGB based on sat-style.js RAMP_FAMILIES.
        /// </summary>
        public static (bool IsLand, float Greenness01, float Aridity01, float Snow01) DecodeSatellitePixel(byte r, byte g, byte b)
        {
            float lum = (0.2126f * r + 0.7152f * g + 0.0722f * b) / 255f;
            int max = Math.Max(r, Math.Max(g, b));
            int min = Math.Min(r, Math.Min(g, b));
            float sat = max > 0 ? (max - min) / (float)max : 0f;

            // Ocean: clearly blue-dominated
            if (b > r + 15 && b > g + 5 && b > 55)
                return (false, 0f, 0f, 0f);

            // Polar ice/snow: very bright low saturation
            if (lum > 0.78f && sat < 0.22f)
                return (true, 0f, 0f, Math.Min(1f, (lum - 0.72f) / 0.25f));

            // Greenness from excess green over red and blue
            float greenness = Math.Max(0f, Math.Min(1f, ((g - 0.5f * (r + b)) / 65f) + (g > r + 4 && g > b + 4 ? 0.3f : 0f)));

            // Aridity from bright warm desert sand / tan (e.g. [230,204,150] or [202,156,104])
            float warmth = (r - b) / 140f;
            float aridity = Math.Max(0f, Math.Min(1f, warmth * 0.8f + (r >= g && g > b ? 0.35f : 0f) - greenness * 0.75f));

            return (true, greenness, aridity, 0f);
        }

        /// <summary>
        /// Decodes a river/lake pixel from World Orogen's transparent rivers layer (finish-view.js REGIME_STYLE).
        /// </summary>
        public static (bool IsWater, bool IsPermanent, bool IsSeasonal, bool IsLakeColor) ClassifyRiverPixel(byte r, byte g, byte b, byte a)
        {
            if (a < 20) return (false, false, false, false);

            // World Orogen REGIME_STYLE colours:
            // Permanent river: (30, 90, 210)
            // Yearly flood season: (190, 50, 180)
            // Seasonal: (0, 200, 225)
            // Dry most of year: (185, 105, 30)
            if (ColorDistSq(r, g, b, 30, 90, 210) < 4200)
                return (true, true, false, false);
            if (ColorDistSq(r, g, b, 190, 50, 180) < 4200)
                return (true, true, false, false);
            if (ColorDistSq(r, g, b, 0, 200, 225) < 4200)
                return (true, false, true, false);
            if (ColorDistSq(r, g, b, 185, 105, 30) < 3500)
                return (true, false, true, false);

            // Lake pixels are typically opaque lighter blue-teal Terrain water colors.
            if (a >= 240 && b >= r + 15 && b >= g)
                return (true, true, false, true);

            // Any other strongly opaque pixel on the transparent rivers overlay is treated as water.
            if (a >= 160 && b > r)
                return (true, true, false, a >= 245);

            return (true, true, false, false);
        }

        /// <summary>
        /// Simple fallback to approximate ice/snow cover from a Colour ice PNG when Data files are absent.
        /// </summary>
        public static float DecodeIceColourFraction(byte r, byte g, byte b, byte a)
        {
            if (a < 16) return 0f;
            float lum = (0.2126f * r + 0.7152f * g + 0.0722f * b) / 255f;
            // Bright whites and cyan-whites represent snow/ice.
            if (lum < 0.65f) return 0f;
            if (r > g + 35 && r > b + 35) return 0f;
            return Math.Min(1f, Math.Max(0f, (lum - 0.65f) / 0.3f)) * (a / 255f);
        }

        private static int ColorDistSq(int r1, int g1, int b1, int r2, int g2, int b2)
        {
            int dr = r1 - r2;
            int dg = g1 - g2;
            int db = b1 - b2;
            return dr * dr + dg * dg + db * db;
        }
    }
}
