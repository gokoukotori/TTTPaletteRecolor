using System;
using System.Collections.Generic;
using UnityEngine;

namespace TTTPaletteRecolor
{
    public static class PaletteColors
    {
        public const int MaxColors = 8;
        private const int SampleLimit = 65536;
        private const float NeutralChroma = 0.024f;

        public struct SourceColor
        {
            public Color Color;
            public float Share;
        }

        public sealed class Candidate
        {
            public string Name;
            public Color[] Colors;
            public Color[] Palette;
        }

        private struct Sample
        {
            public Vector3 Lab;
            public Vector3 Key;
            public float Weight;
        }

        public static SourceColor[] Extract(Color32[] srgbPixels, int width, int height) =>
            Extract(srgbPixels, width, height, null);

        internal static SourceColor[] Extract(Color32[] srgbPixels, int width, int height, byte[] coverage)
        {
            if (srgbPixels == null || width <= 0 || height <= 0 || (long)width * height != srgbPixels.Length ||
                (coverage != null && coverage.Length != srgbPixels.Length))
                return Array.Empty<SourceColor>();

            var samples = GatherSamples(srgbPixels, width, height, coverage, out float totalWeight);
            if (samples.Length == 0)
                return Array.Empty<SourceColor>();

            var centers = new Vector3[MaxColors];
            var labs = new Vector3[MaxColors];
            var weights = new float[MaxColors];
            centers[0] = samples[0].Key;
            for (int i = 1, best = 0; i < samples.Length; i++)
            {
                if (samples[i].Weight <= samples[best].Weight)
                    continue;

                best = i;
                centers[0] = samples[i].Key;
            }

            int count = 1;
            while (true)
            {
                FitCenters(samples, centers, count, labs, weights);
                if (count == MaxColors)
                    break;

                int seed = -1;
                float bestScore = 0f;
                for (int i = 0; i < samples.Length; i++)
                {
                    Sample sample = samples[i];
                    ClosestCenter(sample.Key, centers, count, out float distanceSquared);
                    if (distanceSquared < 0.0036f)
                        continue;

                    // Let small but coherent accents compete with the dominant areas.
                    float score = distanceSquared * Mathf.Sqrt(sample.Weight);
                    if (score <= bestScore)
                        continue;

                    seed = i;
                    bestScore = score;
                }

                if (seed < 0)
                    break;

                centers[count++] = samples[seed].Key;
            }

            var result = new List<SourceColor>(count);
            for (int i = 0; i < count; i++)
            {
                float share = weights[i] / totalWeight;
                if (share < 0.003f)
                    continue;

                result.Add(new SourceColor { Color = ToSrgb(labs[i]), Share = share });
            }

            result.Sort((left, right) => right.Share.CompareTo(left.Share));
            return result.ToArray();
        }

        private static Sample[] GatherSamples(Color32[] pixels, int width, int height, byte[] coverage, out float totalWeight)
        {
            // Accumulate in gamma-RGB bins, then convert the mean of each bin to OKLab.
            var bins = new Dictionary<int, Vector4>();
            // Masked snapshots are already small. Scan all covered texels so islands between sample points are included.
            float downscale = Mathf.Min(1f, Mathf.Sqrt(SampleLimit / (float)pixels.Length));
            int columns = coverage != null ? width : Mathf.Clamp(Mathf.RoundToInt(width * downscale), 1, Mathf.Min(width, SampleLimit));
            int rows = coverage != null ? height : Mathf.Clamp(Mathf.RoundToInt(height * downscale), 1, Mathf.Min(height, SampleLimit / columns));
            totalWeight = 0f;
            for (int row = 0; row < rows; row++)
            {
                int y = (int)(((2L * row + 1) * height) / (2L * rows));
                for (int column = 0; column < columns; column++)
                {
                    int x = (int)(((2L * column + 1) * width) / (2L * columns));
                    int pixelIndex = y * width + x;
                    if (coverage != null && coverage[pixelIndex] == 0)
                        continue;
                    Color32 pixel = pixels[pixelIndex];
                    if (pixel.a < 13)
                        continue;

                    float weight = pixel.a / 255f;
                    int index = ((pixel.r >> 3) << 10) | ((pixel.g >> 3) << 5) | (pixel.b >> 3);
                    bins.TryGetValue(index, out Vector4 bin);
                    bins[index] = bin + new Vector4(pixel.r, pixel.g, pixel.b, 1f) * weight;
                    totalWeight += weight;
                }
            }

            var samples = new Sample[bins.Count];
            int position = 0;
            foreach (Vector4 bin in bins.Values)
            {
                float scale = 1f / (255f * bin.w);
                Vector3 lab = ToLab(new Color(bin.x * scale, bin.y * scale, bin.z * scale));
                samples[position++] = new Sample { Lab = lab, Key = ShadeKey(lab), Weight = bin.w };
            }
            return samples;
        }

