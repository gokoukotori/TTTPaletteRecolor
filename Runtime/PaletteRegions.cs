using System;
using System.Collections.Generic;
using UnityEngine;

namespace TTTPaletteRecolor
{
    internal static class PaletteRegions
    {
        internal const byte Unknown = byte.MaxValue;
        private const int Outside = int.MinValue;
        private const float Edge = 0.010f;
        private const float WideEdge = 0.020f;
        private const float GentleStep = 0.005f;
        private const int MinimumGradientSamples = 3;
        private const byte RightEdge = 1;
        private const byte UpperEdge = 2;
        private const byte Neutral = 4;
        private const byte TransitionVisited = 8;
        private const byte FabricVisited = 16;
        private const float SeparateColor = 0.021f;
        private const float MinimumShare = 0.0015f;
        private const float CloseMatch = 0.055f;
        private const float DistinctMatch = 0.018f;
        private const float ExactMatch = 0.010f;
        private const float MinimumShadeChroma = 0.035f;
        private const float ShadeHueRange = 12f;
        private const float ShadeHueAdvantage = 10f;
        private const float NeutralShadeLightnessRange = 0.14f;
        private const float NeutralShadeChromaRange = 0.018f;
        private const byte SharedShade = 128;
        private const int PreserveTrim = -1;
        private const float SeamHueRange = 32f;
        private const int StitchRadius = 2;
        // Ordered edge pairs end at 119. The last eight model IDs identify
        // thread colours; the cloth stays in the shade anchor.
        private const byte StitchModel = 120;

        internal sealed class Analysis
        {
            internal readonly PaletteColors.SourceColor[] Sources;
            internal readonly byte[] Labels;
            internal readonly byte[] Strength;
            internal readonly float[] Shares;
            internal readonly float[,] Boundaries;
            internal (byte Closest, byte Others)[] Ties;
            internal byte[] ShadeAnchors;
            internal byte[] ShadeWeights;
            internal byte[] EdgePairs;
            internal PalettePatterns Patterns;

            internal bool TrySetShadeWeight(int index, float weight)
            {
                int encoded = Mathf.RoundToInt(127f * weight);
                if (encoded <= 0) return false;
                ShadeWeights ??= new byte[Labels.Length];
                ShadeWeights[index] = (byte)encoded;
                return true;
            }

            internal void SetSharedShade(int index, int label, float weight)
            {
                if ((ShadeAnchors?[index] ?? 0) != 0 || !TrySetShadeWeight(index, weight)) return;
                ShadeAnchors ??= new byte[Labels.Length];
                // The zero index with the shared flag means neutral trim next to a colored face.
                ShadeAnchors[index] = (byte)(SharedShade | (label + 1));
            }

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
            internal byte ShadeLabel;
            internal int GradientSamples;
            internal int ShadeSeamSamples;
            internal int SeamSamples;
            internal byte SeamAnchor;
            internal byte AdjacentAnchor;
            internal (byte Closest, byte Others) Tie;
            internal int AdjacentSamples;
        }

        private struct ColorMatches
        {
            internal int Closest;
            internal int RunnerUp;
            internal float Best;
            internal float Second;

            internal static ColorMatches Empty => new()
            {
                Closest = -1,
                RunnerUp = -1,
                Best = float.PositiveInfinity,
                Second = float.PositiveInfinity
            };

            internal void Consider(int index, float distance)
            {
                if (distance < Best)
                {
                    Second = Best;
                    RunnerUp = Closest;
                    Best = distance;
                    Closest = index;
                }
                else if (distance < Second)
                {
                    Second = distance;
                    RunnerUp = index;
                }
            }
        }

        internal static Analysis Analyze(Color32[] pixels, int width, int height, byte[] coverage,
            PaletteColors.SourceColor[] sources = null, int[] islandMap = null,
            IReadOnlyList<(int Left, int Right)> seamTexels = null, IReadOnlyList<int> drawGroups = null)
        {
            if (pixels == null || width <= 0 || height <= 0 || (long)width * height != pixels.Length ||
                (coverage != null && coverage.Length != pixels.Length) ||
                (islandMap != null && islandMap.Length != pixels.Length))
                return new Analysis(Array.Empty<PaletteColors.SourceColor>(), 0);

            int length = pixels.Length;
            var lab = new Vector3[length];
            var parents = new int[length];
            // Repeated texels are common on clothing. A collision only evicts the old
            // value: check the full RGB key before reusing a conversion. Alpha controls area.
            var colors = new (int Key, Vector3 Lab)[length >= 4096 ? 4096 : 64];
            for (int i = 0; i < length; i++)
            {
                if ((coverage != null && coverage[i] == 0) || pixels[i].a < 13)
                {
                    parents[i] = Outside;
                    continue;
                }
                parents[i] = -1;
                var pixel = pixels[i];
                int key = (pixel.r << 16 | pixel.g << 8 | pixel.b) + 1;
                ref var entry = ref colors[(pixel.r * 31 + pixel.g * 131 + pixel.b) & (colors.Length - 1)];
                if (entry.Key != key) entry = (key, PaletteColors.ToLab(pixel));
                lab[i] = entry.Lab;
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
                // Keep neutral trim separate from colored fabric when assigning representative colors.
                if (x + 1 < width && SameIsland(index, index + 1, parents, islandMap) &&
                    ((edges[index] ^ edges[index + 1]) & Neutral) == 0 &&
                    !HasEdgeSupport(index, 1, width, y, height, RightEdge, edges, parents, islandMap))
                    Join(parents, index, index + 1);
                if (y + 1 < height && SameIsland(index, index + width, parents, islandMap) &&
                    ((edges[index] ^ edges[index + width]) & Neutral) == 0 &&
                    !HasEdgeSupport(index, width, 1, x, width, UpperEdge, edges, parents, islandMap))
                    Join(parents, index, index + width);
            }

            var regions = CompactRegions(parents);
            float totalArea = 0f;
            for (int i = 0; i < length; i++)
            {
                if (parents[i] == Outside) continue;
                ref Region region = ref regions[parents[i]];
                float area = pixels[i].a / 255f;
                region.Area += area;
                region.Lightness += lab[i].x * area;
                totalArea += area;
            }
            if (totalArea == 0f)
                return new Analysis(Array.Empty<PaletteColors.SourceColor>(), length);

            for (int i = 0; i < regions.Length; i++)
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
                ref Region region = ref regions[parents[i]];
                if (lab[i].x + 0.001f < region.Lightness) continue;
                Color32 pixel = pixels[i];
                float area = pixel.a / 255f;
                region.RepresentativeArea += area;
                region.Rgb += new Vector3(pixel.r, pixel.g, pixel.b) * (area / 255f);
            }
            for (int i = 0; i < regions.Length; i++)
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
            bool hasShadeMatches = false;
            for (int i = 0; i < regions.Length; i++)
            {
                ref Region region = ref regions[i];
                if (region.RepresentativeArea <= 0f) continue;
                Assign(ref region, keys, tones, related);
                hasShadeMatches |= region.ShadeLabel != Unknown;
                if (region.AlternateLabel == Unknown && region.Strength > 0)
                    anchoredArea[region.Label] += region.Area * (region.Strength / 255f);
            }

            for (int i = 0; i < regions.Length; i++)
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
                ref Region region = ref regions[parents[i]];
                // Keep ambiguous candidates out of the palette statistics. Their targets
                // can change without rebuilding the inspector's cached region map.
                if (region.Tie.Others != 0)
                {
                    result.Ties ??= new (byte, byte)[length];
                    result.Ties[i] = region.Tie;
                }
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

