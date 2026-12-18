using System;
using System.Collections.Generic;
using UnityEngine;

namespace TTTPaletteRecolor
{
    // Two-ink prints use a shared illumination slope in OKLab. For low-chroma
    // checks the same two shader arrays hold four lightness levels and swatch IDs.
    internal sealed class PalettePatterns
    {
        // Zero is reserved for ordinary material. The shader has two arrays of 64 references.
        private const int Capacity = 64;
        internal readonly Vector4[] Light = new Vector4[Capacity];
        internal readonly Vector4[] Dark = new Vector4[Capacity];
        internal int PrintCount { get; private set; }
        internal int FirstPlaid { get; private set; } = Capacity + 1;
        private readonly int[] islands;
        private readonly byte[] models;
        private byte[] alignedModels;

        private PalettePatterns(int[] islands, int islandCount)
        {
            this.islands = islands;
            models = new byte[islandCount];
        }

        internal int ModelAt(int i) => islands[i] < 0 ? 0 : (alignedModels ?? models)[islands[i]];

        internal static PalettePatterns Analyze(Vector3[] lab, int width, int[] islands, int islandCount,
            IReadOnlyList<(int Left, int Right)> seams, Vector3 baseLab, Vector3[] tones = null)
        {
            var panels = new List<int>[islandCount];
            for (int i = 0; i < islands.Length; i++)
            {
                int island = islands[i];
                if (island < 0 || lab[i].x <= 0f) continue;
                (panels[island] ??= new List<int>()).Add(i);
            }

            PalettePatterns result = null;
            var inks = new (Vector4 Light, Vector4 Dark)[islandCount];
            List<int> inserts = null;
            List<(int Island, Vector4 Levels, Vector4 Labels)> plaids = null;
            int count = 0;
            ScanLine[] lines = null;
            for (int island = 0; island < panels.Length; island++)
            {
                var panel = panels[island];
                if (panel == null || panel.Count < 128) continue;
                if (!Fit(panel, lab, out var light, out var dark, out var mean, out var variance))
                {
                    if (tones != null && tones.Length >= 3 &&
                        FitPlaid(panel, lab, width, mean, variance, tones, out var levels, out var labels))
                        (plaids ??= new List<(int, Vector4, Vector4)>()).Add((island, levels, labels));
                    continue;
                }
                inks[island] = (light, dark);
                lines ??= new ScanLine[Mathf.Max(width, lab.Length / width)];
                var (repeats, inset) = FindBands(panel, lab, width, light, dark, lines);
                if (!repeats)
                {
                    if (inset && Vector3.Distance(light, baseLab) <= 0.018f)
                        (inserts ??= new List<int>()).Add(island);
                    continue;
                }
                result ??= new PalettePatterns(islands, islandCount);
                result.Light[count] = light;
                result.Dark[count] = dark;
                result.models[island] = (byte)++count;
                if (count == Capacity) break;
            }
            if (result == null && plaids == null) return null;
            result ??= new PalettePatterns(islands, islandCount);
            result.PrintCount = count;
            if (count > 0 && seams != null) result.AlignSeams(seams, inks);
            if (count > 0 && inserts != null) count = result.MatchInserts(inserts, inks);
            // Plaids do not supply two-ink references for cuffs or similar-part selection.
            if (plaids != null)
            {
                result.alignedModels ??= (byte[])result.models.Clone();
                result.FirstPlaid = count + 1;
                foreach (var (island, levels, labels) in plaids)
                {
                    if (count == Capacity) break;
                    result.Light[count] = levels;
                    result.Dark[count] = labels;
                    result.alignedModels[island] = (byte)++count;
                }
            }
            return result;
        }

