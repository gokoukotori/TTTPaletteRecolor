using System;
using UnityEngine;

namespace TTTPaletteRecolor
{
    public static class PaletteColors
    {
        public const int MaxColors = 8;
        private const float NeutralChroma = 0.024f;
        private const float RelatedToneDistance = 0.03f;
        private const float MinimumVisiblePaletteChange = 0.02f;
        private const float ShadeToneDistance = 0.018f;
        private const float ShadeLightnessRange = 0.14f;
        private const float MinimumShadeBoundaryShare = 0.10f;
        private const float MinimumShadeAccentContrast = 0.06f;

        public struct SourceColor
        {
            public Color Color;
            public float Share;
        }

        internal sealed class Candidate
        {
            public Color[] Colors;
            public Color[] Palette;
        }

        private static float ChromaScale(float lightness)
        {
            return Mathf.Sqrt(lightness * lightness + 0.04f);
        }

        internal static Candidate AssignPalette(
            SourceColor[] sources, Color[] palette, float[,] boundaries, int[] roles, Color[] manualColors, float lightness)
        {
            int count = sources.Length;
            var sourceLabs = Array.ConvertAll(sources, source => ToLab(source.Color));
            var paletteLabs = Array.ConvertAll(palette, ToLab);
            var assignedLabs = new Vector3[count, palette.Length];
            var assignmentScores = new float[count, palette.Length];
            var fixedColors = Array.ConvertAll(sources, source => source.Color);
            var fixedLabs = (Vector3[])sourceLabs.Clone();
            var fixedChoices = new bool[count];
            int reservedColors = 0;
            float totalBoundary = 0f;
            float largestEditableShare = 0f;
            lightness = Mathf.Clamp01(lightness);

            for (int i = 0; i < count; i++)
                if ((roles?[i] ?? 0) == 0)
                    largestEditableShare = Mathf.Max(largestEditableShare, Mathf.Clamp01(sources[i].Share));

            for (int i = 0; i < count; i++)
            {
                int role = roles?[i] ?? 0;
                int paletteIndex = role switch { PaletteMapping.BaseRole => 0, 2 => 1, 3 => 2, PaletteMapping.DetailRole => 3, _ => -1 };
                if (paletteIndex >= 0 && paletteIndex < palette.Length)
                {
                    fixedColors[i] = palette[paletteIndex];
                    reservedColors |= 1 << paletteIndex;
                }
                else if (role == PaletteMapping.ManualRole && manualColors != null)
                {
                    fixedColors[i] = manualColors[i];
                }

                float share = Mathf.Clamp01(sources[i].Share);
                fixedChoices[i] = role != 0 || share == 0f;
                if (fixedChoices[i])
                {
                    fixedLabs[i] = EffectiveLab(sourceLabs[i], ToLab(fixedColors[i]), lightness);
                }
                float areaWeight = Mathf.Sqrt(share);
                float baseAreaGap = largestEditableShare > 0f ? 1f - share / largestEditableShare : 0f;

                float boundaryLength = 0f;
                float boundaryContrast = 0f;
                for (int other = 0; other < count; other++)
                {
                    if (other == i) continue;
                    float edge = boundaries?[Mathf.Min(i, other), Mathf.Max(i, other)] ?? 0f;
                    if (other > i) totalBoundary += edge;
                    boundaryLength += edge;
                    boundaryContrast += edge * Vector3.Distance(sourceLabs[i], sourceLabs[other]);
                }

                float distinctiveness = boundaryLength > 0f
                    ? Mathf.InverseLerp(0.025f, 0.16f, boundaryContrast / boundaryLength)
                    : 0f;
                for (int j = 0; j < palette.Length; j++)
                {
                    Vector3 target = EffectiveLab(sourceLabs[i], paletteLabs[j], lightness);
                    assignedLabs[i, j] = target;
                    float rolePreference = j switch
                    {
                        0 => 0.08f + 0.25f * areaWeight - 0.19f * baseAreaGap * baseAreaGap,
                        1 => 0.11f + 0.03f * distinctiveness,
                        2 => 0.085f * distinctiveness * (1f - 0.65f * share),
                        _ => 0.06f * distinctiveness * (1f - 0.65f * share)
                    };
                    Vector3 shift = target - sourceLabs[i];
                    float shiftCost = 0.18f * Mathf.Abs(shift.x) + 0.06f * shift.magnitude;
                    assignmentScores[i, j] = areaWeight * (rolePreference - shiftCost);
                }
            }

            var bestColors = new Color[count];
            var colors = new Color[count];
            var labs = new Vector3[count];
            float bestScore = float.NegativeInfinity;
            Search(0, reservedColors, 0f);
            if (palette.Length > 0)
            {
                var mappings = new PaletteMapping[count];
                for (int i = 0; i < count; i++)
                    mappings[i] = new PaletteMapping(sources[i].Color, bestColors[i], sources[i].Share, roles?[i] ?? 0);
                var withBase = ApplyAutomaticBase(mappings, palette[0]);
                if (withBase != mappings)
                    for (int i = 0; i < count; i++)
                        bestColors[i] = withBase[i].Target;
            }
            RecolorRelatedTones(sources, sourceLabs, bestColors, fixedChoices);
            AlignAutomaticShades(sources, sourceLabs, boundaries, fixedChoices, bestColors);
            return new Candidate { Palette = palette, Colors = bestColors };

            // Assign each swatch to at most one automatic color group. The keep-original
            // choice lets any group remain unedited and any palette slot remain unused.
            void Search(int index, int usedColors, float score)
            {
                if (index == count)
                {
                    if (score <= bestScore) return;
                    bestScore = score;
                    Array.Copy(colors, bestColors, count);
                    return;
                }

                Select(index, usedColors, score, fixedColors[index], fixedLabs[index]);
                if (fixedChoices[index]) return;

                for (int j = 0; j < palette.Length; j++)
                {
                    int bit = 1 << j;
                    if ((usedColors & bit) != 0) continue;
                    Select(index, usedColors | bit, score + assignmentScores[index, j], palette[j], assignedLabs[index, j]);
                }
            }

            void Select(int index, int usedColors, float score, Color color, Vector3 target)
            {
                if (totalBoundary > 0f)
                {
                    for (int other = 0; other < index; other++)
                    {
                        float edge = boundaries[other, index];
                        if (edge <= 0f) continue;

                        Vector3 before = sourceLabs[index] - sourceLabs[other];
                        Vector3 after = target - labs[other];
                        float lightnessError = Mathf.Abs(after.x - before.x);
                        float contrastError = Mathf.Abs(after.magnitude - before.magnitude);
                        float orderError = Mathf.Abs(before.x) >= 0.025f && before.x * after.x < 0f
                            ? Mathf.Abs(before.x)
                            : 0f;
                        score -= (0.65f * lightnessError + 0.25f * contrastError + 0.4f * orderError)
                            * edge / totalBoundary;
                    }
                }

                colors[index] = color;
                labs[index] = target;
                Search(index + 1, usedColors, score);
            }
        }