        private static void FitCenters(Sample[] samples, Vector3[] centers, int count, Vector3[] labs, float[] weights)
        {
            var keys = new Vector3[count];
            for (int iteration = 0; iteration < 8; iteration++)
            {
                Array.Clear(labs, 0, count);
                Array.Clear(weights, 0, count);
                Array.Clear(keys, 0, count);
                foreach (Sample sample in samples)
                {
                    int nearest = ClosestCenter(sample.Key, centers, count, out _);
                    labs[nearest] += sample.Lab * sample.Weight;
                    keys[nearest] += sample.Key * sample.Weight;
                    weights[nearest] += sample.Weight;
                }

                for (int i = 0; i < count; i++)
                {
                    if (weights[i] == 0f)
                        continue;

                    centers[i] = keys[i] / weights[i];
                    labs[i] /= weights[i];
                }
            }
        }

        private static int ClosestCenter(Vector3 key, Vector3[] centers, int count, out float distanceSquared)
        {
            int nearest = 0;
            distanceSquared = (key - centers[0]).sqrMagnitude;
            for (int i = 1; i < count; i++)
            {
                float distance = (key - centers[i]).sqrMagnitude;
                if (distance >= distanceSquared)
                    continue;

                distanceSquared = distance;
                nearest = i;
            }
            return nearest;
        }

        // The shader uses the same coordinates to avoid treating a fabric's shadows as unrelated colors.
        private static Vector3 ShadeKey(Vector3 lab)
        {
            float scale = 0.55f / ChromaScale(lab.x);
            return new Vector3(lab.x * 0.4f, lab.y * scale, lab.z * scale);
        }

        private static float ChromaScale(float lightness)
        {
            return Mathf.Sqrt(lightness * lightness + 0.04f);
        }

