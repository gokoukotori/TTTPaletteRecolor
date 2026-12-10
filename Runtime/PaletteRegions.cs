using System;
using UnityEngine;

namespace TTTPaletteRecolor
{
    internal static class PaletteRegions
    {
        internal const byte Unknown = byte.MaxValue;
        private const int Outside = int.MinValue;
        private const float Edge = 0.010f;
        private const float WideEdge = 0.020f;
        private const byte RightEdge = 1;
        private const byte UpperEdge = 2;
        private const byte Neutral = 4;
        private const float SeparateColor = 0.021f;
        private const float MinimumShare = 0.0015f;
        private const float CloseMatch = 0.055f;
        private const float DistinctMatch = 0.018f;

        internal sealed class Analysis
        {
            internal readonly PaletteColors.SourceColor[] Sources;
            internal readonly byte[] Labels;
            internal readonly byte[] Strength;
            internal readonly float[] Shares;
            internal readonly float[,] Boundaries;

            internal Analysis(PaletteColors.SourceColor[] sources, int length)
            {
                Sources = sources;
                Labels = new byte[length];
                Array.Fill(Labels, Unknown);
                Strength = new byte[length];
                Shares = new float[sources.Length];
                Boundaries = new float[sources.Length, sources.Length];
            }
        }

        private struct Region
        {
            internal Vector3 Key;
            internal Vector3 Rgb;
            internal float Area;
            internal float Lightness;
            internal float RepresentativeArea;
            internal byte Label;
            internal byte AlternateLabel;
            internal byte Strength;
        }

        internal static Analysis Analyze(Color32[] pixels, int width, int height, byte[] coverage,
            PaletteColors.SourceColor[] sources = null, int[] islandMap = null)
        {
            if (pixels == null || width <= 0 || height <= 0 || (long)width * height != pixels.Length ||
                (coverage != null && coverage.Length != pixels.Length) ||
                (islandMap != null && islandMap.Length != pixels.Length))
                return new Analysis(Array.Empty<PaletteColors.SourceColor>(), 0);

            int length = pixels.Length;
            var lab = new Vector3[length];
            var parents = new int[length];
            for (int i = 0; i < length; i++)
            {
                if ((coverage != null && coverage[i] == 0) || pixels[i].a < 13)
                {
                    parents[i] = Outside;
                    continue;
                }
                parents[i] = -1;
                lab[i] = PaletteColors.ToLab(pixels[i]);
            }

            var edges = new byte[length];
            for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                int index = y * width + x;
                if (parents[index] == Outside) continue;
                if (PaletteColors.IsNeutralLab(lab[index])) edges[index] |= Neutral;
                if (x + 1 < width && SameIsland(index, index + 1, parents, islandMap) &&
                    !IsContinuous(lab, index, 1, x > 0 && x + 2 < width, parents, islandMap))
                    edges[index] |= RightEdge;
                if (y + 1 < height && SameIsland(index, index + width, parents, islandMap) &&
                    !IsContinuous(lab, index, width, y > 0 && y + 2 < height, parents, islandMap))
                    edges[index] |= UpperEdge;
            }

            for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                int index = y * width + x;
                if (parents[index] == Outside) continue;
                // A smooth painted transition must not connect colored fabric to white trim.
                if (x + 1 < width && SameIsland(index, index + 1, parents, islandMap) &&
                    ((edges[index] ^ edges[index + 1]) & Neutral) == 0 &&
                    !HasEdgeSupport(index, 1, width, y, height, RightEdge, edges, parents, islandMap))
                    Join(parents, index, index + 1);
                if (y + 1 < height && SameIsland(index, index + width, parents, islandMap) &&
                    ((edges[index] ^ edges[index + width]) & Neutral) == 0 &&
                    !HasEdgeSupport(index, width, 1, x, width, UpperEdge, edges, parents, islandMap))
                    Join(parents, index, index + width);
            }

            var regions = new Region[length];
            float totalArea = 0f;
            for (int i = 0; i < length; i++)
            {
                if (parents[i] == Outside) continue;
                ref Region region = ref regions[RootOf(parents, i)];
                float area = pixels[i].a / 255f;
                region.Area += area;
                region.Lightness += lab[i].x * area;
                totalArea += area;
            }
            if (totalArea == 0f)
                return new Analysis(Array.Empty<PaletteColors.SourceColor>(), length);

            for (int i = 0; i < length; i++)
            {
                ref Region region = ref regions[i];
                if (region.Area <= 0f) continue;
                region.Lightness /= region.Area;
            }

            // Compare pixels at or above the region's mean lightness. An unequal amount of shade should
            // not turn two areas of the same pattern into different source colors.
            for (int i = 0; i < length; i++)
            {
                if (parents[i] == Outside) continue;
                ref Region region = ref regions[RootOf(parents, i)];
                if (lab[i].x + 0.001f < region.Lightness) continue;
                Color32 pixel = pixels[i];
                float area = pixel.a / 255f;
                region.RepresentativeArea += area;
                region.Rgb += new Vector3(pixel.r, pixel.g, pixel.b) * (area / 255f);
            }
            for (int i = 0; i < length; i++)
            {
                ref Region region = ref regions[i];
                if (region.RepresentativeArea <= 0f) continue;
                region.Rgb /= region.RepresentativeArea;
                region.Key = ColorKey(PaletteColors.ToLab(RegionColor(region)));
            }

