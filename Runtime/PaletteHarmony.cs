using System;
using UnityEngine;

namespace TTTPaletteRecolor
{
    internal static class PaletteHarmony
    {
        internal const string DefaultRuleId = "triad";

        internal readonly struct HarmonyRule
        {
            internal readonly string Id;
            internal readonly string Label;
            internal readonly bool CanAdjustBase;
            private readonly Func<Basis, Color[]> generate;

            internal HarmonyRule(string id, string label, Func<Basis, Color[]> generate, bool canAdjustBase = false)
            {
                Id = id;
                Label = label;
                CanAdjustBase = canAdjustBase;
                this.generate = generate;
            }

            internal Color[] Generate(Color seed, PaletteColors.SourceColor[] sources, bool keepBase)
            {
                var basis = new Basis(seed, sources, keepBase || !CanAdjustBase);
                var colors = generate(basis);
                if (basis.KeepBase)
                    colors[0] = basis.Seed;
                return colors;
            }
        }

        // The tone presets and hue templates are approximations in OKLCH.
        internal static readonly HarmonyRule[] Rules =
        {
            new("analogous", "色相環/類似色", b => Wheel(b, -28f, 28f, 14f)),
            new("complementary", "色相環/ダイアード（補色）", b => Wheel(b, 180f, 180f, 0f)),
            new("split-complementary", "色相環/分裂補色", b => Wheel(b, 150f, 210f, 0f)),
            new(DefaultRuleId, "色相環/トライアド", b => Wheel(b, 120f, 240f, 0f)),
            new("square", "色相環/正方形テトラード", b => Wheel(b, 90f, 180f, 270f)),
            new("rectangle", "色相環/長方形テトラード", b => Wheel(b, 60f, 180f, 240f)),
            new("double-split-complementary", "色相環/両分裂補色", b => Wheel(b, 24f, 180f, 204f)),
            new("accented-analogous", "色相環/類似色＋補色アクセント", b => Wheel(b, -27f, 180f, 27f)),

            new("monochromatic", "階調/モノクロマティック", b => Wheel(b, 0f, 0f, 0f)),
            new("tone-on-tone", "階調/トーン・オン・トーン",
                b => new[] { b.Seed, b.Shift(0f, .6f, .68f), b.Shift(0f, .25f, .9f), b.Shift(0f, -.41f, .78f) }),
            new("dominant-color", "階調/ドミナントカラー", b => Wheel(b, -12f, 12f, 6f)),
            new("camaieu", "階調/カマイユ",
                b => new[] { b.Seed, b.Shift(-4f, .11f, .94f), b.Shift(5f, .03f, 1.06f), b.Shift(3f, -.09f, .86f) }),
            new("faux-camaieu", "階調/フォ・カマイユ",
                b => new[] { b.Seed, b.Shift(-14f, .18f, .86f), b.Shift(19f, .08f, 1.1f), b.Shift(10f, -.16f, .74f) }),
            new("tints", "階調/ティント（白寄り）",
                b => new[] { b.Seed, b.Shift(0f, .32f, .76f), b.Shift(0f, .55f, .54f), b.Shift(0f, .79f, .29f) }),
            new("tones", "階調/トーン（灰寄り）",
                b => new[] { b.Seed, Muted(b, .7f), Muted(b, .45f), Muted(b, .2f) }),
            new("shades", "階調/シェード（黒寄り）",
                b => new[] { b.Seed, b.Shift(0f, -.17f, .89f), b.Shift(0f, -.36f, .74f), b.Shift(0f, -.58f, .45f) }),
            new("tint-tone-shade", "階調/ティント・トーン・シェード",
                b => new[] { b.Seed, b.Shift(0f, .53f, .52f), Muted(b, .51f), b.Shift(0f, -.43f, .64f) }),

            new("tone-in-tone", "トーン配色/トーン・イン・トーン",
                b => new[] { b.Seed, b.Shift(43f, .08f, .9f), b.Shift(-42f, -.06f, 1.08f), b.Shift(19f, -.12f, .82f) }),
            new("dominant-tone", "トーン配色/ドミナントトーン", DominantTone, true),
            new("tonal", "トーン配色/トーナル",
                b => ProfilePalette(b, .61f, .065f, .085f, 32f, -42f, 14f), true),
            new("natural", "明暗と寒暖/ナチュラルハーモニー", b => Natural(b, 1f)),
            new("complex", "明暗と寒暖/コンプレックスハーモニー", b => Natural(b, -1f)),
            new("warm-cool", "明暗と寒暖/寒暖対比", WarmCool),
            new("bicolor", "差し色/ビコロール", Bicolor),
            new("tricolor", "差し色/トリコロール",
                b => new[] { b.Seed, b.Shift(180f, .02f, .87f), Gray(.96f), Gray(.72f) }),
            new("achromatic-accent", "差し色/無彩色＋差し色", AchromaticAccent, true),

            Profile("vivid", "ビビッド", .64f, .24f, .074f),
            Profile("strong", "ストロング", .59f, .18f, .096f),
            Profile("bright", "ブライト", .75f, .16f, .081f),
            Profile("deep", "ディープ", .44f, .16f, .092f),
            Profile("light", "ライト", .82f, .104f, .073f),
            Profile("soft", "ソフト", .69f, .09f, .087f),
            Profile("dull", "ダル", .57f, .085f, .082f),
            Profile("dark", "ダーク", .35f, .073f, .078f),
            Profile("pale", "ペール", .9f, .05f, .041f),
            Profile("light-grayish", "ライトグレイッシュ", .79f, .038f, .083f),
            Profile("grayish", "グレイッシュ", .55f, .029f, .085f),
            Profile("dark-grayish", "ダークグレイッシュ", .33f, .025f, .074f),

            new("matsuda-i", "松田テンプレート風/i型", b => Wheel(b, -6f, 6f, 0f)),
            new("matsuda-v", "松田テンプレート風/V型", b => Wheel(b, -37f, 37f, 18f)),
            new("matsuda-l", "松田テンプレート風/L型", b => Wheel(b, 75f, 112f, -5f)),
            new("matsuda-i-opposite", "松田テンプレート風/I型", b => Wheel(b, 177f, 185f, 5f)),
            new("matsuda-t", "松田テンプレート風/T型", b => Wheel(b, -76f, 79f, 42f)),
            new("matsuda-y", "松田テンプレート風/Y型", b => Wheel(b, 145f, 213f, 180f)),
            new("matsuda-x", "松田テンプレート風/X型", b => Wheel(b, 34f, 153f, 208f)),
            new("matsuda-n", "松田テンプレート風/N型（無彩色）", Grayscale, true),
        };