        public static Candidate[] Suggest(Color baseColor, SourceColor[] sources)
        {
            if (sources == null || sources.Length == 0)
                return Array.Empty<Candidate>();

            var tones = new Vector3[sources.Length];
            int dominant = 0;
            int chromatic = -1;
            for (int i = 0; i < sources.Length; i++)
            {
                tones[i] = ToLch(ToLab(sources[i].Color));
                if (sources[i].Share > sources[dominant].Share)
                    dominant = i;
                if (!IsNeutral(tones[i]) && (chromatic < 0 || sources[i].Share > sources[chromatic].Share))
                    chromatic = i;
            }

            int primary = chromatic >= 0 ? chromatic : dominant;
            int secondary = FindAccent(sources, tones, primary, -1, false);
            int detail = -1;
            if (secondary >= 0)
                detail = FindAccent(sources, tones, primary, secondary, false);
            else
            {
                // A white or gray trim can carry an accent when the colored areas form a single hue family.
                secondary = FindAccent(sources, tones, primary, -1, true);
                if (secondary >= 0 && chromatic < 0)
                    detail = FindAccent(sources, tones, primary, secondary, true);
            }

            Vector3 basis = ToLch(ToLab(baseColor));
            if (IsNeutral(basis))
                basis.z = chromatic >= 0 ? tones[chromatic].z : 250f;

            var result = new List<Candidate>();
            var original = Array.ConvertAll(sources, source => source.Color);
            var anchors = new[] { primary, secondary, detail };
            AddHarmony("トライアド", 120f, -120f);
            AddHarmony("類似色", 30f, -30f);
            AddHarmony("補色", 180f, 180f);
            AddHarmony("分裂補色", 150f, -150f);

            float chroma = Mathf.Clamp(basis.y, 0.035f, 0.22f);
            float monoLightness = basis.x > 0.69f ? basis.x - 0.20f : basis.x + 0.16f;
            Add("単色階調", new[]
            {
                Tone(monoLightness, chroma * 0.72f, basis.z),
                Tone(monoLightness + 0.15f, chroma * 0.55f, basis.z),
                Tone(monoLightness - 0.18f, chroma * 0.85f, basis.z)
            });
            Add("パステル", new[]
            {
                Tone(0.85f, 0.065f, basis.z),
                Tone(0.94f, 0.035f, basis.z + 18f),
                Tone(0.77f, 0.09f, basis.z - 45f)
            });
            Add("暗色調", new[]
            {
                Tone(0.37f, chroma * 0.9f, basis.z),
                Tone(0.53f, chroma * 0.65f, basis.z - 18f),
                Tone(0.68f, chroma, basis.z + 160f)
            });
            Add("モノトーン＋差し色", new[]
            {
                Tone(0.48f, 0.006f, basis.z),
                secondary >= 0 && detail < 0 ? baseColor : Tone(0.89f, 0.004f, basis.z),
                baseColor
            });
            if (secondary < 0)
                Add("指定色", new[] { baseColor, baseColor, baseColor });
            return result.ToArray();

            void AddHarmony(string name, float pairOffset, float detailOffset)
            {
                // Keep the relative direction of the hue contrasts where both source hues are defined.
                if (secondary >= 0 && !IsNeutral(tones[secondary]))
                {
                    float shift = Mathf.DeltaAngle(tones[primary].z, tones[secondary].z);
                    float direct = Mathf.Abs(Mathf.DeltaAngle(shift, pairOffset));
                    float reversed = Mathf.Abs(Mathf.DeltaAngle(shift, detailOffset));
                    if (detail >= 0 && !IsNeutral(tones[detail]))
                    {
                        shift = Mathf.DeltaAngle(tones[primary].z, tones[detail].z);
                        direct += Mathf.Abs(Mathf.DeltaAngle(shift, detailOffset));
                        reversed += Mathf.Abs(Mathf.DeltaAngle(shift, pairOffset));
                    }
                    if (reversed < direct)
                        (pairOffset, detailOffset) = (detailOffset, pairOffset);
                }

                Color pair = HarmonyTone(basis, pairOffset, 0.11f, tones, primary, secondary);
                Color accent = HarmonyTone(basis, detailOffset, -0.08f, tones, primary, detail);
                if (secondary < 0)
                    Add(name + "（単色）", new[] { pair, baseColor, accent });
                else
                    Add(name, new[] { baseColor, pair, accent });
            }

            void Add(string name, Color[] palette)
            {
                var colors = BuildMapping(original, tones, anchors, palette);
                if (!MappingsDiffer(colors, original))
                    return;
                foreach (Candidate candidate in result)
                {
                    if (!MappingsDiffer(colors, candidate.Colors))
                        return;
                }
                result.Add(new Candidate { Name = name, Colors = colors, Palette = palette });
            }
        }

        internal static Candidate AssignPalette(SourceColor[] sources, Color[] palette)
        {
            var original = Array.ConvertAll(sources, source => source.Color);
            var tones = Array.ConvertAll(original, color => ToLch(ToLab(color)));
            var anchors = FindPaletteAnchors(sources, tones);
            return new Candidate { Palette = palette, Colors = BuildMapping(original, tones, anchors, palette) };
        }

        internal static Color[] OriginalPalette(SourceColor[] sources)
        {
            if (sources.Length == 0) return Array.Empty<Color>();

            var tones = Array.ConvertAll(sources, source => ToLch(ToLab(source.Color)));
            var anchors = FindPaletteAnchors(sources, tones);
            var primary = sources[anchors[0]].Color;
            return Array.ConvertAll(anchors, index => index >= 0 ? sources[index].Color : primary);
        }

        private static int[] FindPaletteAnchors(SourceColor[] sources, Vector3[] tones)
        {
            var anchors = new[] { 0, -1, -1, -1 };
            for (int i = 1; i < sources.Length; i++)
            {
                var current = anchors[0];
                if (IsNeutral(tones[current]) && !IsNeutral(tones[i]) ||
                    IsNeutral(tones[current]) == IsNeutral(tones[i]) && sources[i].Share > sources[current].Share)
                    anchors[0] = i;
            }

            for (int role = 1; role < anchors.Length; role++)
            {
                anchors[role] = FindAccent(sources, tones, anchors, false);
                if (anchors[role] < 0)
                    anchors[role] = FindAccent(sources, tones, anchors, true);
            }

            return anchors;
        }