            bool discoverSources = sources == null;
            sources ??= FindSourceColors(regions, totalArea);
            var result = new Analysis(sources, length);
            int count = Mathf.Min(sources.Length, PaletteColors.MaxColors);
            if (count == 0) return result;

            var keys = new Vector3[count];
            var tones = new Vector3[count];
            var related = new bool[count, count];
            for (int i = 0; i < count; i++)
            {
                var sourceLab = PaletteColors.ToLab(sources[i].Color);
                keys[i] = ColorKey(sourceLab);
                tones[i] = PaletteColors.ToLch(sourceLab);
                for (int other = 0; other < i; other++)
                    related[i, other] = related[other, i] = PaletteColors.AreRelatedChromaticTones(tones[i], tones[other]);
            }

            var anchoredArea = new float[count];
            for (int i = 0; i < length; i++)
            {
                ref Region region = ref regions[i];
                if (region.RepresentativeArea <= 0f) continue;
                Assign(ref region, keys, related);
                if (region.AlternateLabel == Unknown && region.Strength > 0)
                    anchoredArea[region.Label] += region.Area * (region.Strength / 255f);
            }

            for (int i = 0; i < length; i++)
            {
                ref Region region = ref regions[i];
                if (region.RepresentativeArea <= 0f) continue;
                if (region.AlternateLabel != Unknown)
                {
                    // Dimming close ties between shades leaves patches of the source color.
                    // Resolve them consistently using the area of well-matched regions.
                    if (anchoredArea[region.AlternateLabel] > anchoredArea[region.Label])
                        region.Label = region.AlternateLabel;
                    region.Strength = byte.MaxValue;
                }
                if (region.Label != Unknown)
                    result.Shares[region.Label] += region.Area;
            }

            for (int i = 0; i < count; i++)
            {
                result.Shares[i] /= totalArea;
                if (discoverSources) sources[i].Share = result.Shares[i];
            }

            for (int i = 0; i < length; i++)
            {
                if (parents[i] == Outside) continue;
                ref Region region = ref regions[RootOf(parents, i)];
                if (region.Strength == 0) continue;
                result.Labels[i] = region.Label;
                result.Strength[i] = region.Strength;
            }