        internal static PaletteMapping[] AlignSavedShades(PaletteRegions.Analysis analysis, PaletteMapping[] mappings)
        {
            var sources = analysis.Sources;
            if (sources.Length != mappings.Length || sources.Length < 2) return mappings;
            var labs = Array.ConvertAll(sources, source => ToLab(source.Color));
            var fixedChoices = Array.ConvertAll(mappings, mapping => mapping.Role != 0);
            var targets = Array.ConvertAll(mappings, mapping => mapping.Target);
            if (!AlignAutomaticShades(sources, labs, analysis.Boundaries, fixedChoices, targets))
                return mappings;

            var result = (PaletteMapping[])mappings.Clone();
            for (int i = 0; i < mappings.Length; i++)
                result[i] = new PaletteMapping(mappings[i].Source, targets[i], mappings[i].Share, mappings[i].Role);
            return result;
        }

        private static bool AlignAutomaticShades(SourceColor[] sources, Vector3[] labs, float[,] boundaries,
            bool[] fixedChoices, Color[] targets)
        {
            if (boundaries == null) return false;

            var targetLabs = Array.ConvertAll(targets, ToLab);
            var tones = Array.ConvertAll(labs, ToLch);
            var edited = new bool[sources.Length];
            var ordered = new int[sources.Length];
            for (int i = 0; i < sources.Length; i++)
            {
                edited[i] = !fixedChoices[i] && targets[i] != sources[i].Color;
                ordered[i] = i;
            }
            Array.Sort(ordered, (left, right) => sources[right].Share.CompareTo(sources[left].Share));

            bool changed = false;
            // Resolve the dominant colors first so each shade uses its neighbor's final tint.
            foreach (int i in ordered)
            {
                if (!edited[i]) continue;

                float totalBoundary = 0f;
                for (int j = 0; j < sources.Length; j++)
                    totalBoundary += boundaries[i, j];

                int anchor = -1;
                float best = 0f;
                for (int j = 0; j < sources.Length; j++)
                {
                    if (!edited[j] || sources[j].Share <= 1.5f * sources[i].Share ||
                        boundaries[i, j] < MinimumShadeBoundaryShare * totalBoundary ||
                        Mathf.Abs(labs[i].x - labs[j].x) > ShadeLightnessRange ||
                        IsNeutral(tones[i]) != IsNeutral(tones[j]) ||
                        RoleDistance(tones[i], tones[j], false) > ShadeToneDistance) continue;
                    float score = boundaries[i, j] * sources[j].Share;
                    if (score <= best) continue;
                    best = score;
                    anchor = j;
                }

                if (anchor < 0) continue;
                var shade = new Vector2(targetLabs[i].y, targetLabs[i].z);
                var main = new Vector2(targetLabs[anchor].y, targetLabs[anchor].z);
                if (Vector2.Dot(shade, main) >= 0f ||
                    (shade - main).sqrMagnitude < MinimumShadeAccentContrast * MinimumShadeAccentContrast) continue;

                // Keep the original difference between the shade and its representative color.
                var aligned = targetLabs[anchor] + labs[i] - labs[anchor];
                aligned.x = Mathf.Clamp01(aligned.x);
                targets[i] = ToSrgb(aligned);
                targetLabs[i] = ToLab(targets[i]);
                changed = true;
            }
            return changed;
        }

