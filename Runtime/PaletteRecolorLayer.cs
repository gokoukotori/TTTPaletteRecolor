using System;
using System.Runtime.CompilerServices;
using nadena.dev.ndmf;
using net.rs64.TexTransTool.MultiLayerImage;
using UnityEngine;
using Object = UnityEngine.Object;

[assembly: InternalsVisibleTo("TTTPaletteRecolor.Editor")]
[assembly: InternalsVisibleTo("TTTPaletteRecolor.Editor.Tests")]

namespace TTTPaletteRecolor
{
    [Serializable]
    internal struct PaletteMapping
    {
        internal const int KeepOriginalRole = 4;

        [SerializeField] private Color source;
        [SerializeField] private Color target;
        [SerializeField] private float share;
        [SerializeField] private int role;

        internal Color Source => source;
        internal Color Target => target;
        internal float Share => share;
        internal int Role => role;

        internal PaletteMapping(Color source, Color target, float share, int role = 0)
        {
            this.source = source;
            this.target = target;
            this.share = share;
            this.role = role;
        }
    }

    [DisallowMultipleComponent]
    [RequireComponent(typeof(ExternalToolAsLayer))]
    [AddComponentMenu(PaletteRecolorLayer.MenuPath)]
    public sealed class PaletteRecolorLayer : MonoBehaviour, IExternalToolCanBehaveAsGrabLayerV1, INDMFEditorOnly
    {
        internal const string MenuPath = "Gokoukotori/TTT Palette Recolor/配色補正レイヤー";

        [SerializeField] private PaletteMapping[] mappings = Array.Empty<PaletteMapping>();
        [SerializeField, Range(0f, 1f)] private float lightness = 1f;
        [SerializeField] private Color baseColor;
        [SerializeField] private string presetId;
        [SerializeField] private Color secondaryColor;
        [SerializeField] private Color accentColor;
        [SerializeField] private Color detailColor;
        [SerializeField] private string harmonyRuleId;
        [SerializeField] private Color harmonyBaseColor;
        [SerializeField] private bool keepHarmonyBase = true;
        [SerializeField] private UvIslandId[] selectedUvIslands = Array.Empty<UvIslandId>();

        internal PaletteMapping[] Mappings => mappings;
        internal float Lightness => lightness;
        internal Color BaseColor => baseColor;
        internal string PresetId => presetId;
        internal Color SecondaryColor => secondaryColor;
        internal Color AccentColor => accentColor;
        internal Color DetailColor => detailColor;
        internal string HarmonyRuleId => harmonyRuleId;
        internal Color HarmonyBaseColor => harmonyBaseColor;
        internal bool KeepHarmonyBase => keepHarmonyBase;
        internal UvIslandId[] SelectedUvIslands => selectedUvIslands ?? Array.Empty<UvIslandId>();

        internal void SetSelectedUvIslands(UvIslandId[] islands) => selectedUvIslands = islands;

        internal void SetMappings(PaletteMapping[] value, float targetLightness)
        {
            mappings = value;
            lightness = targetLightness;
        }

        public void GrabBlending(RenderTexture canvas)
        {
            if (!enabled || !PaletteRecolorRenderer.HasChanges(mappings)) return;

            var parentCanvas = GetComponentInParent<MultiLayerImageCanvas>();
            var coverage = UvCoverageMask.Create(parentCanvas, canvas.width, canvas.height, out _, selectedUvIslands);
            if (!coverage) return;

            var descriptor = canvas.descriptor;
            descriptor.enableRandomWrite = false;
            descriptor.depthBufferBits = 0;
            descriptor.useMipMap = false;
            descriptor.autoGenerateMips = false;
            RenderTexture result = null;
            try
            {
                result = RenderTexture.GetTemporary(descriptor);
                PaletteRecolorRenderer.Draw(canvas, result, coverage, mappings, lightness);
                Graphics.CopyTexture(result, canvas);
            }
            finally
            {
                if (result) RenderTexture.ReleaseTemporary(result);
                Object.DestroyImmediate(coverage);
            }
        }
    }

    internal static class PaletteRecolorRenderer
    {
        private const string ShaderName = "Hidden/TTTPaletteRecolor/Recolor";
        private static readonly int SourceColors = Shader.PropertyToID("_SourceColors");
        private static readonly int TargetColors = Shader.PropertyToID("_TargetColors");
        private static readonly int SourceLabs = Shader.PropertyToID("_SourceLabs");
        private static readonly int TargetLabs = Shader.PropertyToID("_TargetLabs");
        private static readonly int ColorCount = Shader.PropertyToID("_ColorCount");
        private static readonly int Lightness = Shader.PropertyToID("_Lightness");
        private static readonly int UvCoverage = Shader.PropertyToID("_UvCoverage");

        internal static bool HasChanges(PaletteMapping[] mappings)
        {
            foreach (var mapping in mappings)
            {
                if (mapping.Source != mapping.Target) return true;
            }
            return false;
        }

        internal static void Draw(Texture source, RenderTexture destination, Texture coverage, PaletteMapping[] mappings, float lightness)
        {
            var previous = RenderTexture.active;
            var srgbWrite = GL.sRGBWrite;
            Material material = null;
            try
            {
                // TTT's canvas stores gamma-encoded RGB in a non-sRGB texture.
                GL.sRGBWrite = false;
                if (!coverage || !HasChanges(mappings))
                {
                    Graphics.Blit(source, destination);
                    return;
                }

                var shader = Shader.Find(ShaderName);
                if (shader == null || !shader.isSupported)
                    throw new InvalidOperationException("配色補正シェーダーを使用できません。Unity の Console を確認してください。");

                material = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
                var fromColors = new Vector4[PaletteColors.MaxColors];
                var toColors = new Vector4[PaletteColors.MaxColors];
                var fromLabs = new Vector4[PaletteColors.MaxColors];
                var toLabs = new Vector4[PaletteColors.MaxColors];
                var count = Mathf.Min(mappings.Length, PaletteColors.MaxColors);
                for (int i = 0; i < count; i++)
                {
                    fromColors[i] = mappings[i].Source;
                    fromColors[i].w = mappings[i].Role == PaletteMapping.KeepOriginalRole ? 1f : 0f;
                    toColors[i] = mappings[i].Target;
                    fromLabs[i] = PaletteColors.ToLab(mappings[i].Source);
                    toLabs[i] = PaletteColors.ToLab(mappings[i].Target);
                }
                material.SetVectorArray(SourceColors, fromColors);
                material.SetVectorArray(TargetColors, toColors);
                material.SetVectorArray(SourceLabs, fromLabs);
                material.SetVectorArray(TargetLabs, toLabs);
                material.SetInt(ColorCount, count);
                material.SetFloat(Lightness, Mathf.Clamp01(lightness));
                material.SetTexture(UvCoverage, coverage);
                Graphics.Blit(source, destination, material, 0);
            }
            finally
            {
                GL.sRGBWrite = srgbWrite;
                RenderTexture.active = previous;
                if (material != null) Object.DestroyImmediate(material);
            }
        }
    }
}