        private static int FindAccent(SourceColor[] sources, Vector3[] tones, int primary, int secondary, bool neutral) =>
            FindAccent(sources, tones, new[] { primary, secondary }, neutral);

        private static int FindAccent(SourceColor[] sources, Vector3[] tones, int[] anchors, bool neutral)
        {
            int best = -1;
            float bestScore = 0f;
            for (int i = 0; i < tones.Length; i++)
            {
                if (Array.IndexOf(anchors, i) >= 0 || IsNeutral(tones[i]) != neutral)
                    continue;

                float distance = float.PositiveInfinity;
                foreach (var anchor in anchors)
                    if (anchor >= 0)
                        distance = Mathf.Min(distance, RoleDistance(tones[i], tones[anchor], neutral));
                if (distance < (neutral ? 0.14f : 0.065f))
                    continue;

                float score = distance * Mathf.Sqrt(sources[i].Share);
                if (score <= bestScore)
                    continue;

                best = i;
                bestScore = score;
            }
            return best;
        }

        private static Color[] BuildMapping(Color[] original, Vector3[] tones, int[] anchors, Color[] palette)
        {
            var colors = (Color[])original.Clone();
            for (int i = 0; i < original.Length; i++)
            {
                int role = Array.IndexOf(anchors, i);
                if (role >= 0)
                {
                    colors[i] = palette[role];
                    continue;
                }
                if (IsNeutral(tones[i]))
                    continue;

                float bestDistance = float.PositiveInfinity;
                for (int j = 0; j < anchors.Length; j++)
                {
                    int anchor = anchors[j];
                    if (anchor < 0 || IsNeutral(tones[anchor]))
                        continue;

                    float distance = RoleDistance(tones[i], tones[anchor], false);
                    if (distance >= bestDistance)
                        continue;

                    bestDistance = distance;
                    role = j;
                }

                if (role < 0)
                    continue;

                Vector3 sourceTone = tones[anchors[role]];
                Vector3 targetTone = ToLch(ToLab(palette[role]));
                float lightness = targetTone.x + (tones[i].x - sourceTone.x) * 0.8f;
                float chroma = targetTone.y * Mathf.Clamp(tones[i].y / sourceTone.y, 0.5f, 1.5f);
                colors[i] = Tone(lightness, chroma, targetTone.z);
            }
            return colors;
        }

        private static float RoleDistance(Vector3 a, Vector3 b, bool neutral)
        {
            if (neutral)
            {
                // Prefer trim that can be distinguished from the base by lightness, even when their chroma differs.
                return Mathf.Abs(a.x - b.x) + Mathf.Abs(a.y - b.y);
            }

            // Normalize chroma by lightness so a dark and a light sample of the same fabric stay together.
            float chromaA = a.y / ChromaScale(a.x);
            float chromaB = b.y / ChromaScale(b.x);
            float hueDistance = Mathf.DeltaAngle(a.z, b.z) * Mathf.Deg2Rad;
            float hueDifference = 2f * Mathf.Sqrt(chromaA * chromaB) * Mathf.Sin(hueDistance * 0.5f);
            float chromaDifference = (chromaA - chromaB) * 0.7f;
            return Mathf.Sqrt(chromaDifference * chromaDifference + hueDifference * hueDifference);
        }

        private static bool MappingsDiffer(Color[] first, Color[] second)
        {
            for (int i = 0; i < first.Length; i++)
            {
                if ((ToLab(first[i]) - ToLab(second[i])).sqrMagnitude > 0.0001f)
                    return true;
            }
            return false;
        }

        private static Color HarmonyTone(Vector3 basis, float offset, float lightnessOffset, Vector3[] tones, int primary, int index)
        {
            float sourceLightness = index >= 0 ? (tones[index].x - tones[primary].x) * 0.45f : 0f;
            float sourceChroma = index >= 0 ? tones[index].y : 0.10f;
            float lightness = Mathf.Clamp(basis.x + lightnessOffset + sourceLightness, 0.22f, 0.90f);
            float chroma = Mathf.Clamp((basis.y + sourceChroma) * 0.55f, 0.075f, 0.25f);
            return Tone(lightness, chroma, basis.z + offset);
        }