        internal static PaletteMapping[] ApplyAutomaticBase(PaletteMapping[] mappings, Color baseColor)
        {
            int primary = -1;
            for (int i = 0; i < mappings.Length; i++)
            {
                var mapping = mappings[i];
                if (mapping.Role == PaletteMapping.BaseRole ||
                    (mapping.Role == PaletteMapping.ManualRole && mapping.Target == baseColor)) return mappings;
                if (mapping.Role == 0 && mapping.Share > 0f && (primary < 0 || mapping.Share > mappings[primary].Share))
                    primary = i;
            }
            if (primary < 0 || mappings[primary].Target == baseColor) return mappings;

            // The palette's base belongs to the main editable color. Keep the other swatch
            // choices found by the boundary scoring, clearing any former automatic base.
            var result = (PaletteMapping[])mappings.Clone();
            var primaryTone = ToLch(ToLab(mappings[primary].Source));
            var baseTone = ToLch(ToLab(baseColor));
            for (int i = 0; i < result.Length; i++)
            {
                var mapping = mappings[i];
                if (mapping.Role != 0 || mapping.Share <= 0f) continue;

                Color target = mapping.Target == baseColor ? mapping.Source : mapping.Target;
                if (i == primary)
                    target = baseColor;
                else if (!IsNeutral(primaryTone))
                {
                    // Preserve a coordinated tint through the original color's shading if
                    // the previous target produced little visible hue/chroma change.
                    var source = ToLab(mapping.Source);
                    var tone = ToLch(source);
                    if (AreRelatedChromaticTones(tone, primaryTone) &&
                        Vector3.Distance(source, EffectiveLab(source, ToLab(target), 0f)) < MinimumVisiblePaletteChange)
                        target = TransferRelatedTone(tone, primaryTone, baseTone);
                }
                result[i] = new PaletteMapping(mapping.Source, target, mapping.Share, mapping.Role);
            }
            return result;
        }