        // Reuse a print's palette assignment for a bounded inset on the main fabric.
        // Fit the border and shadow locally, so the original texel resolves the edge.
        // Only a verified repeat may supply a colour, never another inferred inset.
        private int MatchInserts(List<int> inserts, (Vector4 Light, Vector4 Dark)[] inks)
        {
            const float tolerance = 0.012f;
            alignedModels ??= (byte[])models.Clone();
            int count = PrintCount;
            foreach (int island in inserts)
            {
                if (count == Capacity) break;
                if (alignedModels[island] != 0) continue;
                var (light, dark) = inks[island];
                // The outline must be distinguishable even without the shade slope.
                if (Project(light - dark, Vector2.zero).magnitude <= 2 * tolerance) continue;
                for (int i = 0; i < PrintCount; i++)
                {
                    // Compare the lit samples, not arbitrary shadows of the same hue.
                    if (Vector3.Distance(dark, Dark[i]) > tolerance ||
                        Vector3.Distance(dark, Light[i]) <= tolerance) continue;
                    Light[count] = light;
                    Dark[count] = dark;
                    alignedModels[island] = (byte)++count;
                    break;
                }
            }
            return count;
        }

        // Selection needs two independent detections. Borrowing a sleeve's colours
        // for a cuff should never make the cuff evidence of a second sleeve.
        internal bool SamePrint(int a, int b)
        {
            if ((uint)a >= models.Length || (uint)b >= models.Length) return false;
            int x = models[a] - 1, y = models[b] - 1;
            if (x < 0 || y < 0) return false;
            return Match((Light[x], Dark[x]), (Light[y], Dark[y]));
        }

        // Compare both inks under the better lit panel's illumination, in either order.
        private static bool Match((Vector4 Light, Vector4 Dark) x, (Vector4 Light, Vector4 Dark) y)
        {
            if (x.Light.x < y.Light.x) (x, y) = (y, x);
            var slope = new Vector2(x.Light.w, x.Dark.w);
            bool Close(Vector3 p, Vector3 q) => Mathf.Abs(p.x - q.x) < 0.18f &&
                Project(p - q, slope).sqrMagnitude < 0.006f * 0.006f;
            return (Close(x.Light, y.Light) && Close(x.Dark, y.Dark)) ||
                   (Close(x.Light, y.Dark) && Close(x.Dark, y.Light));
        }

        private void AlignSeams(IReadOnlyList<(int Left, int Right)> seams, (Vector4 Light, Vector4 Dark)[] inks)
        {
            var votes = new Dictionary<(int, int), int>();
            foreach (var (left, right) in seams)
            {
                int a = islands[left], b = islands[right];
                if (a < 0 || b < 0 || a == b || (models[a] == 0 && models[b] == 0)) continue;
                if (inks[a].Light == Vector4.zero || inks[b].Light == Vector4.zero) continue;
                var key = a < b ? (a, b) : (b, a);
                votes.TryGetValue(key, out int n);
                votes[key] = n + 1;
            }
            // A short cuff can fit the same inks without spanning two periods. Only
            // borrow from a directly connected panel with an independently verified print.
            var aligned = (byte[])models.Clone();
            foreach (var ((a, b), samples) in votes)
            {
                if (samples < 4 || !Match(inks[a], inks[b])) continue;
                PreferLitPanel(a, b);
                PreferLitPanel(b, a);
            }
            alignedModels = aligned;

            void PreferLitPanel(int panel, int other)
            {
                if (models[other] == 0) return;
                if (aligned[panel] == 0 || inks[other].Light.x > Light[aligned[panel] - 1].x)
                    aligned[panel] = models[other];
            }
        }