        internal static Color Tone(float lightness, float chroma, float hue)
        {
            float radians = hue * Mathf.Deg2Rad;
            return ToSrgb(new Vector3(Mathf.Clamp01(lightness), chroma * Mathf.Cos(radians), chroma * Mathf.Sin(radians)));
        }

        internal static bool IsNeutral(Vector3 tone) => tone.y < NeutralChroma;

        // OKLab matrices from Björn Ottosson: https://bottosson.github.io/posts/oklab/
        public static Vector3 ToLab(Color srgb)
        {
            float r = ToLinear(srgb.r), g = ToLinear(srgb.g), b = ToLinear(srgb.b);
            float l = Cbrt(0.4122214708f * r + 0.5363325363f * g + 0.0514459929f * b);
            float m = Cbrt(0.2119034982f * r + 0.6806995451f * g + 0.1073969566f * b);
            float s = Cbrt(0.0883024619f * r + 0.2817188376f * g + 0.6299787005f * b);
            return new Vector3(
                0.2104542553f * l + 0.7936177850f * m - 0.0040720468f * s,
                1.9779984951f * l - 2.4285922050f * m + 0.4505937099f * s,
                0.0259040371f * l + 0.7827717662f * m - 0.8086757660f * s);
        }

        internal static Vector3 ToLch(Vector3 lab)
        {
            float chroma = Mathf.Sqrt(lab.y * lab.y + lab.z * lab.z);
            return new Vector3(lab.x, chroma, Mathf.Atan2(lab.z, lab.y) * Mathf.Rad2Deg);
        }

        private static Color ToSrgb(Vector3 lab)
        {
            Vector3 rgb = ToLinearRgb(lab);
            if (!InGamut(rgb))
            {
                // Keep the original lightness and hue while reducing only chroma.
                float lower = 0f, upper = 1f;
                for (int i = 0; i < 9; i++)
                {
                    float mid = (lower + upper) * 0.5f;
                    if (InGamut(ToLinearRgb(new Vector3(lab.x, lab.y * mid, lab.z * mid))))
                        lower = mid;
                    else
                        upper = mid;
                }
                rgb = ToLinearRgb(new Vector3(lab.x, lab.y * lower, lab.z * lower));
            }
            return new Color(ToGamma(rgb.x), ToGamma(rgb.y), ToGamma(rgb.z), 1f);
        }

        private static Vector3 ToLinearRgb(Vector3 lab)
        {
            float l = lab.x + 0.3963377774f * lab.y + 0.2158037573f * lab.z;
            float m = lab.x - 0.1055613458f * lab.y - 0.0638541728f * lab.z;
            float s = lab.x - 0.0894841775f * lab.y - 1.2914855480f * lab.z;
            l = l * l * l;
            m = m * m * m;
            s = s * s * s;
            return new Vector3(
                4.0767416621f * l - 3.3077115913f * m + 0.2309699292f * s,
                -1.2684380046f * l + 2.6097574011f * m - 0.3413193965f * s,
                -0.0041960863f * l - 0.7034186147f * m + 1.7076147010f * s);
        }

        private static bool InGamut(Vector3 rgb)
        {
            const float tolerance = 0.000001f;
            return rgb.x >= -tolerance && rgb.x <= 1f + tolerance
                && rgb.y >= -tolerance && rgb.y <= 1f + tolerance
                && rgb.z >= -tolerance && rgb.z <= 1f + tolerance;
        }

        private static float Cbrt(float value) => Mathf.Pow(Mathf.Max(value, 0f), 1f / 3f);

        private static float ToLinear(float value)
        {
            value = Mathf.Clamp01(value);
            return value <= 0.04045f ? value / 12.92f : Mathf.Pow((value + 0.055f) / 1.055f, 2.4f);
        }

        private static float ToGamma(float value)
        {
            value = Mathf.Clamp01(value);
            return value <= 0.0031308f ? 12.92f * value : 1.055f * Mathf.Pow(value, 1f / 2.4f) - 0.055f;
        }
    }
}