        private static void RecolorRelatedTones(SourceColor[] sources, Vector3[] sourceLabs, Color[] targets, bool[] fixedChoices)
        {
            var tones = Array.ConvertAll(sourceLabs, ToLch);
            var assigned = new bool[tones.Length];
            for (int i = 0; i < tones.Length; i++)
                assigned[i] = !fixedChoices[i] && !IsNeutral(tones[i]) && sources[i].Color != targets[i];

            for (int i = 0; i < tones.Length; i++)
            {
                Vector3 tone = tones[i];
                if (fixedChoices[i] || assigned[i] || IsNeutral(tone)) continue;

                // A palette swatch can also tint nearby source shades. Only use the original
                // assignments as references so the tint cannot spread through a chain of colors.
                int nearest = -1;
                float distance = RelatedToneDistance;
                for (int j = 0; j < tones.Length; j++)
                {
                    if (!assigned[j]) continue;
                    float candidateDistance = RoleDistance(tone, tones[j], false);
                    if (candidateDistance >= distance) continue;
                    nearest = j;
                    distance = candidateDistance;
                }
                if (nearest < 0) continue;

                targets[i] = TransferRelatedTone(tone, tones[nearest], ToLch(ToLab(targets[nearest])));
            }
        }

        private static Color TransferRelatedTone(Vector3 tone, Vector3 reference, Vector3 target)
        {
            float lightness = Mathf.Clamp01(target.x + (tone.x - reference.x));
            float chromaRatio = (tone.y / ChromaScale(tone.x)) / (reference.y / ChromaScale(reference.x));
            float chroma = target.y / ChromaScale(target.x) * Mathf.Clamp(chromaRatio, 0.5f, 2f) * ChromaScale(lightness);
            float hue = target.z + Mathf.DeltaAngle(reference.z, tone.z);
            return Tone(lightness, chroma, hue);
        }

        private static Vector3 EffectiveLab(Vector3 source, Vector3 target, float lightness) =>
            ToLab(EffectiveColor(source, target, lightness));

        internal static Color EffectiveColor(Vector3 source, Vector3 target, float lightness)
        {
            // Match the lightness and chroma scaling used at a representative source color in Transfer.
            float resultLightness = Mathf.Lerp(source.x, target.x, lightness);
            float chromaScale = ChromaScale(resultLightness) / ChromaScale(target.x);
            return ToSrgb(new Vector3(resultLightness, target.y * chromaScale, target.z * chromaScale));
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

        internal static Color Tone(float lightness, float chroma, float hue)
        {
            float radians = hue * Mathf.Deg2Rad;
            return ToSrgb(new Vector3(Mathf.Clamp01(lightness), chroma * Mathf.Cos(radians), chroma * Mathf.Sin(radians)));
        }

        internal static bool IsNeutral(Vector3 tone) => tone.y < NeutralChroma;
        internal static bool IsNeutralLab(Vector3 lab) => lab.y * lab.y + lab.z * lab.z < NeutralChroma * NeutralChroma;
        internal static bool AreRelatedChromaticTones(Vector3 left, Vector3 right) =>
            !IsNeutral(left) && !IsNeutral(right) && RoleDistance(left, right, false) < RelatedToneDistance;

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