        private static bool Fit(List<int> panel, Vector3[] lab, out Vector4 light, out Vector4 dark,
            out Vector3 mean, out Vector3 variance)
        {
            light = dark = default;
            mean = default;
            foreach (int i in panel) mean += lab[i];
            mean /= panel.Count;

            variance = default;
            Vector2 covariance = default;
            foreach (int i in panel)
            {
                var d = lab[i] - mean;
                variance.x += d.x * d.x;
                variance.y += d.y * d.y;
                variance.z += d.z * d.z;
                covariance.x += d.y * d.x;
                covariance.y += d.z * d.x;
            }
            variance /= panel.Count;
            covariance /= panel.Count;
            if (variance.y + variance.z < 0.005f * 0.005f) return false;

            // Alternate assigning samples to inks and fitting the common shade slope.
            // Within-ink covariance ignores the brightness step across the print itself.
            Vector2 slope = default;
            var center = Project(mean, slope);
            var axis = variance.y >= variance.z ? Vector2.right : Vector2.up;
            Vector3 first = default, second = default;
            float between = 0f;
            for (int iteration = 0; iteration < 4; iteration++)
            {
                first = second = default;
                int n = 0;
                foreach (int i in panel)
                {
                    var color = lab[i];
                    if (FirstInk(color, slope, center, axis))
                    {
                        first += color;
                        n++;
                    }
                    else second += color;
                }
                if (Mathf.Min(n, panel.Count - n) < panel.Count * 0.15f) return false;
                first /= n;
                second /= panel.Count - n;
                float share = (float)n / panel.Count;
                between = share * (1f - share);
                var gap = first - second;
                float within = variance.x - between * gap.x * gap.x;
                if (within < 0.008f * 0.008f) return false;
                slope = (covariance - new Vector2(gap.y, gap.z) * (between * gap.x)) / within;
                axis = Project(gap, slope);
                center = Project((first + second) * 0.5f, slope);
            }
            float projectedVariance = variance.y + variance.z + slope.sqrMagnitude * variance.x
                - 2f * Vector2.Dot(covariance, slope);
            if (between * axis.sqrMagnitude < 0.82f * projectedVariance || slope.sqrMagnitude > 0.25f) return false;

            // Use the lit samples of each ink as its reference, keeping the per-pixel
            // lightness and colour residual for recomposition at the original resolution.
            Vector3 a = default, b = default;
            int na = 0, nb = 0;
            foreach (int i in panel)
            {
                var color = lab[i];
                if (FirstInk(color, slope, center, axis))
                {
                    if (color.x >= first.x) { a += color; na++; }
                }
                else if (color.x >= second.x) { b += color; nb++; }
            }
            if (na == 0 || nb == 0) return false;
            a /= na;
            b /= nb;
            if (a.x < b.x) (a, b) = (b, a);
            if (Project(a - b, slope).sqrMagnitude < 0.009f * 0.009f) return false;
            light = new Vector4(a.x, a.y, a.z, slope.x);
            dark = new Vector4(b.x, b.y, b.z, slope.y);
            return true;
        }

        // Low-chroma checks can have almost no separation along a hue axis. Average
        // across the other thread direction to find the two sets of dark bands.
        private static bool FitPlaid(List<int> panel, Vector3[] lab, int width, Vector3 mean, Vector3 variance,
            Vector3[] tones, out Vector4 levels, out Vector4 labels)
        {
            levels = labels = default;
            if (variance.x < 0.06f * 0.06f || variance.y + variance.z > 0.015f * 0.015f ||
                mean.y * mean.y + mean.z * mean.z > 0.04f * 0.04f) return false;

            var columns = new (float Sum, int Count)[width];
            var rows = new (float Sum, int Count)[lab.Length / width];
            foreach (int i in panel)
            {
                float d = lab[i].x - mean.x;
                ref var column = ref columns[i % width];
                ref var row = ref rows[i / width];
                column.Sum += d;
                column.Count++;
                row.Sum += d;
                row.Count++;
            }
            if (!Bands(columns, out float across) || !Bands(rows, out float down) ||
                across + down < 0.8f * variance.x) return false;

            // Measure the ground, each stripe and their crossings independently.
            // Medians exclude thin pinstripes and antialiased edges from the ink levels.
            var histogram = new int[4, 256];
            var areas = new int[4];
            foreach (int i in panel)
            {
                int group = (columns[i % width].Sum < 0 ? 1 : 0) | (rows[i / width].Sum < 0 ? 2 : 0);
                histogram[group, Mathf.Clamp(Mathf.RoundToInt(lab[i].x * 255), 0, 255)]++;
                areas[group]++;
            }
            for (int group = 0; group < 4; group++)
            {
                if (areas[group] < panel.Count * 0.02f) return false;
                int median = (areas[group] + 1) / 2;
                int bin = 0;
                while (median > histogram[group, bin]) median -= histogram[group, bin++];
                // A gradient across folds can also vary along both axes. Require
                // a repeatable tone within each part of the check.
                int support = 0;
                for (int k = Math.Max(0, bin - 6); k <= Math.Min(255, bin + 6); k++)
                    support += histogram[group, k];
                if (support < areas[group] * 0.4f) return false;
                levels[3 - group] = bin / 255f;
            }
            if (levels.y > levels.z) (levels.y, levels.z) = (levels.z, levels.y);
            if (levels.y - levels.x < 0.035f || levels.w - levels.z < 0.035f) return false;

            // Store source indices only. Roles and targets can change without reanalysis.
            float previous = -1f;
            for (int i = 0; i < 4; i++)
            {
                if (i == 2 && levels.z - levels.y < 0.035f)
                {
                    labels.z = labels.y;
                    continue;
                }
                int match = -1;
                float best = 0.075f;
                for (int j = 0; j < tones.Length; j++)
                {
                    float gap = Mathf.Abs(tones[j].x - levels[i]);
                    if (tones[j].y > 0.05f || tones[j].x <= previous || gap >= best) continue;
                    best = gap;
                    match = j;
                }
                if (match < 0) return false;
                labels[i] = match;
                previous = tones[match].x;
            }
            return true;

            bool Bands((float Sum, int Count)[] lines, out float energy)
            {
                energy = 0;
                foreach (var (sum, n) in lines)
                    if (n > 0) energy += sum * sum / n;
                energy /= panel.Count;
                if (energy < variance.x * 0.1f) return false;
                float threshold = -0.75f * Mathf.Sqrt(energy);
                int runs = 0, span = 0;
                for (int i = 0; i < lines.Length; i++)
                {
                    lines[i].Sum -= threshold * lines[i].Count;
                    if (lines[i].Sum >= 0) span = 0;
                    else if (++span == 2) runs++;
                }
                return runs >= 3;
            }
        }