            for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                int index = y * width + x;
                if (result.Labels[index] == Unknown) continue;
                if (x + 1 < width && SameIsland(index, index + 1, parents, islandMap))
                    CountBoundary(result, index, index + 1);
                if (y + 1 < height && SameIsland(index, index + width, parents, islandMap))
                    CountBoundary(result, index, index + width);
            }
            return result;
        }

        private static PaletteColors.SourceColor[] FindSourceColors(Region[] regions, float totalArea)
        {
            var centers = new Vector3[PaletteColors.MaxColors];
            var representatives = new PaletteColors.SourceColor[PaletteColors.MaxColors];
            int count = 0;
            float minimumArea = Mathf.Min(totalArea, Mathf.Max(2f, totalArea * MinimumShare));
            while (count < representatives.Length)
            {
                int next = -1;
                float bestScore = 0f;
                for (int i = 0; i < regions.Length; i++)
                {
                    ref Region region = ref regions[i];
                    if (region.RepresentativeArea <= 0f || region.Area < (count == 0 ? Mathf.Epsilon : minimumArea)) continue;
                    float separation = 1f;
                    for (int j = 0; j < count; j++)
                        separation = Mathf.Min(separation, (region.Key - centers[j]).sqrMagnitude);
                    if (separation < SeparateColor * SeparateColor) continue;

                    // Area rewards flat, coherent color. Distance helps independent small trim compete.
                    float score = count == 0 ? region.Area : Mathf.Sqrt(region.Area) * Mathf.Min(separation, 0.02f);
                    if (score <= bestScore) continue;
                    next = i;
                    bestScore = score;
                }
                if (next < 0) break;

                ref Region chosen = ref regions[next];
                centers[count] = chosen.Key;
                representatives[count++] = new PaletteColors.SourceColor { Color = RegionColor(chosen) };
            }
            Array.Resize(ref representatives, count);
            return representatives;
        }

        private static void Assign(ref Region region, Vector3[] keys, bool[,] related)
        {
            int closest = 0;
            int runnerUp = -1;
            float best = float.PositiveInfinity;
            float second = float.PositiveInfinity;
            for (int i = 0; i < keys.Length; i++)
            {
                float distance = (region.Key - keys[i]).sqrMagnitude;
                if (distance < best)
                {
                    second = best;
                    runnerUp = closest;
                    best = distance;
                    closest = i;
                }
                else if (distance < second)
                {
                    second = distance;
                    runnerUp = i;
                }
            }

            // Give a coherent region one correction. Reduce it when the palette does not describe the region.
            float distanceToClosest = Mathf.Sqrt(best);
            float proximity = 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(CloseMatch, 0.16f, distanceToClosest));
            float certainty = 1f;
            region.AlternateLabel = Unknown;
            if (!float.IsInfinity(second))
            {
                float secondDistance = Mathf.Sqrt(second);
                float gap = secondDistance - distanceToClosest;
                if (secondDistance <= CloseMatch && gap < DistinctMatch && related[closest, runnerUp])
                {
                    region.Label = (byte)closest;
                    region.AlternateLabel = (byte)runnerUp;
                    return;
                }
                certainty = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.002f, DistinctMatch, gap));
            }
            region.Strength = (byte)Mathf.RoundToInt(255f * proximity * certainty);
            region.Label = region.Strength == 0 ? Unknown : (byte)closest;
        }

        private static Color RegionColor(Region region) => new(region.Rgb.x, region.Rgb.y, region.Rgb.z);

        private static Vector3 ColorKey(Vector3 lab)
        {
            // De-emphasize L for matching, but retain it to distinguish deliberately light and dark pattern colors.
            float scale = 0.55f / Mathf.Sqrt(lab.x * lab.x + 0.04f);
            return new Vector3(0.5f * lab.x, scale * lab.y, scale * lab.z);
        }

        private static bool SameIsland(int left, int right, int[] parents, int[] islandMap) =>
            parents[right] != Outside && (islandMap == null || islandMap[left] == islandMap[right]);

        private static bool IsContinuous(Vector3[] lab, int index, int step, bool hasNeighbors,
            int[] parents, int[] islandMap)
        {
            int next = index + step;
            Vector3 change = EdgeDifference(lab[index], lab[next]);
            float distance = change.sqrMagnitude;
            if (!hasNeighbors || !SameIsland(index, index - step, parents, islandMap) ||
                !SameIsland(next, next + step, parents, islandMap)) return distance <= Edge * Edge;
            Vector3 before = EdgeDifference(lab[index - step], lab[index]);
            Vector3 after = EdgeDifference(lab[next], lab[next + step]);
            Vector3 span = before + change + after;
            float wideDistance = span.sqrMagnitude;
            // A visible edge can span several texels after downsampling.
            if (wideDistance > WideEdge * WideEdge && Vector3.Dot(change, span) > 0.36f * wideDistance)
                return false;

            // A continued ramp may have sizable single-pixel steps. Require the same trend on both sides.
            return distance <= Edge * Edge ||
                (Vector3.Dot(before, change) > 0.62f * distance && Vector3.Dot(after, change) > 0.62f * distance);
        }

        private static bool HasEdgeSupport(int index, int step, int tangent, int line, int lineCount, byte direction,
            byte[] edges, int[] parents, int[] islandMap)
        {
            if ((edges[index] & direction) != 0) return true;

            // Protect an otherwise continuous outline from isolated weak spots at a shaded edge.
            return FindEdgeInDirection(index, step, -tangent, Mathf.Min(2, line), direction, edges, parents, islandMap) ||
                FindEdgeInDirection(index, step, tangent, Mathf.Min(2, lineCount - 1 - line), direction, edges, parents, islandMap);
        }

        private static bool FindEdgeInDirection(int index, int step, int tangent, int count, byte direction,
            byte[] edges, int[] parents, int[] islandMap)
        {
            int opposite = index + step;
            for (int i = 0; i < count; i++)
            {
                if (!SameIsland(index, index + tangent, parents, islandMap) ||
                    !SameIsland(opposite, opposite + tangent, parents, islandMap)) return false;
                index += tangent;
                opposite += tangent;
                if ((edges[index] & direction) != 0) return true;
            }
            return false;
        }

        private static Vector3 EdgeDifference(Vector3 left, Vector3 right)
        {
            Vector3 difference = right - left;
            difference.x *= 0.65f;
            return difference;
        }

        private static int RootOf(int[] parents, int index)
        {
            while (parents[index] >= 0)
            {
                int parent = parents[index];
                if (parents[parent] >= 0) parents[index] = parents[parent];
                index = parents[index];
            }
            return index;
        }

        private static void Join(int[] parents, int left, int right)
        {
            int leftRoot = RootOf(parents, left);
            int rightRoot = RootOf(parents, right);
            if (leftRoot == rightRoot) return;
            if (parents[leftRoot] > parents[rightRoot]) (leftRoot, rightRoot) = (rightRoot, leftRoot);
            parents[leftRoot] += parents[rightRoot];
            parents[rightRoot] = leftRoot;
        }

        private static void CountBoundary(Analysis result, int left, int right)
        {
            int leftLabel = result.Labels[left];
            int rightLabel = result.Labels[right];
            if (rightLabel == Unknown || leftLabel == rightLabel) return;
            float weight = Mathf.Min(result.Strength[left], result.Strength[right]) / 255f;
            result.Boundaries[leftLabel, rightLabel] += weight;
            result.Boundaries[rightLabel, leftLabel] += weight;
        }
    }
}
