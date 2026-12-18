Shader "Hidden/TTTPaletteRecolor/Recolor"
{
    Properties
    {
        _MainTex ("Source", 2D) = "white" {}
        _UvCoverage ("UV Coverage", 2D) = "black" {}
        _UvOccupancy ("All Used UVs", 2D) = "black" {}
        _Regions ("Color Regions", 2D) = "black" {}
    }

    SubShader
    {
        Cull Off ZWrite Off ZTest Always

        Pass
        {
            CGPROGRAM
            #pragma target 3.5
            #pragma vertex vert_img
            #pragma fragment Recolor
            #include "UnityCG.cginc"

            #define MAX_COLORS 8
            sampler2D _MainTex;
            sampler2D _UvCoverage;
            sampler2D _UvOccupancy;
            sampler2D _Regions;
            float4 _UvCoverage_TexelSize;
            float4 _Regions_TexelSize;
            float4 _SourceLabs[MAX_COLORS];
            float4 _TargetLabs[MAX_COLORS];
            float4 _EdgeSources[MAX_COLORS];
            float4 _EdgeDeltas[MAX_COLORS];
            float4 _PatternLight[64];
            float4 _PatternDark[64];
            float4 _PatternBase;
            float4 _PatternPair; // xyz: pair colour, w: first model reserved for insets
            int _FirstPlaid;
            int _ColorCount;
            float _Lightness;
            float _PadUvEdges;
            float2 _RepeatAxes;

            float3 ToLinear(float3 c)
            {
                c = saturate(c);
                return lerp(c / 12.92, pow((c + 0.055) / 1.055, 2.4), step(0.04045, c));
            }

            float3 ToGamma(float3 c)
            {
                c = saturate(c);
                return lerp(c * 12.92, 1.055 * pow(c, 1.0 / 2.4) - 0.055, step(0.0031308, c));
            }

            float3 ToLab(float3 rgb)
            {
                float3 linearColor = ToLinear(rgb);
                float l = pow(max(dot(float3(0.4122214708, 0.5363325363, 0.0514459929), linearColor), 0), 1.0 / 3.0);
                float m = pow(max(dot(float3(0.2119034982, 0.6806995451, 0.1073969566), linearColor), 0), 1.0 / 3.0);
                float s = pow(max(dot(float3(0.0883024619, 0.2817188376, 0.6299787005), linearColor), 0), 1.0 / 3.0);
                return float3(
                    0.2104542553 * l + 0.7936177850 * m - 0.0040720468 * s,
                    1.9779984951 * l - 2.4285922050 * m + 0.4505937099 * s,
                    0.0259040371 * l + 0.7827717662 * m - 0.8086757660 * s);
            }

            float3 ToLinearRgb(float3 lab)
            {
                float l = lab.x + 0.3963377774 * lab.y + 0.2158037573 * lab.z;
                float m = lab.x - 0.1055613458 * lab.y - 0.0638541728 * lab.z;
                float s = lab.x - 0.0894841775 * lab.y - 1.2914855480 * lab.z;
                l = l * l * l;
                m = m * m * m;
                s = s * s * s;
                return float3(
                    4.0767416621 * l - 3.3077115913 * m + 0.2309699292 * s,
                    -1.2684380046 * l + 2.6097574011 * m - 0.3413193965 * s,
                    -0.0041960863 * l - 0.7034186147 * m + 1.7076147010 * s);
            }

            bool InGamut(float3 rgb)
            {
                return all(rgb >= -0.000001) && all(rgb <= 1.000001);
            }

            float3 ToSrgb(float3 lab)
            {
                float3 rgb = ToLinearRgb(lab);
                if (!InGamut(rgb))
                {
                    float lower = 0;
                    float upper = 1;
                    [unroll]
                    for (int i = 0; i < 9; i++)
                    {
                        float mid = (lower + upper) * 0.5;
                        if (InGamut(ToLinearRgb(float3(lab.x, lab.yz * mid))))
                            lower = mid;
                        else
                            upper = mid;
                    }
                    rgb = ToLinearRgb(float3(lab.x, lab.yz * lower));
                }
                return ToGamma(rgb);
            }

            float ChromaScale(float lightness)
            {
                return sqrt(lightness * lightness + 0.04);
            }

            float3 Transfer(float3 lab, float3 source, float3 target, bool continuousShade = false)
            {
                float targetLightness = lerp(source.x, target.x, _Lightness);
                float shift = targetLightness - source.x;
                // Limit a shift only at the end of the range it moves toward. Tapering on
                // the opposite side can amplify an almost flat highlight into a hard band.
                float headroom = shift < 0
                    ? lab.x / max(source.x, 0.0001)
                    : (1 - lab.x) / max(1 - source.x, 0.0001);
                float lightness = saturate(lab.x + shift * saturate(headroom));
                float2 sourceTone = source.yz / ChromaScale(source.x);
                float2 targetTone = target.yz / ChromaScale(target.x);
                float inputScale = ChromaScale(lab.x);
                float outputScale = ChromaScale(lightness);
                float2 residual = lab.yz / inputScale - sourceTone;

                // Carry the original hue variation along with the representative color's rotation.
                float sourceChroma2 = dot(sourceTone, sourceTone);
                float targetChroma2 = dot(targetTone, targetTone);
                if (sourceChroma2 > 0.00001 && targetChroma2 > 0.00001)
                {
                    float denom = sqrt(sourceChroma2 * targetChroma2);
                    float cosine = dot(sourceTone, targetTone) / denom;
                    float sine = (sourceTone.x * targetTone.y - sourceTone.y * targetTone.x) / denom;
                    float2 rotated = float2(cosine * residual.x - sine * residual.y, sine * residual.x + cosine * residual.y);
                    float scale = clamp(sqrt(targetChroma2 / sourceChroma2), 0.35, 2.5);
                    // A brighter, more saturated dye can amplify tiny block-compression
                    // errors twice. Preserve small chroma differences at their input
                    // magnitude while keeping the full rotation and the lightness detail.
                    float gainLimit = inputScale / outputScale;
                    // A fold loses chroma along the dye axis. Keep that loss
                    // from increasing the gain on tiny compression differences.
                    float2 variation = residual;
                    if (continuousShade)
                        variation += sourceTone * saturate(-dot(residual, sourceTone) / sourceChroma2);
                    scale = lerp(min(scale, gainLimit), scale, smoothstep(0.012, 0.04, length(variation) * inputScale));
                    residual = lerp(residual, rotated * scale, smoothstep(0.015, 0.055, sqrt(sourceChroma2)));
                }
                return float3(lightness, (targetTone + residual) * outputScale);
            }

            float3 PlaidInk(float3 lab, int ink, int ground)
            {
                float4 source = _SourceLabs[ink];
                if (source.w <= 0) return lab;
                float3 target = _TargetLabs[ink].xyz;
                if (source.w == 1 && ink != ground)
                {
                    // Automatic swatches may be brighter than the ground. Apply the
                    // ground's lightness change to keep the crossing darker than either stripe.
                    float level = source.x;
                    if (_SourceLabs[ground].w == 1)
                        level *= _TargetLabs[ground].x / max(_SourceLabs[ground].x, 0.001);
                    target.yz *= ChromaScale(level) / ChromaScale(target.x);
                    target.x = level;
                }
                return Transfer(lab, source.xyz, target);
            }

            float3 Plaid(float3 lab, int panel)
            {
                // These four stops are ordered by lightness, from intersection to ground.
                // Resolve them on the input texel so a coarse mask cannot cut into a stripe.
                float4 levels = _PatternLight[panel];
                int4 inks = (int4)_PatternDark[panel];
                int i = lab.x < levels.y ? 0 : (lab.x < levels.z ? 1 : 2);
                float t = (lab.x - levels[i]) / max(0.001, levels[i + 1] - levels[i]);
                return lerp(PlaidInk(lab, inks[i], inks.w), PlaidInk(lab, inks[i + 1], inks.w),
                    smoothstep(0.15, 0.85, t));
            }

            struct RegionBlend
            {
                uint labels;
                float coverage;
                float support;
                float shadeSupport;
                float3 delta;
                float3 shadeDelta;
            };

            float ChannelRange(float3 rgb)
            {
                return max(rgb.r, max(rgb.g, rgb.b)) - min(rgb.r, min(rgb.g, rgb.b));
            }

            void AccumulateRegion(float2 uv, float weight, float3 original, float3 lab, inout RegionBlend blend)
            {
                if (weight == 0) return;
                float2 halfTexel = _Regions_TexelSize.xy * 0.5;
                uv = clamp(uv, halfTexel, 1 - halfTexel);
                float4 region = tex2Dlod(_Regions, float4(uv, 0, 0));
                // A tap outside the UV footprint has no color assignment to blend.
                if (region.b < 0.5) return;
                blend.coverage += weight;
                int packedLabel = (int)round(region.x * 255.0);
                int packedAnchor = (int)round(region.a * 255.0);
                int index = packedLabel & 15;
                int shade = packedAnchor & 143;
                int anchor = (shade & 127) - 1;
                int model = (packedLabel >> 4) | (packedAnchor & 112);
                float strength = region.y;
                // Only suppress uncertainty when every close candidate changes to the same color.
                int weightOrAlternatives = (int)round(region.b * 255.0) & 127;
                if (shade == 0 && weightOrAlternatives != 0 && index < _ColorCount)
                {
                    int sameTarget = (int)_TargetLabs[min(index, _ColorCount - 1)].w;
                    if ((sameTarget & weightOrAlternatives) == weightOrAlternatives) strength = 1;
                }
                bool assigned = index < _ColorCount && strength > 0;
                float mode = assigned ? _SourceLabs[min(index, _ColorCount - 1)].w : 0;
                // A stitch can be narrower than a mask texel. Resolve the thread
                // and cloth on the original image instead of matching a blurred tap.
                bool stitch = model >= 120 && anchor >= 0 && anchor < _ColorCount &&
                    (model & 7) < _ColorCount && mode >= 0 && mode <= 1;
                if (stitch)
                {
                    index = model & 7;
                    strength = 1;
                    assigned = true;
                    mode = _SourceLabs[index].w;
                }
                float3 sampleColor = tex2Dlod(_MainTex, float4(uv, 0, 0)).rgb;
                float3 difference = original - sampleColor;
                // High-resolution edges restrict interpolation of the coarser region mask.
                float similarity = stitch ? 1 : exp2(-160.0 * dot(difference, difference));
                float colorWeight = weight * similarity;
                blend.support += colorWeight;

                // Recover stronger shading of the same color without pulling in gray or white trim.
                float colorRange = min(ChannelRange(original), ChannelRange(sampleColor));
                float shadeWeight = colorWeight;
                if (colorRange > 0.025 && similarity < 1)
                {
                    float scale = dot(difference, sampleColor) / max(dot(sampleColor, sampleColor), 0.0001);
                    float3 shadeDifference = difference - scale * sampleColor;
                    float shadeSimilarity = exp2(-160.0 * dot(shadeDifference, shadeDifference));
                    shadeWeight = weight * max(similarity, shadeSimilarity * smoothstep(0.025, 0.075, colorRange));
                }
                // A dark stitch in light fabric can be narrower than the analysis texture.
                // Keep it dark when both colors are neutral and all taps agree on the fabric.
                if ((shade & 128) != 0)
                {
                    float range = max(ChannelRange(original), ChannelRange(sampleColor));
                    float neutral = 1 - smoothstep(0.075, 0.14, range);
                    float contrast = max(abs(difference.r), max(abs(difference.g), abs(difference.b)));
                    shadeWeight = max(shadeWeight, weight * neutral * (1 - smoothstep(0.20, 0.34, contrast)));
                }
                blend.shadeSupport += shadeWeight;

                if (shade == 128 && mode >= 0 && mode <= 1) return; // Neutral end piece.
                float inherited = 0;
                // A neutral seam can fill an untinted shadow even from an explicit base.
                // Between two automatic tints, only matching fabric contributes a weight.
                if (stitch)
                {
                    inherited = 1 - smoothstep(_SourceLabs[anchor].x, _SourceLabs[index].x, lab.x);
                }
                else if (anchor >= 0 && anchor < _ColorCount && mode >= 0 && mode <= 1)
                {
                    float anchorMode = _SourceLabs[anchor].w;
                    bool sharedShade = (shade & 128) != 0;
                    // A continuous gradient follows the fabric even when its tint is manual.
                    // An explicit choice on this side of the seam still wins.
                    if (sharedShade && weightOrAlternatives == 0)
                        inherited = 1;
                    else if (!sharedShade && assigned && mode == 0 && anchorMode > 0)
                        inherited = 1;
                    else if ((sharedShade && anchorMode >= 0 && anchorMode <= 1) || (mode == 1 && anchorMode == 1))
                        inherited = weightOrAlternatives / 127.0;
                }
                float3 correction = 0;
                if (assigned && inherited < 1)
                {
                    blend.labels |= 1u << index;
                    if (mode > 0)
                        correction = (Transfer(lab, _SourceLabs[index].xyz, _TargetLabs[index].xyz) - lab)
                            * (strength * (1 - inherited));
                }
                if (inherited > 0)
                {
                    blend.labels |= 1u << anchor;
                    if (_SourceLabs[anchor].w > 0)
                    {
                        bool gradient = (shade & 128) != 0 && weightOrAlternatives == 0;
                        float3 delta = Transfer(lab, _SourceLabs[anchor].xyz, _TargetLabs[anchor].xyz, gradient) - lab;
                        // Fade brightening on the original texel to avoid lifting
                        // near-black folds. Transfer already scales darkening.
                        if (gradient)
                        {
                            float end = clamp(_SourceLabs[anchor].x, 0.001, 0.25);
                            float fade = smoothstep(0.2 * end, end, lab.x);
                            delta *= float3(delta.x > 0 ? fade : 1, fade, fade);
                        }
                        correction += delta * inherited;
                    }
                }
                blend.delta += correction * colorWeight;
                blend.shadeDelta += correction * shadeWeight;
            }

            float SwatchDistance2(float3 d, float shadow)
            {
                d -= shadow * ((d.r + d.g + d.b) / 3);
                return dot(d, d);
            }

            float SampleDistance2(float2 uv, float3 source, float shadow)
            {
                return SwatchDistance2(tex2Dlod(_MainTex, float4(uv, 0, 0)).rgb - source, shadow);
            }

            float4 RecolorTexel(float2 uv, float4 original)
            {
                float3 lab = ToLab(original.rgb);
                float4 region = tex2Dlod(_Regions, float4(uv, 0, 0));
                int packedLabel = (int)round(region.x * 255.0);
                int packedAnchor = (int)round(region.a * 255.0);
                int model = (packedLabel >> 4) | (packedAnchor & 112);
                if (model > 0 && model < 120 && (packedAnchor & 143) != 128 && region.b >= 0.5)
                {
                    int label = packedLabel & 15;
                    float mode = label < _ColorCount ? _SourceLabs[min(label, _ColorCount - 1)].w : 0;
                    if (model > 64)
                    {
                        int left = (model >> 3) & 7;
                        int right = model & 7;
                        // A mixed sample can be weakly assigned to an unrelated manual
                        // swatch. Protect an actual third colour at the mask sample.
                        bool explicitTrim = label != left && label != right && (mode < 0 || mode > 1);
                        if (explicitTrim)
                        {
                            float2 centerUv = (floor(uv * _Regions_TexelSize.zw) + 0.5) * _Regions_TexelSize.xy;
                            float3 d = tex2Dlod(_MainTex, float4(centerUv, 0, 0)).rgb - _EdgeSources[min(label, _ColorCount - 1)].rgb;
                            explicitTrim = dot(d, d) <= 0.12 * 0.12;
                        }
                        // Recover the mix from the full-size gamma-encoded texel,
                        // retaining the original alpha and colour residual.
                        if (right < _ColorCount && !explicitTrim)
                        {
                            float3 axis = _EdgeSources[right].rgb - _EdgeSources[left].rgb;
                            float3 offset = original.rgb - _EdgeSources[left].rgb;
                            float span2 = dot(axis, axis);
                            float t = saturate(dot(offset, axis) / max(span2, 1e-7));
                            float3 residual = offset - t * axis;
                            if (dot(residual, residual) <= 0.05 * 0.05)
                            {
                                // With nearby inks, an ordinary fabric shadow can project
                                // halfway along the RGB segment. Measure the dye separately
                                // from the shared change in brightness when it is distinct.
                                float shadow = 0;
                                float3 dye = axis - (axis.r + axis.g + axis.b) / 3;
                                float dye2 = dot(dye, dye);
                                bool nearbyDyes = span2 < 0.5 * 0.5 && dye2 > 0.05 * 0.05;
                                if (nearbyDyes)
                                {
                                    float dyeMix = saturate(dot(offset, dye) / dye2);
                                    float3 shade = offset - dyeMix * axis;
                                    // Require darkening in all channels. A highlight or
                                    // an unrelated hue is not evidence of a cast shadow.
                                    shadow = smoothstep(0, 0.01, -max(shade.r, max(shade.g, shade.b)));
                                    t = lerp(t, dyeMix, shadow);
                                }
                                float3 mixed = original.rgb + lerp(_EdgeDeltas[left].rgb, _EdgeDeltas[right].rgb, t);
                                // A solid face may be a slightly different shade from its
                                // swatch. Keep its normal transfer right up to the edge.
                                float margin = 0.12 * min(1, sqrt(span2));
                                int side = t < 0.5 ? left : right;
                                float3 source = _EdgeSources[side].rgb;
                                float d2 = SwatchDistance2(original.rgb - source, shadow);
                                // On a shaded face use dye coverage, not distance to the
                                // lit swatch. Leave highlights on the ordinary edge blend.
                                float shadedFace = nearbyDyes ? smoothstep(0, 0.01, _SourceLabs[side].x - lab.x) : 0;
                                float face = 1 - lerp(smoothstep(margin, 2 * margin, sqrt(d2)),
                                                      smoothstep(0.2, 0.4, min(t, 1 - t)), shadedFace);
                                if (d2 > 1e-7 && face > 0)
                                {
                                    // If the actual swatch is visible next to this pixel,
                                    // even a weak mixture must use the two-colour blend.
                                    float2 dx = float2(_Regions_TexelSize.x, 0);
                                    float2 dy = float2(0, _Regions_TexelSize.y);
                                    float nearest = min(min(SampleDistance2(uv - dx, source, shadow), SampleDistance2(uv + dx, source, shadow)),
                                                        min(SampleDistance2(uv - dy, source, shadow), SampleDistance2(uv + dy, source, shadow)));
                                    float support = saturate(nearest / d2);
                                    face *= lerp(support, smoothstep(0, 0.6, support), shadedFace);
                                    float3 solid = _SourceLabs[side].w > 0
                                        ? ToSrgb(Transfer(lab, _SourceLabs[side].xyz, _TargetLabs[side].xyz)) : original.rgb;
                                    mixed = lerp(mixed, solid, face);
                                }
                                return float4(saturate(mixed), original.a);
                            }
                        }
                    }
                    else if (model >= _FirstPlaid)
                    {
                        bool explicitDetail = (mode < 0 || mode > 1) && all((int4)_PatternDark[model - 1] != label);
                        if (!explicitDetail && dot(lab.yz, lab.yz) < 0.05 * 0.05)
                            return float4(ToSrgb(Plaid(lab, model - 1)), original.a);
                    }
                    else if (_PatternBase.w > 0 && mode >= 0 && mode <= 1)
                    {
                        int panel = model - 1;
                        // Evaluate the fitted inks on the original texel. Upscaling a binary
                        // analysis mask would turn a fine printed edge into a staircase.
                        float4 a = _PatternLight[panel];
                        float4 b = _PatternDark[panel];
                        float2 slope = float2(a.w, b.w);
                        float2 axis = b.yz - a.yz - slope * (b.x - a.x);
                        float2 projected = lab.yz - a.yz - slope * (lab.x - a.x);
                        float position = saturate(dot(projected, axis) / max(dot(axis, axis), 1e-7));
                        float2 error = projected - position * axis;
                        const float tolerance = 0.012;
                        // On a fold the dark ink can gain more chroma than the shared
                        // slope predicts. Discount only that gain, bounded by the drop
                        // in lightness. Keep hue deviations and the stripe mix intact.
                        if (panel < _PatternPair.w && position >= 1 && lab.x < b.x)
                        {
                            float2 dye = b.yz / max(length(b.yz), tolerance);
                            float gain = min(tolerance, 0.2 * (b.x - lab.x));
                            error -= dye * clamp(dot(error, dye), 0, gain);
                        }
                        float error2 = dot(error, error);
                        // An inset outline may be darker than both inks but keep its
                        // original chroma. Accept that edge without extrapolating the shadow.
                        if (panel >= _PatternPair.w && lab.x < b.x)
                        {
                            float2 outline = lab.yz - lerp(a.yz, b.yz, position);
                            error2 = min(error2, dot(outline, outline));
                        }
                        // An unrelated embroidered detail may occupy the same UV island.
                        if (error2 < tolerance * tolerance)
                        {
                            float mixInk = smoothstep(0.22, 0.78, position);
                            float3 source = lerp(a.xyz, b.xyz, mixInk);
                            float3 target = lerp(_PatternBase.xyz, _PatternPair.xyz, mixInk);
                            return float4(ToSrgb(Transfer(lab, source, target)), original.a);
                        }
                    }
                }
                float2 grid = uv * _Regions_TexelSize.zw - 0.5;
                float2 fraction = frac(grid);
                float2 stepUv = _Regions_TexelSize.xy;
                float2 center = (floor(grid) + 0.5) * stepUv;
                RegionBlend blend = (RegionBlend)0;
                AccumulateRegion(center, (1 - fraction.x) * (1 - fraction.y), original.rgb, lab, blend);
                AccumulateRegion(center + float2(stepUv.x, 0), fraction.x * (1 - fraction.y), original.rgb, lab, blend);
                AccumulateRegion(center + float2(0, stepUv.y), (1 - fraction.x) * fraction.y, original.rgb, lab, blend);
                AccumulateRegion(center + stepUv, fraction.x * fraction.y, original.rgb, lab, blend);
                // Retain color-guided boundaries between distinct labels, including locked trim.
                bool singleLabel = (blend.labels & (blend.labels - 1u)) == 0;
                float3 delta = singleLabel ? blend.shadeDelta : blend.delta;
                if (dot(delta, delta) == 0)
                    return original;

                // Leave color closer to the source when no nearby mask sample is a strong match.
                float support = singleLabel ? blend.shadeSupport : blend.support;
                return float4(ToSrgb(lab + delta / max(support, 0.3 * blend.coverage)), original.a);
            }

            float4 Recolor(v2f_img input) : SV_Target
            {
                float2 uv = input.uv;
                float4 original = tex2D(_MainTex, uv);
                if (_ColorCount == 0) return original;
                if (tex2D(_UvCoverage, uv).r >= 0.5)
                    return original.a > 0 ? RecolorTexel(uv, original) : original;
                if (_PadUvEdges == 0 || tex2D(_UvOccupancy, uv).r >= 0.5)
                    return original;

                // Bilinear filtering reads one texel beyond a UV edge. Fill this padding from a
                // nearby corrected texel, unless an unselected island can also sample the padding.
                float bestScore = 4;
                float2 bestUv = uv;
                float4 bestColor = original;
                float2 halfTexel = _UvCoverage_TexelSize.xy * 0.5;
                [loop]
                for (int y = -1; y <= 1; y++)
                [loop]
                for (int x = -1; x <= 1; x++)
                {
                    if (x == 0 && y == 0) continue;
                    float2 offset = float2(x, y);
                    float2 tap = uv + offset * _UvCoverage_TexelSize.xy;
                    tap = lerp(clamp(tap, halfTexel, 1 - halfTexel), frac(tap), _RepeatAxes);
                    if (tex2Dlod(_UvCoverage, float4(tap, 0, 0)).r < 0.5)
                    {
                        if (tex2Dlod(_UvOccupancy, float4(tap, 0, 0)).r >= 0.5) return original;
                        continue;
                    }
                    float4 sampleColor = tex2Dlod(_MainTex, float4(tap, 0, 0));
                    if (sampleColor.a == 0) continue;
                    float3 difference = original.rgb - sampleColor.rgb;
                    float score = dot(difference, difference) + 0.02 * dot(offset, offset);
                    if (score >= bestScore) continue;
                    bestScore = score;
                    bestUv = tap;
                    bestColor = sampleColor;
                }
                if (bestScore == 4) return original;
                float3 padded = RecolorTexel(bestUv, bestColor).rgb;
                return any(padded != bestColor.rgb) ? float4(padded, original.a) : original;
            }
            ENDCG
        }
    }
}