        private static Vector2 Project(Vector3 color, Vector2 slope) =>
            new Vector2(color.y, color.z) - slope * color.x;

        // Keep the same operation order as Dot(Project(color, slope) - center, axis).
        // This test runs once per pixel on each iteration and again on both scan axes.
        private static bool FirstInk(Vector3 color, Vector2 slope, Vector2 center, Vector2 axis) =>
            (color.y - slope.x * color.x - center.x) * axis.x +
            (color.z - slope.y * color.x - center.y) * axis.y > 0f;

        private struct ScanLine
        {
            private int last, edge, previousWidth, earlierWidth, comparisons, matches;
            private bool ink;
            internal bool Used => last != 0;
            internal bool Periodic => matches >= 2 && matches * 5 >= comparisons * 3;
            internal bool Inset { get; private set; }

            internal void Add(int position, bool next)
            {
                if (!Used || position != last)
                    edge = previousWidth = earlierWidth = 0;
                else if (next != ink)
                {
                    int span = position - edge;
                    // A light-dark-light run within one continuous piece of fabric.
                    if (next && edge != 0 && span >= 2) Inset = true;
                    // Compare alternating runs, so the two inks may have unequal widths.
                    if (earlierWidth != 0)
                    {
                        comparisons++;
                        if (span >= 2 && Mathf.Abs(span - earlierWidth) <= Mathf.Max(1, span / 4)) matches++;
                    }
                    earlierWidth = previousWidth;
                    previousWidth = edge == 0 ? 0 : span;
                    edge = position;
                }
                ink = next;
                last = position + 1;
            }
        }

        private static (bool Repeats, bool Inset) FindBands(List<int> panel, Vector3[] lab, int width,
            Vector4 light, Vector4 dark, ScanLine[] lines)
        {
            var slope = new Vector2(light.w, dark.w);
            var axis = Project(light - dark, slope);
            var center = Project((light + dark) * 0.5f, slope);
            // Demand several independent scan lines with two repetitions, not just
            // two colour clusters (e.g. one bright trim or one dark fold).
            bool inset = false;
            bool repeats = Scan(false) || Scan(true);
            return (repeats, inset);

            bool Scan(bool vertical)
            {
                Array.Clear(lines, 0, lines.Length);
                foreach (int i in panel)
                {
                    int x = i % width, y = i / width;
                    bool ink = FirstInk(lab[i], slope, center, axis);
                    lines[vertical ? x : y].Add(vertical ? y : x, ink);
                }
                int active = 0, repeated = 0, bounded = 0;
                foreach (var line in lines)
                {
                    if (line.Used) active++;
                    if (line.Periodic) repeated++;
                    if (line.Inset) bounded++;
                }
                if (bounded >= 4 && bounded * 4 >= active) inset = true;
                return repeated >= 4 && repeated * 4 >= active;
            }
        }
    }
}