            // Fill shaded portions after measuring the palette's source areas and boundaries,
            // so refinement cannot change which target colors were chosen for the swatches.
            if (hasShadeMatches)
            {
                for (int i = 0; i < length; i++)
                {
                    if (parents[i] == Outside) continue;
                    ref Region region = ref regions[parents[i]];
                    if (region.RepresentativeArea <= 0f || region.ShadeLabel == Unknown ||
                        region.Strength == byte.MaxValue) continue;
                    result.Labels[i] = region.ShadeLabel;
                    result.Strength[i] = byte.MaxValue;
                }
            }
            bool hasGradients = FindStrengthTransitions(result, lab, width, height, edges, parents, islandMap, regions);
            FindNeutralShadeAnchors(result, lab, width, height, parents, islandMap, regions, tones, seamTexels);
            var islands = islandMap == null ? null :
                FindSharedShades(result, lab, parents, islandMap, width, tones, seamTexels, drawGroups);
            if (islands != null)
                FindFabricGradients(result, lab, width, parents, islandMap, islands, edges, tones, seamTexels);
            if (count >= 2)
                FindEdgePairs(result, pixels, width, height, parents, islandMap);
            if (hasGradients)
                ApplyGradientTints(result, lab, parents, regions, seamTexels);
            return result;
        }

        // Resolve narrow antialiased transitions after palette extraction. A mixed
        // texel may be unassigned or even classified as a third, unrelated swatch.
        private static void FindEdgePairs(Analysis result, Color32[] pixels, int width, int height,
            int[] parents, int[] islandMap)
        {
            static Vector3 Rgb(Color c) => new Vector3(c.r, c.g, c.b);
            var colors = Array.ConvertAll(result.Sources, source => Rgb(source.Color));
            var stable = new byte[pixels.Length]; // label + 1, zero for possible mixtures
            for (int i = 0; i < pixels.Length; i++)
            {
                int anchor = result.ShadeAnchors?[i] ?? 0;
                if (parents[i] == Outside || (islandMap != null && islandMap[i] < 0) ||
                    anchor == SharedShade || (result.EdgePairs?[i] ?? 0) >= StitchModel ||
                    (result.Patterns?.ModelAt(i) ?? 0) != 0)
                {
                    stable[i] = Unknown;
                    continue;
                }
                // An antialiased sample may look like a gray swatch even though
                // its face uses the full tint of the surrounding cloth.
                int weight = result.ShadeWeights?[i] ?? 0;
                bool inherited = anchor > SharedShade && (weight == 0 || weight == 127);
                int label = inherited ? (anchor & 127) - 1 : result.Labels[i];
                if (label != Unknown && (inherited || result.Strength[i] >= 210) &&
                    (Rgb(pixels[i]) - colors[label]).sqrMagnitude <= 0.12f * 0.12f)
                    stable[i] = (byte)(label + 1);
            }

            for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                int i = y * width + x;
                if (stable[i] == 0 || stable[i] == Unknown) continue;
                if (y > 0 && y + 2 < height)
                {
                    // An oblique edge or a corner may have no clean pair along an axis.
                    if (x > 0 && x + 2 < width && stable[i + width + 1] != stable[i])
                        Check(i, width + 1, Math.Min(width - x, height - y));
                    if (x > 1 && x + 1 < width && stable[i + width - 1] != stable[i])
                        Check(i, width - 1, Math.Min(x + 1, height - y));
                }
                if (x > 0 && x + 2 < width && stable[i + 1] != stable[i]) Check(i, 1, width - x);
                if (y > 0 && y + 2 < height && stable[i + width] != stable[i]) Check(i, width, height - y);
            }