        internal static Color[] Generate(string ruleId, Color seed, PaletteColors.SourceColor[] sources, bool keepBase)
        {
            int index = Array.FindIndex(Rules, rule => rule.Id == ruleId);
            var rule = index >= 0 ? Rules[index] : Array.Find(Rules, candidate => candidate.Id == DefaultRuleId);
            return rule.Generate(seed, sources, keepBase);
        }

        private static Color[] Wheel(Basis basis, float pairHue, float accentHue, float detailHue) =>
            new[]
            {
                basis.Seed,
                basis.Shift(pairHue, .28f, .74f),
                basis.Shift(accentHue, .08f, 1.08f),
                basis.Shift(detailHue, -.31f, .64f),
            };

        private static HarmonyRule Profile(string id, string label, float lightness, float chroma, float spread) =>
            new(id, "PCCS風トーン/" + label,
                basis => ProfilePalette(basis, lightness, chroma, spread, -24f, 32f, 10f), true);

        private static Color[] ProfilePalette(Basis basis, float lightness, float chroma, float spread,
            float pairHue, float accentHue, float detailHue) =>
            new[]
            {
                basis.At(0f, lightness, chroma),
                basis.At(pairHue, lightness + spread, chroma * .77f),
                basis.At(accentHue, lightness - spread * .18f, chroma * 1.06f),
                basis.At(detailHue, lightness - spread * .9f, chroma * .68f),
            };

        private static Color Muted(Basis basis, float chromaRatio) =>
            basis.At(0f, Mathf.Lerp(.59f, basis.Lightness, chromaRatio), basis.Chroma * chromaRatio);

        private static Color[] DominantTone(Basis basis)
        {
            const float lightness = .67f;
            const float chroma = .11f;
            return new[]
            {
                basis.At(0f, lightness, chroma),
                basis.At(54f, lightness, chroma),
                basis.At(108f, lightness, chroma),
                basis.At(-32f, lightness, chroma),
            };
        }

        private static Color[] Natural(Basis basis, float direction) =>
            new[]
            {
                basis.Seed,
                NaturalTone(basis, -27f, direction, .78f),
                NaturalTone(basis, 30f, direction, 1f),
                NaturalTone(basis, 55f, direction, .72f),
            };

