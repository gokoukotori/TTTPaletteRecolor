using System;
using System.Collections.Generic;
using System.Linq;
using net.rs64.TexTransTool.MultiLayerImage;
using UnityEngine;

namespace TTTPaletteRecolor.Editor
{
    // This analysis always sees the whole atlas. Restricting it to the selection
    // would remove the very islands we want to find.
    internal sealed class PalettePartMask
    {
        private readonly UvIslandId[] ids;
        private readonly float[,] colors;
        private readonly PalettePatterns patterns;
        private readonly List<(int a, int b)> continuations = new();
        internal readonly int[] Map;
        internal int Count => ids.Length;

        internal bool Matches(MultiLayerImageCanvas canvas) =>
            ids.SequenceEqual(UvCoverageMask.FindIslands(canvas).Select(island => island.Id));

        internal PalettePartMask(MultiLayerImageCanvas canvas, int width, int height, Color32[] pixels)
        {
            var seams = new List<(int Left, int Right)>();
            Map = UvCoverageMask.CreateIslandMap(canvas, width, height, null, seams, out var islands);
            ids = islands.Select(island => island.Id).ToArray();
            var coverage = Array.ConvertAll(Map, i => i < 0 ? (byte)0 : byte.MaxValue);
            var regions = PaletteRegions.Analyze(pixels, width, height, coverage, islandMap: Map, seamTexels: seams);
            patterns = regions.Patterns;
            colors = new float[Count, regions.Sources.Length];
            var area = new int[Count];
            for (int i = 0; i < Map.Length; i++)
            {
                int island = Map[i];
                if (island < 0 || pixels[i].a < 13) continue;
                area[island]++;
                int label = regions.Labels[i];
                if (label != PaletteRegions.Unknown)
                    colors[island, label] += regions.Strength[i] / 255f;
            }
            for (int i = 0; i < Count; i++)
            for (int c = 0; c < regions.Sources.Length; c++)
                colors[i, c] /= Mathf.Max(1, area[i]);

            // Hidden reverse faces have no visual descriptor. Only bridge a real
            // mesh seam when the original colours agree along most of its length.
            var votes = new Dictionary<(int, int), (int matches, int total)>();
            foreach (var (left, right) in seams)
            {
                int a = Map[left], b = Map[right];
                var pair = a < b ? (a, b) : (b, a);
                votes.TryGetValue(pair, out var vote);
                vote.total++;
                if (pixels[left].a >= 13 && pixels[right].a >= 13)
                {
                    var x = PaletteColors.ToLab(pixels[left]);
                    var y = PaletteColors.ToLab(pixels[right]);
                    if ((x - y).sqrMagnitude <= 0.012f * 0.012f ||
                        PaletteRegions.MatchingSeamTones(PaletteColors.ToLch(x), PaletteColors.ToLch(y)))
                        vote.matches++;
                }
                votes[pair] = vote;
            }
            foreach (var (pair, vote) in votes)
                if (vote.matches >= 4 && vote.matches * 4 >= vote.total * 3)
                    continuations.Add(pair);
        }

        internal UvIslandId[] Expand(UvIslandId[] selection, float[] features)
        {
            int dimensions = Count > 0 ? features.Length / Count : 0;
            if ((dimensions != 384 && dimensions != 768) || dimensions * Count != features.Length)
                throw new InvalidOperationException("DINOv3 の特徴量のサイズが不正です。");

            var chosen = new HashSet<UvIslandId>(selection);
            var seeds = new HashSet<int>();
            for (int i = 0; i < Count; i++)
                if (chosen.Contains(ids[i])) seeds.Add(i);
            if (seeds.Count == 0) return selection;
            var visible = new bool[Count];
            for (int i = 0; i < Count; i++)
            for (int j = 0; j < dimensions && !visible[i]; j++)
                visible[i] = features[i * dimensions + j] != 0f;
            var references = new HashSet<int>(seeds.Where(i => visible[i]));
            foreach (var (a, b) in continuations)
            {
                if (seeds.Contains(a) && !visible[a] && visible[b]) references.Add(b);
                if (seeds.Contains(b) && !visible[b] && visible[a]) references.Add(a);
            }
            var matches = new HashSet<int>(references);
            for (int i = 0; i < Count; i++)
            {
                if (!visible[i] || references.Contains(i)) continue;
                foreach (int seed in references)
                {
                    // Reject small trim sharing DINO patches with the surrounding cloth.
                    float overlap = 0;
                    for (int c = 0; c < colors.GetLength(1); c++)
                        overlap += Mathf.Min(colors[seed, c], colors[i, c]);
                    // The same print in deep shadow can have a different swatch histogram.
                    // It still has to match the visible part's DINO descriptor below.
                    if (overlap < 0.70f && patterns?.SamePrint(seed, i) != true) continue;
                    float similarity = 0;
                    for (int j = 0; j < dimensions; j++)
                        similarity += features[seed * dimensions + j] * features[i * dimensions + j];
                    if (similarity >= 0.90f)
                    {
                        matches.Add(i);
                        break;
                    }
                }
            }
            // Stop after one hop from a visible face. A second hop can reach
            // the back of a metal end piece through the back of a strap.
            var extended = new HashSet<int>(matches);
            foreach (var (a, b) in continuations)
            {
                if (matches.Contains(a) && !visible[b]) extended.Add(b);
                if (matches.Contains(b) && !visible[a]) extended.Add(a);
            }
            var result = new List<UvIslandId>(selection);
            foreach (int index in extended.OrderBy(index => index))
                if (chosen.Add(ids[index])) result.Add(ids[index]);
            return result.ToArray();
        }
    }
}