            void Check(int start, int step, int remaining)
            {
                // Two supporting samples on each side, within the same UV island.
                // Also tag a sharp edge: its mixed pixels may only exist at full size.
                if (stable[start - step] != stable[start] || !SameIsland(start, start - step, parents, islandMap)) return;
                for (int distance = 1; distance <= 4 && distance + 1 < remaining; distance++)
                {
                    int end = start + distance * step;
                    if (stable[end] == Unknown || !SameIsland(start, end, parents, islandMap)) return;
                    // A lone sample can coincide with another swatch by chance.
                    if (stable[end] == 0 || stable[end + step] != stable[end]) continue;
                    if (stable[end] == stable[start] || !SameIsland(start, end + step, parents, islandMap)) return;

                    int a = stable[start] - 1, b = stable[end] - 1;
                    Vector3 axis = colors[b] - colors[a];
                    float length2 = axis.sqrMagnitude;
                    if (length2 < 0.25f * 0.25f) return;
                    float previous = 0;
                    for (int j = start + step; j < end; j += step)
                    {
                        Vector3 offset = Rgb(pixels[j]) - colors[a];
                        float t = Vector3.Dot(offset, axis) / length2;
                        if (t < previous || t > 1f || (offset - axis * t).sqrMagnitude > 0.05f * 0.05f) return;
                        previous = t;
                    }

                    // Model IDs 1..64 are prints. Two ordered, distinct 3-bit
                    // labels use 65..119 and leave the ordinary region data intact.
                    byte pair = (byte)(64 | (Math.Min(a, b) << 3) | Math.Max(a, b));
                    result.EdgePairs ??= new byte[pixels.Length];
                    for (int j = start; j <= end; j += step) result.EdgePairs[j] = pair;
                    return;
                }
            }
        }

        private struct IslandShades
        {
            internal int Area;
            internal int Runs;
            internal int Chromatic;
            internal int Main;
            internal int MainSeed;
            internal int Related;
            internal int Dominant;
            internal int DominantArea;
            internal bool HasGradient;
            internal bool[] SeamShades;
            internal bool HasMixedSeam;

            // Horizontal and vertical runs estimate how much interior is available for stitch detection.
            internal bool HasStitchInterior => Area >= 4 * StitchRadius * Runs;

            // A shaded panel may contain the base color only along its highlighted edge.
            // Require a real patch of that color and a nearly uniform panel in that case.
            internal bool IsFabric => Main > Area * 0.5f ||
                (Main >= Mathf.Max(16, Area * 0.04f) && Related >= Area * 0.85f);
        }

        private static IslandShades[] FindSharedShades(Analysis result, Vector3[] lab, int[] parents, int[] islandMap,
            int width, Vector3[] tones, IReadOnlyList<(int Left, int Right)> seams, IReadOnlyList<int> drawGroups)
        {
            int islandCount = 0;
            foreach (int island in islandMap)
                islandCount = Mathf.Max(islandCount, island + 1);
            var islands = new IslandShades[islandCount];
            int main = 0;
            for (int label = 1; label < tones.Length; label++)
                if (result.Shares[label] > result.Shares[main]) main = label;
            bool neutralBase = PaletteColors.IsNeutral(tones[main]);
            var counts = new int[islands.Length, tones.Length];
            for (int i = 0; i < islandMap.Length; i++)
            {
                int island = islandMap[i];
                if (island < 0 || parents[i] == Outside) continue;
                ref var info = ref islands[island];
                info.Area++;
                if (i % width == 0 || !SameIsland(i, i - 1, parents, islandMap)) info.Runs++;
                if (i < width || !SameIsland(i, i - width, parents, islandMap)) info.Runs++;
                if (lab[i].y * lab[i].y + lab[i].z * lab[i].z >= MinimumShadeChroma * MinimumShadeChroma)
                    info.Chromatic++;
                int label = result.Labels[i];
                if (label == main)
                {
                    if (info.Main == 0 || Mathf.Abs(lab[i].x - tones[main].x) <
                        Mathf.Abs(lab[info.MainSeed].x - tones[main].x)) info.MainSeed = i;
                    info.Main++;
                }
                if (label != Unknown && ++counts[island, label] > info.DominantArea)
                {
                    info.Dominant = label;
                    info.DominantArea = counts[island, label];
                }
                if (neutralBase && FabricWeight(lab[i], tones[main]) >= 0.9f) info.Related++;
            }
            if (neutralBase)
            {
                if (seams != null && seams.Count > 0)
                    FindFabricContinuations(result, lab, islandMap, islands, tones, main, seams);
                FindFabricShadeAnchors(result, lab, parents, islandMap, islands, width, tones, main);
            }
            if (seams != null && seams.Count > 0)
                FindChromaticSeams(result, lab, parents, islandMap, islands, tones, seams, counts);
            if (neutralBase)
            {
                FindSmallPartShades(result, lab, parents, islandMap, islands, width, main);
                if (drawGroups != null && drawGroups.Count >= islandCount && result.ShadeWeights != null)
                    FindLiningShades(result, lab, islandMap, islands, drawGroups, tones, main);
            }
            result.Patterns = PalettePatterns.Analyze(lab, width, islandMap, islandCount, seams,
                PaletteColors.ToLab(result.Sources[main].Color));
            return islands;
        }

        // A fabric can lose enough chroma in shadow to acquire a separate neutral
        // swatch. Follow the texture across that split, keeping the original labels
        // so that an explicit colour or keep-original choice still takes priority.
        private static void FindFabricGradients(Analysis result, Vector3[] lab, int width, int[] parents,
            int[] islandMap, IslandShades[] islands, byte[] edges, Vector3[] tones,
            IReadOnlyList<(int Left, int Right)> seams)
        {
            var pending = new List<int>();
            for (int seed = 0; seed < lab.Length; seed++)
            {
                int island = islandMap[seed];
                if (island < 0 || parents[seed] == Outside || (edges[seed] & (Neutral | FabricVisited)) != 0) continue;
                ref var panel = ref islands[island];
                int anchor = panel.Dominant;
                if (panel.DominantArea < panel.Area * 0.4f || PaletteColors.IsNeutral(tones[anchor]) ||
                    !CrossesGradient(seed)) continue;

                var fabric = PaletteColors.ToLab(result.Sources[anchor].Color);
                var axis = new Vector2(fabric.y, fabric.z) / tones[anchor].y;
                pending.Clear();
                Visit(seed, seed);
                int samples = 0, matches = 0;
                bool hasShade = false;
                for (int j = 0; j < pending.Count; j++)
                {
                    int i = pending[j];
                    if (result.Labels[i] == anchor) matches++;
                    else if ((edges[i] & Neutral) != 0) hasShade = true;
                    if (samples < MinimumGradientSamples && (edges[i] & Neutral) == 0 && CrossesGradient(i)) samples++;
                    int x = i % width;
                    if (x > 0) Visit(i, i - 1);
                    if (x + 1 < width) Visit(i, i + 1);
                    if (i >= width) Visit(i, i - width);
                    if (i + width < lab.Length) Visit(i, i + width);
                }
                if (!hasShade || matches < MinimumGradientSamples || samples < MinimumGradientSamples) continue;
                panel.HasGradient = true;
                result.ShadeAnchors ??= new byte[lab.Length];
                foreach (int i in pending)
                    result.ShadeAnchors[i] = (byte)(SharedShade | (anchor + 1));

                void Visit(int from, int i)
                {
                    if ((edges[i] & FabricVisited) != 0 || !SameIsland(from, i, parents, islandMap) ||
                        (result.ShadeAnchors?[i] ?? 0) != 0 ||
                        (result.Patterns?.ModelAt(i) ?? 0) != 0) return;
                    int label = result.Labels[i];
                    if (label != Unknown && label != anchor && !PaletteColors.IsNeutral(tones[label])) return;
                    var p = lab[i];
                    var change = EdgeDifference(lab[from], p);
                    if (p.x > fabric.x + WideEdge || change.sqrMagnitude > WideEdge * WideEdge) return;
                    // Check hue against the fabric as well as the previous texel.
                    // A shadow can reach gray gradually, but a sudden loss of
                    // chroma at a near-neutral stitch stops the search.
                    float along = p.y * axis.x + p.z * axis.y;
                    float across = p.y * axis.y - p.z * axis.x;
                    if (along < -GentleStep || along > tones[anchor].y + WideEdge || Mathf.Abs(across) > Edge) return;
                    if (change.y * change.y + change.z * change.z > Edge * Edge &&
                        Mathf.Min(along, lab[from].y * axis.x + lab[from].z * axis.y) < GentleStep) return;
                    edges[i] |= FabricVisited;
                    pending.Add(i);
                }
            }

            if (Array.Exists(islands, panel => panel.HasGradient))
                FillFabricGaps(result, lab, width, parents, islandMap, islands, tones, seams);

            bool CrossesGradient(int i)
            {
                int x = i % width;
                int y = i / width, height = lab.Length / width;
                return Ramp(i, 1, x, width) || Ramp(i, -1, width - 1 - x, width) ||
                       Ramp(i, width, y, height) || Ramp(i, -width, height - 1 - y, height);
            }

            bool Ramp(int i, int step, int position, int size)
            {
                int next = i + step;
                if (position == 0 || position + 2 >= size || (edges[next] & Neutral) == 0 ||
                    !SameIsland(i, next, parents, islandMap) || EdgeDifference(lab[i], lab[next]).sqrMagnitude > Edge * Edge)
                    return false;
                float drop = lab[i].x - lab[next].x;
                if (drop < 0f) return false;
                // Quantization can flatten several consecutive texels. Look for
                // continued darkening beyond the crossing, not just two flat inks.
                int radius = Math.Min(4, Math.Min(position, size - 2 - position));
                for (int n = 1; n <= radius; n++)
                {
                    int left = i - step * n;
                    int right = next + step * n;
                    if (!SameIsland(i, left, parents, islandMap) || !SameIsland(i, right, parents, islandMap) ||
                        EdgeDifference(lab[left], lab[left + step]).sqrMagnitude > WideEdge * WideEdge ||
                        EdgeDifference(lab[right], lab[right - step]).sqrMagnitude > WideEdge * WideEdge) return false;
                    if (lab[left].x - lab[right].x > drop + GentleStep) return true;
                }
                return false;
            }
        }

        // SampleSeams takes a point 1.5 texels inside each face. For an
        // aligned seam the two inner neighbours meet at the actual UV cut.
        private static HashSet<(int, int)> FindStitchCuts(int width, int[] parents, int[] islandMap,
            IslandShades[] islands, IReadOnlyList<(int Left, int Right)> seams)
        {
            if (seams == null) return null;
            HashSet<(int, int)> cuts = null;
            foreach (var (left, right) in seams)
            {
                int a = Math.Min(left, right), b = Math.Max(left, right);
                int step = a / width == b / width ? 1 : width;
                if (b - a != 3 * step || parents[a] == Outside || parents[b] == Outside) continue;
                int first = islandMap[a], second = islandMap[b];
                if (first < 0 || second < 0 || first == second || !islands[first].HasGradient ||
                    !islands[second].HasGradient || islands[first].Dominant != islands[second].Dominant ||
                    !SameIsland(a, a + step, parents, islandMap) || !SameIsland(b, b - step, parents, islandMap)) continue;
                cuts ??= new HashSet<(int, int)>();
                cuts.Add((a + step, b - step));
            }
            return cuts;
        }

        // Bright stitching can isolate a thin strip of shaded cloth. Require
        // matching fabric on both sides and never use a filled gap as evidence.
        private static void FillFabricGaps(Analysis result, Vector3[] lab, int width, int[] parents,
            int[] islandMap, IslandShades[] islands, Vector3[] tones, IReadOnlyList<(int Left, int Right)> seams)
        {
            // Allow two rows of stitching and a narrow fold between them.
            const int maxThreadSamples = 4 * StitchRadius;
            const int maxSpan = maxThreadSamples + 3 * StitchRadius;
            var support = new bool[lab.Length];
            for (int i = 0; i < lab.Length; i++)
            {
                int id = islandMap[i];
                if (id < 0 || !islands[id].HasGradient || parents[i] == Outside ||
                    (result.Patterns?.ModelAt(i) ?? 0) != 0) continue;
                int label = islands[id].Dominant;
                int anchor = result.ShadeAnchors[i];
                if (anchor != 0)
                    support[i] = anchor == (SharedShade | (label + 1));
                else if (result.Labels[i] == label && result.Strength[i] == byte.MaxValue)
                {
                    // A bright, desaturated mixture at the edge of a stitch can
                    // still be classified as cloth. Don't stop the search there.
                    float chroma = 0.85f * tones[label].y;
                    support[i] = lab[i].x <= tones[label].x + WideEdge ||
                        lab[i].y * lab[i].y + lab[i].z * lab[i].z >= chroma * chroma;
                }
            }

            var cuts = FindStitchCuts(width, parents, islandMap, islands, seams);
            for (int i = 0; i < lab.Length; i++)
            {
                if (!support[i]) continue;
                int x = i % width;
                if (x > 0 && x + 2 < width && !support[i + 1]) Check(i, 1, width - x);
                if (i >= width && i + 2 * width < lab.Length && !support[i + width])
                    Check(i, width, (lab.Length - 1 - i) / width + 1);
            }

            void Check(int start, int step, int remaining)
            {
                if (!support[start - step] || !SameIsland(start, start - step, parents, islandMap)) return;
                int label = islands[islandMap[start]].Dominant;
                var fabric = tones[label];
                int threads = 0;
                int thread = Unknown;
                float peak = 0f;
                float darkestShadow = float.PositiveInfinity;
                bool sameDye = true;
                bool crossed = false;
                for (int d = 1; d <= maxSpan && d + 1 < remaining; d++)
                {
                    int i = start + d * step;
                    if (!SameIsland(i - step, i, parents, islandMap))
                    {
                        if (crossed || cuts == null || !cuts.Contains((i - step, i))) return;
                        crossed = true;
                    }
                    if ((result.Patterns?.ModelAt(i) ?? 0) != 0 || result.ShadeAnchors[i] == SharedShade) return;
                    // With almost colourless samples, cloth between two rows of
                    // stitching is insufficient. Require support beyond the cut.
                    if ((crossed || float.IsPositiveInfinity(darkestShadow)) && support[i] && support[i + step] &&
                        SameIsland(i, i + step, parents, islandMap))
                    {
                        // An isolated compression block can lower confidence even
                        // without a thread. Require a close dye match in that case.
                        // In shadow, even the peaks of a pair of stitches can
                        // fall below the panel's nominal lightness.
                        float local = (lab[start].x + lab[i].x) * 0.5f;
                        // Downsampling can leave just a faint peak between
                        // stitches. At a verified cut it must still stand out
                        // from the cloth, even when the dye matches throughout.
                        if (threads == 0 && peak < local + CloseMatch &&
                            (!sameDye || (crossed ? peak < local + WideEdge : d > 2 * StitchRadius + 1))) return;
                        if (darkestShadow < local - CloseMatch) return;
                        for (int j = start + step; j < i; j += step)
                        {
                            if (result.ShadeAnchors[j] != 0) continue;
                            if (thread != Unknown)
                            {
                                result.EdgePairs ??= new byte[lab.Length];
                                result.EdgePairs[j] = (byte)(StitchModel + thread);
                            }
                            if (thread != Unknown || lab[j].x <= fabric.x + CloseMatch)
                                result.ShadeAnchors[j] = (byte)(SharedShade | (label + 1));
                        }
                        return;
                    }
                    var p = PaletteColors.ToLch(lab[i]);
                    peak = Mathf.Max(peak, p.x);
                    sameDye &= result.Labels[i] == label ||
                        (p.y >= 0.4f * fabric.y && HueDistance(p, fabric) <= ShadeHueRange);
                    if (p.x > fabric.x + CloseMatch && p.y < MinimumShadeChroma)
                    {
                        if (++threads > maxThreadSamples) return;
                        int candidate = result.Labels[i];
                        if (candidate != Unknown && tones[candidate].x > fabric.x + CloseMatch)
                        {
                            if (thread != Unknown && candidate != thread) return;
                            thread = candidate;
                        }
                    }
                    else if (p.x < fabric.x - NeutralShadeLightnessRange || p.y < 0.004f ||
                        p.y > fabric.y + WideEdge || HueDistance(p, fabric) > SeamHueRange)
                    {
                        // A shadowed seam can lose its hue almost completely.
                        // Compare it with the cloth on both sides before accepting it.
                        if (cuts == null || p.y >= MinimumShadeChroma ||
                            (p.y >= Edge && HueDistance(p, fabric) > SeamHueRange)) return;
                        darkestShadow = Mathf.Min(darkestShadow, p.x);
                    }
                }
            }
        }

        private static void FindLiningShades(Analysis result, Vector3[] lab, int[] islandMap,
            IslandShades[] islands, IReadOnlyList<int> drawGroups, Vector3[] tones, int main)
        {
            // A lining can be a solid, disconnected panel. Only infer its fabric within
            // the same mesh draw, where the main swatch covers most of the surface.
            var totals = new Dictionary<int, (int Area, int Main)>();
            for (int id = 0; id < islands.Length; id++)
            {
                int group = drawGroups[id];
                totals.TryGetValue(group, out var sum);
                totals[group] = (sum.Area + islands[id].Area, sum.Main + islands[id].Main);
            }

            var candidates = new bool[islands.Length];
            var support = new Dictionary<(int Group, int Shade), int>();
            for (int id = 0; id < islands.Length; id++)
            {
                int group = drawGroups[id];
                ref var panel = ref islands[id];
                var sum = totals[group];
                if (group < 0 || sum.Main <= sum.Area / 2 || panel.Area < sum.Area * 0.1f ||
                    !panel.HasStitchInterior || panel.DominantArea != panel.Area || panel.Related != panel.Area) continue;
                var shade = tones[panel.Dominant];
                float gap = tones[main].x - shade.x;
                if (!PaletteColors.IsNeutral(shade) || gap < 0.02f || gap > NeutralShadeLightnessRange) continue;
                candidates[id] = true;
                support.TryAdd((group, panel.Dominant), 0);
            }
            if (support.Count == 0) return;

            // Require several matching texels per panel and count each panel only once.
            // Collect all votes before applying any fallback so linings cannot vote for each other.
            const int minShadowSamples = 4;
            int fabricAnchor = SharedShade | (main + 1);
            var sources = Array.ConvertAll(result.Sources, source => PaletteColors.ToLab(source.Color));
            var matches = new int[islands.Length, tones.Length];
            for (int i = 0; i < islandMap.Length; i++)
            {
                int id = islandMap[i], label = result.Labels[i];
                if (id < 0 || label == Unknown || label == main) continue;
                if (result.Strength[i] != byte.MaxValue || (lab[i] - sources[label]).sqrMagnitude > ExactMatch * ExactMatch)
                {
                    candidates[id] = false;
                    continue;
                }
                if (result.ShadeAnchors[i] != fabricAnchor || result.ShadeWeights[i] != 127 ||
                    islands[id].Main <= islands[id].Area / 2) continue;
                if (++matches[id, label] != minShadowSamples) continue;
                var key = (drawGroups[id], label);
                if (support.TryGetValue(key, out int count)) support[key] = count + 1;
            }
            for (int id = 0; id < islands.Length; id++)
                if (candidates[id] && support[(drawGroups[id], islands[id].Dominant)] < 2) candidates[id] = false;

            // An unweighted anchor only fills automatic swatches left at their original color.
            for (int i = 0; i < islandMap.Length; i++)
            {
                int id = islandMap[i];
                if (id >= 0 && candidates[id] && result.Labels[i] != Unknown && result.ShadeAnchors[i] == 0)
                    result.ShadeAnchors[i] = (byte)(main + 1);
            }
        }

        private static void FindSmallPartShades(Analysis result, Vector3[] lab, int[] parents, int[] islandMap,
            IslandShades[] islands, int width, int main)
        {
            // A small relief can have too little interior for stitch detection. Require a compact,
            // neutral part dominated by the base, then follow only connected, gradual shading.
            var pending = new Queue<int>();
            foreach (var info in islands)
            {
                if (info.HasStitchInterior || info.Area < 2 * StitchRadius * info.Runs ||
                    info.Main <= info.Area / 2 || info.Main == info.Area ||
                    info.Chromatic != 0 || info.Related != info.Area) continue;

                Visit(info.MainSeed, info.MainSeed);
                while (pending.Count > 0)
                {
                    int i = pending.Dequeue();
                    int x = i % width;
                    if (x > 0) Visit(i, i - 1);
                    if (x + 1 < width) Visit(i, i + 1);
                    if (i >= width) Visit(i, i - width);
                    if (i + width < lab.Length) Visit(i, i + width);
                }
            }

            void Visit(int from, int to)
            {
                // Existing seam and trim anchors also stop propagation.
                if ((result.ShadeAnchors?[to] ?? 0) != 0 || !SameIsland(from, to, parents, islandMap)) return;
                float distance = (lab[from] - lab[to]).sqrMagnitude;
                if (distance > CloseMatch * CloseMatch) return;
                // A larger step must continue a ramp on at least one side. The last
                // sample of a rounded edge often has no neighbor beyond it.
                if (distance > Edge * Edge && !Continues(from, to) && !Continues(to, from)) return;
                result.SetSharedShade(to, main, 1f);
                pending.Enqueue(to);
            }

            bool Continues(int from, int to)
            {
                int step = to - from;
                int next = to + step;
                if ((uint)next >= (uint)lab.Length || (Mathf.Abs(step) == 1 && next / width != to / width) ||
                    !SameIsland(to, next, parents, islandMap)) return false;
                var change = lab[to] - lab[from];
                return Vector3.Dot(change, lab[next] - lab[to]) >= 0.25f * change.sqrMagnitude;
            }
        }

        // A differently lit panel can have its own swatch and almost none of the main
        // label. Only borrow the tint across a direct seam with a base-dominated panel.
        private static void FindFabricContinuations(Analysis result, Vector3[] lab, int[] islandMap,
            IslandShades[] islands, Vector3[] tones, int main, IReadOnlyList<(int Left, int Right)> seams)
        {
            // Include darker folds, but not unrelated neutral trim. Compare chroma
            // normalized by lightness because hue angles are unstable near grey.
            var shades = new bool[tones.Length];
            var baseKey = ColorKey(PaletteColors.ToLab(result.Sources[main].Color));
            for (int i = 0; i < shades.Length; i++)
            {
                var delta = ColorKey(PaletteColors.ToLab(result.Sources[i].Color)) - baseKey;
                shades[i] = Mathf.Abs(tones[i].x - tones[main].x) <= NeutralShadeLightnessRange &&
                    delta.y * delta.y + delta.z * delta.z <= Edge * Edge;
            }

            var votes = new (int Matches, int Total)[islands.Length];
            var mixed = new Dictionary<(int A, int B), (int Matches, int Cloth, int Total)>();
            foreach (var (left, right) in seams)
            {
                int a = islandMap[left], b = islandMap[right];
                if (a < 0 || b < 0 || a == b) continue;
                if (islands[a].HasStitchInterior && islands[a].Main > islands[a].Area / 2) Consider(left, right, b);
                if (islands[b].HasStitchInterior && islands[b].Main > islands[b].Area / 2) Consider(right, left, a);

                // Lace can take up enough of both panels that neither is
                // base-dominated. Check the cloth along their common edge.
                if (!CanShare(a) || !CanShare(b) || (islands[a].IsFabric && islands[b].IsFabric)) continue;
                if (islands[a].Main <= islands[a].Related / 2 && islands[b].Main <= islands[b].Related / 2) continue;
                var pair = a < b ? (a, b) : (b, a);
                mixed.TryGetValue(pair, out var vote);
                vote.Total++;
                bool leftBase = result.Labels[left] == main, rightBase = result.Labels[right] == main;
                if (leftBase || rightBase)
                {
                    vote.Cloth++;
                    if ((leftBase || TiedWithBase(left)) && (rightBase || TiedWithBase(right)) &&
                        EdgeDifference(lab[left], lab[right]).sqrMagnitude <= WideEdge * WideEdge)
                        vote.Matches++;
                }
                mixed[pair] = vote;
            }

            for (int id = 0; id < islands.Length; id++)
            {
                var (matches, total) = votes[id];
                if (matches >= 4 && matches * 4 >= total * 3)
                    islands[id].SeamShades = shades;
            }
            foreach (var (pair, vote) in mixed)
            {
                if (vote.Matches < 4 || vote.Cloth * 2 <= vote.Total || vote.Matches * 4 < vote.Cloth * 3) continue;
                Share(pair.A);
                Share(pair.B);
            }

            bool CanShare(int id)
            {
                ref var panel = ref islands[id];
                return panel.HasStitchInterior && panel.Related > panel.Area / 2 &&
                    panel.Main >= Mathf.Max(16, panel.Area * 0.04f);
            }

            bool TiedWithBase(int i)
            {
                if (result.Ties == null) return false;
                var tie = result.Ties[i];
                return tie.Others != 0 && (tie.Closest == main ||
                    (tie.Others & OtherColorBit(tie.Closest, main)) != 0);
            }

            void Share(int id)
            {
                ref var panel = ref islands[id];
                if (panel.IsFabric || panel.SeamShades != null) return;
                panel.SeamShades = shades;
                panel.HasMixedSeam = true;
            }

            void Consider(int body, int piece, int id)
            {
                ref var panel = ref islands[id];
                if (panel.IsFabric || !panel.HasStitchInterior || !shades[panel.Dominant] ||
                    panel.Related < panel.Area * 0.85f ||
                    panel.DominantArea < panel.Area * 0.85f) return;
                votes[id].Total++;
                if (result.Labels[body] == main && result.Labels[piece] == panel.Dominant &&
                    EdgeDifference(lab[body], lab[piece]).sqrMagnitude <= WideEdge * WideEdge)
                    votes[id].Matches++;
            }
        }

        private enum Neighbor { Other, Edge, Fabric }

        private static void FindFabricShadeAnchors(Analysis result, Vector3[] lab, int[] parents, int[] islandMap,
            IslandShades[] islands, int width, Vector3[] tones, int main)
        {
            var baseKey = ColorKey(PaletteColors.ToLab(result.Sources[main].Color));
            for (int i = 0; i < islandMap.Length; i++)
            {
                int island = islandMap[i];
                if (island < 0 || parents[i] == Outside) continue;
                ref var info = ref islands[island];
                // On thin UV strips an intentional border can occupy the entire seam search area.
                if (!info.HasStitchInterior) continue;
                if (info.SeamShades != null)
                {
                    int label = result.Labels[i];
                    if (label != Unknown && !info.SeamShades[label]) continue;
                }
                else if (!info.IsFabric)
                {
                    // A small white reflection on a different panel can resemble the base.
                    // Only follow its local swatch if the highlight retains the panel's tone.
                    if (info.Main < info.Area * 0.1f && info.DominantArea >= info.Area * 0.4f &&
                        (result.Labels[i] == main || result.Labels[i] == Unknown) &&
                        lab[i].x > tones[info.Dominant].x)
                    {
                        var pixel = PaletteColors.ToLch(lab[i]);
                        var local = tones[info.Dominant];
                        if (PaletteColors.IsNeutral(local) ? PaletteColors.IsNeutral(pixel) :
                            pixel.y >= 0.015f && Mathf.Abs(Mathf.DeltaAngle(pixel.z, local.z)) <= 45f)
                            result.SetSharedShade(i, info.Dominant, 1f);
                    }
                    continue;
                }
                float weight = FabricWeight(lab[i], tones[main]);
                if (info.HasMixedSeam)
                {
                    // A lace edge can have the same lightness as the fabric.
                    // Compare the dye after accounting for the local shading.
                    var delta = ColorKey(lab[i]) - baseKey;
                    float distance = Mathf.Sqrt(delta.y * delta.y + delta.z * delta.z);
                    float dye = Mathf.SmoothStep(1f, 0f, Mathf.InverseLerp(Edge, WideEdge, distance));
                    // In deep folds a single channel step can dominate the
                    // normalized colour. Let the lightness falloff handle them.
                    float lit = Mathf.InverseLerp(tones[main].x - NeutralShadeLightnessRange, tones[main].x, lab[i].x);
                    float end = Mathf.Clamp(tones[main].x, 0.001f, 0.25f);
                    float shadow = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.2f * end, end, lab[i].x));
                    weight = Mathf.Min(weight, shadow) * Mathf.SmoothStep(1f, dye, lit);
                }
                // Keep the seam fallback for untinted shadows. When the panel agrees, also
                // record its continuous fabric weight, without boosting stitches or trim.
                if (result.ShadeAnchors?[i] == main + 1)
                {
                    result.TrySetShadeWeight(i, weight);
                    continue;
                }
                // Use the panel tint on fine dark seams while retaining their contrast.
                if (!info.HasMixedSeam && weight < 1f && lab[i].x < tones[main].x - 0.08f && lab[i].x > tones[main].x - 0.55f &&
                    lab[i].y * lab[i].y + lab[i].z * lab[i].z < 0.065f * 0.065f)
                {
                    int x = i % width;
                    if (IsStitch(i, 1, x, width - x - 1) || IsStitch(i, width, i / width, (lab.Length - i - 1) / width))
                        weight = 1f;
                }
                result.SetSharedShade(i, main, weight);
            }

            bool IsStitch(int i, int step, int before, int after)
            {
                // Accept a dark line surrounded by fabric or at its outer UV edge.
                // Never sample pixels beyond the edge.
                var left = Support(i, -step, before);
                var right = Support(i, step, after);
                return (left == Neighbor.Fabric && right != Neighbor.Other) ||
                       (right == Neighbor.Fabric && left == Neighbor.Edge);
            }

            Neighbor Support(int i, int step, int available)
            {
                for (int offset = 1; offset <= StitchRadius; offset++)
                {
                    int j = i + step * offset;
                    if (offset > available || !SameIsland(i, j, parents, islandMap)) return Neighbor.Edge;
                    if (FabricWeight(lab[j], tones[main]) >= 0.9f) return Neighbor.Fabric;
                }
                return Neighbor.Other;
            }
        }

        private static float FabricWeight(Vector3 pixel, Vector3 tone)
        {
            // Taper the correction across the original gradient. A binary decision here
            // turns adjacent 8-bit shades into different palette colors.
            float lightness = Mathf.Abs(pixel.x - tone.x);
            float chroma = Mathf.Sqrt(pixel.y * pixel.y + pixel.z * pixel.z);
            return Mathf.SmoothStep(1f, 0f, Mathf.InverseLerp(0.16f, 0.25f, lightness)) *
                   Mathf.SmoothStep(1f, 0f, Mathf.InverseLerp(MinimumShadeChroma, 0.05f, chroma));
        }

        internal static bool MatchingSeamTones(Vector3 x, Vector3 y) =>
            Mathf.Min(x.y, y.y) >= MinimumShadeChroma &&
            Mathf.Abs(Mathf.DeltaAngle(x.z, y.z)) <= SeamHueRange &&
            Mathf.Abs(x.x - y.x) <= 0.33f && Mathf.Min(x.y, y.y) >= 0.4f * Mathf.Max(x.y, y.y);

        private static void FindChromaticSeams(Analysis result, Vector3[] lab, int[] parents, int[] islandMap,
            IslandShades[] islands, Vector3[] tones, IReadOnlyList<(int Left, int Right)> seams, int[,] counts)
        {
            // Only relax the hue tolerance for different faces joined by real mesh edges.
            // Count all samples, including neutral trim, against the required agreement.
            var votes = new Dictionary<(int A, int B), (int Matches, int Total)>();
            foreach (var (left, right) in seams)
            {
                int a = islandMap[left], b = islandMap[right];
                if (a < 0 || b < 0 || a == b || parents[left] == Outside || parents[right] == Outside) continue;
                var pair = a < b ? (a, b) : (b, a);
                votes.TryGetValue(pair, out var vote);
                vote.Total++;
                var x = PaletteColors.ToLch(lab[left]);
                var y = PaletteColors.ToLch(lab[right]);
                if (MatchingSeamTones(x, y))
                    vote.Matches++;
                votes[pair] = vote;
            }

            int islandCount = islands.Length;
            var groups = new int[islandCount];
            Array.Fill(groups, -1);
            foreach (var (pair, vote) in votes)
                if (vote.Matches >= 4 && vote.Matches * 4 >= vote.Total * 3 &&
                    islands[pair.A].Chromatic > islands[pair.A].Area / 2 &&
                    islands[pair.B].Chromatic > islands[pair.B].Area / 2)
                    Join(groups, pair.A, pair.B);

            // Prefer a well-represented lit face over a larger area in shadow.
            var totals = new int[islandCount];
            var anchors = new int[islandCount];
            Array.Fill(anchors, -1);
            for (int island = 0; island < islandCount; island++)
            {
                if (groups[island] == -1) continue;
                int group = RootOf(groups, island);
                totals[group] += islands[island].Area;
                if (group == island) continue;
                for (int label = 0; label < tones.Length; label++)
                    counts[group, label] += counts[island, label];
            }
            for (int group = 0; group < groups.Length; group++)
            {
                if (groups[group] >= -1) continue;
                for (int label = 0; label < tones.Length; label++)
                {
                    if (tones[label].y < MinimumShadeChroma || counts[group, label] < totals[group] * 0.15f) continue;
                    if (anchors[group] < 0 || tones[label].x > tones[anchors[group]].x) anchors[group] = label;
                }
            }
            // Small, neutral end pieces can be misclassified as the shaded face of a strap.
            var trim = new bool[islandCount];
            foreach (var (pair, vote) in votes)
            {
                if (vote.Total < 4) continue;
                CheckTrim(pair.A, pair.B);
                CheckTrim(pair.B, pair.A);
            }
            for (int i = 0; i < islandMap.Length; i++)
            {
                int island = islandMap[i];
                if (island < 0 || parents[i] == Outside) continue;
                if (trim[island]) result.SetSharedShade(i, PreserveTrim, 1f);
                if (groups[island] == -1) continue;
                int anchor = anchors[RootOf(groups, island)];
                if (anchor < 0) continue;
                var pixel = PaletteColors.ToLch(lab[i]);
                float hueGap = Mathf.Abs(Mathf.DeltaAngle(pixel.z, tones[anchor].z));
                float weight = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.023f, 0.043f, pixel.y)) *
                               Mathf.SmoothStep(1f, 0f, Mathf.InverseLerp(SeamHueRange, 45f, hueGap));
                result.SetSharedShade(i, anchor, weight);
            }

            void CheckTrim(int end, int face)
            {
                int group = RootOf(groups, face);
                if (anchors[group] >= 0 && islands[end].Chromatic * 5 < islands[end].Area &&
                    islands[end].Area * 5 < totals[group])
                    trim[end] = true;
            }
        }

        private static void FindNeutralShadeAnchors(Analysis result, Vector3[] lab, int width, int height, int[] parents,
            int[] islandMap, Region[] regions, Vector3[] tones, IReadOnlyList<(int Left, int Right)> seamTexels)
        {
            if (seamTexels == null || seamTexels.Count == 0) return;
            var anchors = new byte[tones.Length];
            Array.Fill(anchors, Unknown);
            for (int i = 0; i < tones.Length; i++)
            {
                if (!PaletteColors.IsNeutral(tones[i])) continue;
                float bestShare = 1.5f * result.Shares[i];
                for (int j = 0; j < tones.Length; j++)
                {
                    float lightnessGap = tones[j].x - tones[i].x;
                    if (!PaletteColors.IsNeutral(tones[j]) || lightnessGap < 0.02f ||
                        lightnessGap > NeutralShadeLightnessRange || result.Shares[j] <= bestShare ||
                        Mathf.Abs(tones[i].y - tones[j].y) > NeutralShadeChromaRange) continue;
                    bestShare = result.Shares[j];
                    anchors[i] = (byte)j;
                }
            }

            bool hasMatchingSeam = false;
            foreach (var (left, right) in seamTexels)
            {
                byte leftLabel = result.Labels[left];
                byte rightLabel = result.Labels[right];
                if (leftLabel == Unknown || rightLabel == Unknown || leftLabel == rightLabel ||
                    result.Strength[left] < 192 || result.Strength[right] < 192 ||
                    (lab[left] - lab[right]).sqrMagnitude > 0.012f * 0.012f) continue;
                if (anchors[leftLabel] != Unknown)
                    Consider(left, anchors[leftLabel] == rightLabel);
                if (anchors[rightLabel] != Unknown)
                    Consider(right, anchors[rightLabel] == leftLabel);
            }
            if (!hasMatchingSeam) return;

            for (int i = 0; i < regions.Length; i++)
            {
                ref Region region = ref regions[i];
                // Match the entire shadow region when several points across a real mesh seam
                // agree on the original texture color and on the neighboring base assignment.
                if (region.ShadeSeamSamples < 3 || region.ShadeSeamSamples * 2 < region.SeamSamples)
                    region.SeamAnchor = 0;
            }

            for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                int index = y * width + x;
                if (result.Labels[index] == Unknown) continue;
                if (x + 1 < width && SameIsland(index, index + 1, parents, islandMap))
                    FindContinuation(index, index + 1);
                if (y + 1 < height && SameIsland(index, index + width, parents, islandMap))
                    FindContinuation(index, index + width);
            }

            for (int i = 0; i < result.Labels.Length; i++)
            {
                if (result.Labels[i] == Unknown) continue;
                ref Region region = ref regions[parents[i]];
                byte anchor = region.SeamAnchor;
                if (anchor == 0 && region.AdjacentSamples >= 3 && region.AdjacentAnchor != Unknown)
                    anchor = region.AdjacentAnchor;
                if (anchor == 0) continue;
                result.ShadeAnchors ??= new byte[result.Labels.Length];
                result.ShadeAnchors[i] = anchor;
            }

            void Consider(int shade, bool matchesAnchor)
            {
                ref Region region = ref regions[parents[shade]];
                region.SeamSamples++;
                if (!matchesAnchor) return;
                region.ShadeSeamSamples++;
                // All pixels in the region share this label, including any shade override.
                region.SeamAnchor = (byte)(anchors[result.Labels[shade]] + 1);
                hasMatchingSeam = true;
            }

            void FindContinuation(int left, int right)
            {
                int leftLabel = result.Labels[left];
                int rightLabel = result.Labels[right];
                if (rightLabel == Unknown ||
                    (lab[left] - lab[right]).sqrMagnitude > 0.012f * 0.012f) return;
                int leftRoot = parents[left];
                int rightRoot = parents[right];
                if (leftRoot == rightRoot) return;
                ref Region leftRegion = ref regions[leftRoot];
                ref Region rightRegion = ref regions[rightRoot];
                // Follow one smooth transition within this UV island. Only regions supported
                // directly by the seam can supply a tint to prevent it spreading through chains.
                PreferSeamAnchor(ref leftRegion, leftLabel, rightRegion, rightLabel);
                PreferSeamAnchor(ref rightRegion, rightLabel, leftRegion, leftLabel);
            }

            void PreferSeamAnchor(ref Region shade, int shadeLabel, Region neighbor, int neighborLabel)
            {
                int anchor = neighbor.SeamAnchor - 1;
                if (anchor < 0 || shadeLabel == anchor || shade.SeamAnchor != 0 ||
                    tones[shadeLabel].y > 0.035f ||
                    Mathf.Abs(tones[shadeLabel].x - tones[neighborLabel].x) > 0.08f ||
                    shade.Area > neighbor.Area * 2f) return;
                shade.AdjacentSamples++;
                shade.AdjacentAnchor = shade.AdjacentAnchor == 0 || shade.AdjacentAnchor == neighbor.SeamAnchor
                    ? neighbor.SeamAnchor
                    : Unknown;
            }
        }

        private static bool FindStrengthTransitions(Analysis result, Vector3[] lab, int width, int height,
            byte[] edges, int[] parents, int[] islandMap, Region[] regions)
        {
            var transitions = new List<(int Left, int Right)>();
            bool hasGradients = false;
            for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                int index = y * width + x;
                if (Candidate(index) == Unknown) continue;
                if (x > 0 && x + 2 < width)
                    Seed(index, 1, width, y, height, RightEdge);
                if (y > 0 && y + 2 < height)
                    Seed(index, width, 1, x, width, UpperEdge);
            }

            // Only smooth unresolved transitions. A confirmed gradient needs the full
            // tint on both sides, including the texels at the neutral threshold.
            var pending = new Queue<(int Index, float Midpoint)>();
            foreach (var (left, right) in transitions)
            {
                if (regions[parents[left]].GradientSamples >= MinimumGradientSamples ||
                    regions[parents[right]].GradientSamples >= MinimumGradientSamples ||
                    result.Labels[left] == Unknown || result.Labels[right] == Unknown) continue;
                float midpoint = (result.Strength[left] + result.Strength[right]) * 0.5f;
                Enqueue(left, midpoint);
                Enqueue(right, midpoint);
            }

            // Fade a change in correction strength into both sides of the boundary. Stay within
            // each original region, so its assigned color and any actual texture edges are kept.
            int radius = Mathf.Max(2, Mathf.RoundToInt(Mathf.Max(width, height) / 64f));
            for (int distance = 0; distance < radius && pending.Count > 0; distance++)
            {
                float weight = 1f - Mathf.SmoothStep(0f, 1f, (float)distance / radius);
                int count = pending.Count;
                for (int i = 0; i < count; i++)
                {
                    var (index, midpoint) = pending.Dequeue();
                    result.Strength[index] = (byte)Mathf.RoundToInt(Mathf.Lerp(result.Strength[index], midpoint, weight));
                    if (distance + 1 >= radius) continue;
                    int root = parents[index];
                    int x = index % width;
                    if (x > 0) Extend(index - 1, root, midpoint);
                    if (x + 1 < width) Extend(index + 1, root, midpoint);
                    if (index >= width) Extend(index - width, root, midpoint);
                    if (index + width < parents.Length) Extend(index + width, root, midpoint);
                }
            }

            return hasGradients;

            byte Candidate(int index) => result.Labels[index] != Unknown ? result.Labels[index] :
                (result.Ties?[index].Others ?? 0) != 0 ? result.Ties[index].Closest : Unknown;

            void Seed(int index, int step, int tangent, int line, int lineCount, byte direction)
            {
                int next = index + step;
                if (((edges[index] ^ edges[next]) & Neutral) == 0 || result.Strength[index] == result.Strength[next] ||
                    Candidate(index) != Candidate(next) ||
                    !SameIsland(index, next, parents, islandMap) ||
                    !SameIsland(index, index - step, parents, islandMap) ||
                    !SameIsland(index, next + step, parents, islandMap) ||
                    HasEdgeSupport(index, step, tangent, line, lineCount, direction, edges, parents, islandMap) ||
                    !Gentle(index - step, index) || !Gentle(index, next) || !Gentle(next, next + step)) return;

                transitions.Add((index, next));
                // A continuous ramp can be split by the neutral threshold. Resolve a
                // close tie only with direct evidence from an unambiguous neighbour.
                int strong = result.Strength[index] > result.Strength[next] ? index : next;
                int weak = strong == index ? next : index;
                if (result.Strength[strong] != byte.MaxValue || result.Ties == null ||
                    result.Ties[strong].Others != 0 || result.Ties[weak].Others == 0) return;
                if (++regions[parents[weak]].GradientSamples >= MinimumGradientSamples)
                    hasGradients = true;
            }

            bool Gentle(int left, int right) => EdgeDifference(lab[left], lab[right]).sqrMagnitude <= GentleStep * GentleStep;

            void Extend(int index, int root, float midpoint)
            {
                if ((edges[index] & TransitionVisited) == 0 && parents[index] == root)
                    Enqueue(index, midpoint);
            }

            void Enqueue(int index, float midpoint)
            {
                if ((edges[index] & TransitionVisited) != 0) return;
                edges[index] |= TransitionVisited;
                pending.Enqueue((index, midpoint));
            }
        }

        // Keep classification confidence for palette scoring, shade detection and
        // edge fitting. Only the final mask uses the gradient's full correction.
        private static void ApplyGradientTints(Analysis result, Vector3[] lab, int[] parents, Region[] regions,
            IReadOnlyList<(int Left, int Right)> seams)
        {
            var joins = new Dictionary<int, (byte Anchor, int Matches, int Total)>();
            if (seams != null)
                foreach (var (left, right) in seams)
                {
                    if (parents[left] == Outside || parents[right] == Outside) continue;
                    CheckSeam(left, right);
                    CheckSeam(right, left);
                }

            for (int i = 0; i < lab.Length; i++)
            {
                if (parents[i] == Outside || result.Ties[i].Others == 0 ||
                    (result.ShadeAnchors?[i] ?? 0) != 0 || (result.EdgePairs?[i] ?? 0) != 0 ||
                    (result.Patterns?.ModelAt(i) ?? 0) != 0) continue;
                int root = parents[i];
                if (regions[root].GradientSamples >= MinimumGradientSamples)
                {
                    result.Labels[i] = result.Ties[i].Closest;
                    result.Strength[i] = byte.MaxValue;
                }
                else if (joins.TryGetValue(root, out var join) && join.Anchor != Unknown &&
                    join.Matches >= MinimumGradientSamples && join.Matches * 4 >= join.Total * 3)
                {
                    // Weighted shared shades always carry a nonzero weight. A shared
                    // anchor without a weight identifies a continuous gradient seam.
                    result.ShadeAnchors ??= new byte[lab.Length];
                    result.ShadeAnchors[i] = (byte)(SharedShade | (join.Anchor + 1));
                }
            }

            // Follow one real mesh seam, never a chain of neighbouring UV islands.
            // The adjoining piece must already consider the gradient a plausible tint.
            void CheckSeam(int piece, int neighbor)
            {
                var tie = result.Ties[piece];
                if (tie.Others == 0) return;
                int root = parents[piece];
                if (regions[root].GradientSamples >= MinimumGradientSamples) return;
                joins.TryGetValue(root, out var join);
                join.Total++;
                byte label = result.Ties[neighbor].Closest;
                if (regions[parents[neighbor]].GradientSamples >= MinimumGradientSamples &&
                    (label == tie.Closest || (tie.Others & OtherColorBit(tie.Closest, label)) != 0) &&
                    (lab[piece] - lab[neighbor]).sqrMagnitude <= 0.012f * 0.012f)
                {
                    join.Anchor = join.Matches == 0 || join.Anchor == label ? label : Unknown;
                    join.Matches++;
                }
                joins[root] = join;
            }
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

        private static void Assign(ref Region region, Vector3[] keys, Vector3[] tones, bool[,] related)
        {
            var matches = ColorMatches.Empty;
            var shades = ColorMatches.Empty;
            var tone = PaletteColors.ToLch(PaletteColors.ToLab(RegionColor(region)));
            for (int i = 0; i < keys.Length; i++)
            {
                float distance = (region.Key - keys[i]).sqrMagnitude;
                matches.Consider(i, distance);
                if (tone.y >= MinimumShadeChroma && distance <= CloseMatch * CloseMatch &&
                    HueDistance(tone, tones[i]) <= ShadeHueRange && PaletteColors.AreRelatedChromaticTones(tone, tones[i]))
                    shades.Consider(i, distance);
            }

            // Use a clearly matching hue for shading even when the nearest swatch is a muted
            // color of similar brightness. Competing shades still use the normal assignment.
            region.ShadeLabel = Unknown;
            if (shades.Closest >= 0 && shades.RunnerUp < 0)
            {
                float hueAdvantage = HueDistance(tone, tones[matches.Closest]) - HueDistance(tone, tones[shades.Closest]);
                bool weakMatch = matches.Best > ExactMatch * ExactMatch;
                bool canReplace = weakMatch && (PaletteColors.IsNeutral(tones[matches.Closest]) ||
                    hueAdvantage >= ShadeHueAdvantage);
                if (shades.Closest == matches.Closest || canReplace)
                    region.ShadeLabel = (byte)shades.Closest;
            }

            // Give a coherent region one correction. Reduce it when the palette does not describe the region.
            float distanceToClosest = Mathf.Sqrt(matches.Best);
            float proximity = 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(CloseMatch, 0.16f, distanceToClosest));
            float certainty = 1f;
            region.AlternateLabel = Unknown;
            if (matches.RunnerUp >= 0)
            {
                float secondDistance = Mathf.Sqrt(matches.Second);
                float gap = secondDistance - distanceToClosest;
                if (secondDistance <= CloseMatch && gap < DistinctMatch)
                {
                    if (related[matches.Closest, matches.RunnerUp])
                    {
                        region.Label = (byte)matches.Closest;
                        region.AlternateLabel = (byte)matches.RunnerUp;
                        return;
                    }

                    // A third plausible swatch may be locked or have a different target.
                    float limit = distanceToClosest + DistinctMatch;
                    byte others = 0;
                    for (int i = 0; i < keys.Length; i++)
                        if (i != matches.Closest && (region.Key - keys[i]).sqrMagnitude < limit * limit)
                            others |= OtherColorBit(matches.Closest, i);
                    region.Tie = ((byte)matches.Closest, others);
                }
                certainty = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.002f, DistinctMatch, gap));
            }
            region.Strength = (byte)Mathf.RoundToInt(255f * proximity * certainty);
            region.Label = region.Strength == 0 ? Unknown : (byte)matches.Closest;
        }

        // The best label is already stored separately, leaving seven possible alternatives.
        internal static byte OtherColorBit(int closest, int other) => (byte)(1 << (other < closest ? other : other - 1));

        private static float HueDistance(Vector3 left, Vector3 right) => Mathf.Abs(Mathf.DeltaAngle(left.z, right.z));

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

        private static Region[] CompactRegions(int[] parents)
        {
            // Number roots in pixel order to preserve accumulation and palette tie-breaking.
            // Negative IDs still terminate RootOf while we propagate them to the children.
            int count = 0;
            for (int i = 0; i < parents.Length; i++)
                if (parents[i] < 0 && parents[i] != Outside)
                    parents[i] = ~count++;

            for (int i = 0; i < parents.Length; i++)
                if (parents[i] >= 0)
                    parents[i] = parents[RootOf(parents, i)];

            // Reuse the forest as a direct pixel-to-region map from here on.
            for (int i = 0; i < parents.Length; i++)
                if (parents[i] != Outside)
                    parents[i] = ~parents[i];
            return new Region[count];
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