        private static Color NaturalTone(Basis basis, float hueOffset, float direction, float chromaRatio)
        {
            const float yellow = 110f;
            float relativeLightness = Mathf.Cos((basis.Hue + hueOffset - yellow) * Mathf.Deg2Rad) -
                Mathf.Cos((basis.Hue - yellow) * Mathf.Deg2Rad);
            return basis.At(hueOffset, basis.Lightness + direction * .16f * relativeLightness,
                basis.Chroma * chromaRatio);
        }

        private static Color[] WarmCool(Basis basis)
        {
            const float warm = 58f;
            const float cool = 240f;
            float warmOffset = Mathf.DeltaAngle(basis.Hue, warm);
            float coolOffset = Mathf.DeltaAngle(basis.Hue, cool);
            float contrasting = Mathf.Abs(warmOffset) < Mathf.Abs(coolOffset) ? coolOffset : warmOffset;
            return new[]
            {
                basis.Seed,
                basis.Shift(contrasting, .24f, .71f),
                basis.Shift(contrasting + 23f, .06f, 1.1f),
                basis.Shift(0f, -.26f, .68f),
            };
        }

        private static Color[] Bicolor(Basis basis)
        {
            float contrasting = basis.Lightness > .62f ? .24f : .9f;
            return new[]
            {
                basis.Seed,
                Gray(contrasting),
                basis.Shift(0f, .25f, .85f),
                Gray(Mathf.Lerp(contrasting, .55f, .29f)),
            };
        }

        private static Color[] AchromaticAccent(Basis basis)
        {
            var colors = Grayscale(basis);
            if (!basis.SeedHasHue)
                colors[2] = basis.At(0f, .61f, basis.Chroma);
            else if (!basis.KeepBase)
                colors[2] = basis.Seed;
            return colors;
        }

        private static Color[] Grayscale(Basis basis)
        {
            float lightness = basis.Lightness;
            return new[]
            {
                Gray(lightness),
                Gray(Mathf.Lerp(lightness, .97f, .7f)),
                Gray(Mathf.Lerp(lightness, .57f, .5f)),
                Gray(Mathf.Lerp(lightness, .14f, .74f)),
            };
        }

        private static Color Gray(float lightness) => PaletteColors.Tone(lightness, 0f, 0f);

        internal readonly struct Basis
        {
            internal readonly Color Seed;
            internal readonly float Lightness;
            internal readonly float Chroma;
            internal readonly float Hue;
            internal readonly bool SeedHasHue;
            internal readonly bool KeepBase;
            private readonly bool hasHue;

            internal Basis(Color seed, PaletteColors.SourceColor[] sources, bool keepBase)
            {
                Seed = seed;
                KeepBase = keepBase;
                var tone = PaletteColors.ToLch(PaletteColors.ToLab(seed));
                Lightness = tone.x;
                SeedHasHue = !PaletteColors.IsNeutral(tone);
                if (SeedHasHue)
                {
                    hasHue = true;
                    Chroma = tone.y;
                    Hue = tone.z;
                    return;
                }

                // Use the most prevalent chromatic UV color to orient a gray seed's hue wheel.
                float bestShare = float.NegativeInfinity;
                if (sources != null)
                {
                    foreach (var source in sources)
                    {
                        if (source.Share <= bestShare)
                            continue;
                        var candidate = PaletteColors.ToLch(PaletteColors.ToLab(source.Color));
                        if (PaletteColors.IsNeutral(candidate))
                            continue;
                        tone = candidate;
                        bestShare = source.Share;
                    }
                }
                hasHue = !PaletteColors.IsNeutral(tone);
                Chroma = hasHue ? Mathf.Min(tone.y, .14f) : 0f;
                Hue = hasHue ? tone.z : 0f;
            }

            internal Color At(float hueOffset, float lightness, float chroma) =>
                PaletteColors.Tone(lightness, hasHue ? chroma : 0f, Hue + hueOffset);

            internal Color Shift(float hueOffset, float lightnessFraction, float chromaRatio)
            {
                float extreme = lightnessFraction >= 0f ? .97f : .04f;
                float lightness = Mathf.Lerp(Lightness, extreme, Mathf.Abs(lightnessFraction));
                return At(hueOffset, lightness, Chroma * chromaRatio);
            }
        }
    }
}
