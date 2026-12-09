Shader "Hidden/TTTPaletteRecolor/Recolor"
{
    Properties
    {
        _MainTex ("Source", 2D) = "white" {}
        _UvCoverage ("UV Coverage", 2D) = "black" {}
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
            float4 _SourceColors[MAX_COLORS];
            float4 _TargetColors[MAX_COLORS];
            float4 _SourceLabs[MAX_COLORS];
            float4 _TargetLabs[MAX_COLORS];
            int _ColorCount;
            float _Lightness;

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

            // Keep this metric in sync with PaletteColors.ShadeKey.
            float3 ShadeKey(float3 lab)
            {
                return float3(lab.x * 0.4, lab.yz * (0.55 / ChromaScale(lab.x)));
            }

            float3 Transfer(float3 lab, float3 source, float3 target)
            {
                float targetLightness = lerp(source.x, target.x, _Lightness);
                float headroom = 1;
                if (lab.x < source.x)
                    headroom = lab.x / max(source.x, 0.0001);
                else if (lab.x > source.x)
                    headroom = (1 - lab.x) / max(1 - source.x, 0.0001);
                float lightness = saturate(lab.x + (targetLightness - source.x) * saturate(headroom));
                float2 sourceTone = source.yz / ChromaScale(source.x);
                float2 targetTone = target.yz / ChromaScale(target.x);
                float2 residual = lab.yz / ChromaScale(lab.x) - sourceTone;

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
                    residual = lerp(residual, rotated * scale, smoothstep(0.015, 0.055, sqrt(sourceChroma2)));
                }
                return float3(lightness, (targetTone + residual) * ChromaScale(lightness));
            }

            float4 Recolor(v2f_img input) : SV_Target
            {
                float4 original = tex2D(_MainTex, input.uv);
                if (_ColorCount == 0 || original.a == 0 || tex2D(_UvCoverage, input.uv).r < 0.5)
                    return original;

                // No automatic sRGB conversion takes place on the MLIC render texture.
                float3 lab = ToLab(original.rgb);
                float3 key = ShadeKey(lab);
                float3 delta = 0;
                float weightSum = 0;
                float closestProtectedWeight = 0;
                float closestEditableWeight = 0;
                bool changesNeutral = false;
                [loop]
                for (int i = 0; i < min(_ColorCount, MAX_COLORS); i++)
                {
                    float3 source = _SourceLabs[i].xyz;
                    float3 target = _TargetLabs[i].xyz;
                    float3 rgbDelta = _TargetColors[i].rgb - _SourceColors[i].rgb;
                    bool changed = dot(rgbDelta, rgbDelta) > 0.000000001;
                    float3 keyDelta = key - ShadeKey(source);
                    float distance2 = dot(keyDelta, keyDelta);
                    float3 pixelDelta = original.rgb - _SourceColors[i].rgb;
                    if (dot(pixelDelta, pixelDelta) < 0.000000001)
                    {
                        if (!changed)
                            return original;
                        return float4(_Lightness >= 0.99999 ? _TargetColors[i].rgb : ToSrgb(Transfer(source, source, target)), original.a);
                    }

                    // Inverse squared distance gives smooth boundaries and exact representative anchors.
                    float divisor = distance2 + 0.000001;
                    float weight = 1.0 / (divisor * divisor);
                    weightSum += weight;
                    if (_SourceColors[i].w > 0.5)
                        closestProtectedWeight = max(weight, closestProtectedWeight);
                    else
                        closestEditableWeight = max(weight, closestEditableWeight);
                    if (changed)
                    {
                        delta += (Transfer(lab, source, target) - lab) * weight;
                        changesNeutral = changesNeutral || length(source.yz) < 0.024;
                    }
                }

                if (dot(delta, delta) == 0)
                    return original;

                float strength = changesNeutral ? 1 : smoothstep(0.008, 0.024, length(lab.yz));
                if (closestProtectedWeight > 0)
                    strength *= smoothstep(1.0, 2.0, closestEditableWeight / closestProtectedWeight);
                if (strength == 0)
                    return original;

                float3 result = lab + delta * (strength / weightSum);
                return float4(ToSrgb(result), original.a);
            }
            ENDCG
        }
    }
}
