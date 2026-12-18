using System;
using System.Collections.Generic;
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
        internal const int BaseRole = 1;
        internal const int KeepOriginalRole = 4;
        internal const int ManualRole = 5;
        internal const int DetailRole = 6;

        [SerializeField] private Color source;
        [SerializeField] private Color target;
        [SerializeField] private float share;
        [SerializeField] private int role;

        internal Color Source => source;
        internal Color Target => target;
        internal float Share => share;
        internal int Role => role;
        internal bool ChangesColor => role != KeepOriginalRole && source != target;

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

        [Serializable]
        private sealed class RegionPalette
        {
            public PaletteMapping[] mappings = Array.Empty<PaletteMapping>();
            [Range(0f, 1f)] public float lightness;
            public Color baseColor;
            public string presetId;
            public Color secondaryColor;
            public Color accentColor;
            public Color detailColor;
            public string harmonyRuleId;
            public Color harmonyBaseColor;
            public bool keepHarmonyBase = true;
        }

        [SerializeField] private RegionPalette regionPalette = new RegionPalette();
        [SerializeField] private UvIslandId[] selectedUvIslands = Array.Empty<UvIslandId>();

        [NonSerialized] private PreviewAnalysis preview;

        private sealed class PreviewAnalysis
        {
            internal Hash128 Input;
            internal UvIslandId[] Selection;
            internal byte[] Coverage;
            internal byte[] Occupancy;
            internal Color32[] RegionMap;
            internal PaletteColors.SourceColor[] Sources;
            internal float[,] Boundaries;
            internal PalettePatterns Patterns;

            internal bool Matches(Hash128 input, UvIslandId[] selection, PaletteMapping[] mappings)
            {
                if (Input != input || !Selection.AsSpan().SequenceEqual(selection) ||
                    Sources.Length != mappings.Length) return false;
                for (int i = 0; i < mappings.Length; i++)
                    if (!Sources[i].Color.Equals(mappings[i].Source) || Sources[i].Share != mappings[i].Share)
                        return false;
                return true;
            }
        }

        private void OnDisable() => preview = null;

        internal PaletteMapping[] Mappings => regionPalette.mappings;
        internal float Lightness => regionPalette.lightness;
        internal Color BaseColor => regionPalette.baseColor;
        internal string PresetId => regionPalette.presetId;
        internal Color SecondaryColor => regionPalette.secondaryColor;
        internal Color AccentColor => regionPalette.accentColor;
        internal Color DetailColor => regionPalette.detailColor;
        internal string HarmonyRuleId => regionPalette.harmonyRuleId;
        internal Color HarmonyBaseColor => regionPalette.harmonyBaseColor;
        internal bool KeepHarmonyBase => regionPalette.keepHarmonyBase;
        internal UvIslandId[] SelectedUvIslands => selectedUvIslands ?? Array.Empty<UvIslandId>();

        internal PaletteMapping[] MappingsWithBase() => string.IsNullOrEmpty(PresetId)
            ? Mappings
            : PaletteColors.ApplyAutomaticBase(Mappings, BaseColor);

        internal void SetSelectedUvIslands(UvIslandId[] islands) => selectedUvIslands = islands;

        internal void SetMappings(PaletteMapping[] value, float targetLightness)
        {
            regionPalette.mappings = value;
            regionPalette.lightness = targetLightness;
        }

        private PreviewAnalysis AnalyzeCanvas(MultiLayerImageCanvas parent, RenderTexture canvas,
            Texture2D target, PaletteMapping[] mappings, int width, int height)
        {
            // Bound retained memory to one preview per layer. Larger build textures are transient.
            bool cacheable = canvas.width <= 1024 && canvas.height <= 1024;
            var selection = SelectedUvIslands;
            var input = PaletteRecolorRenderer.ReadInput(canvas, width, height);
            try
            {
                Hash128 key = default;
                if (cacheable)
                {
                    key = UvCoverageMask.LayoutHash(parent, target, canvas.width, canvas.height);
                    key.Append((int)target.filterMode);
                    // TTT reuses render targets. Compare the actual composited pixels.
                    key.Append(input.GetRawTextureData<byte>());
                    if (preview != null && preview.Matches(key, selection, mappings)) return preview;
                }
                var coverage = UvCoverageMask.CreatePixels(parent, canvas.width, canvas.height, selection);
                if (coverage == null) return null;
                var sampled = width == canvas.width && height == canvas.height
                    ? coverage : UvCoverageMask.CreatePixels(parent, width, height, selection);
                if (sampled == null) return null;
                var seams = new List<(int Left, int Right)>();
                var groups = new List<int>();
                var islands = UvCoverageMask.CreateIslandMap(parent, width, height, selection, seams, groups);
                var analysis = PaletteRegions.Analyze(input.GetPixels32(), width, height, sampled,
                    PaletteRecolorRenderer.GetSources(mappings), islands, seams, groups);
                var result = new PreviewAnalysis
                {
                    Input = key, Selection = (UvIslandId[])selection.Clone(), Coverage = coverage,
                    Occupancy = target.filterMode != FilterMode.Point && selection.Length > 0
                        ? UvCoverageMask.CreatePixels(parent, canvas.width, canvas.height, null) : null,
                    RegionMap = PaletteRecolorRenderer.EncodeRegions(analysis, sampled),
                    Sources = analysis.Sources, Boundaries = analysis.Boundaries, Patterns = analysis.Patterns
                };
                if (cacheable) preview = result;
                return result;
            }
            finally { Object.DestroyImmediate(input); }
        }

        public void GrabBlending(RenderTexture canvas)
        {
            var mappings = MappingsWithBase();
            if (!enabled || !PaletteRecolorRenderer.HasChanges(mappings)) return;

            var parentCanvas = GetComponentInParent<MultiLayerImageCanvas>();
            var target = parentCanvas ? parentCanvas.TargetTexture?.SelectTexture : null;
            if (!target) return;
            var (width, height) = PaletteRecolorRenderer.AnalysisDimensions(canvas.width, canvas.height);
            var regions = AnalyzeCanvas(parentCanvas, canvas, target, mappings, width, height);
            if (regions == null) return;

            var descriptor = canvas.descriptor;
            descriptor.enableRandomWrite = false;
            descriptor.depthBufferBits = 0;
            descriptor.useMipMap = false;
            descriptor.autoGenerateMips = false;
            RenderTexture result = null;
            Texture2D coverage = null;
            Texture2D regionMap = null;
            Texture2D allUvCoverage = null;
            try
            {
                coverage = UvCoverageMask.CreateTexture(regions.Coverage, canvas.width, canvas.height);
                regionMap = PaletteRecolorRenderer.CreateRegionMap(regions.RegionMap, width, height);
                mappings = PaletteColors.AlignSavedShades(regions.Sources, regions.Boundaries, mappings);
                bool padUvEdges = target.filterMode != FilterMode.Point;
                allUvCoverage = UvCoverageMask.CreateTexture(regions.Occupancy, canvas.width, canvas.height);
                var repeatAxes = new Vector2(target.wrapModeU == TextureWrapMode.Repeat ? 1f : 0f,
                    target.wrapModeV == TextureWrapMode.Repeat ? 1f : 0f);
                result = RenderTexture.GetTemporary(descriptor);
                PaletteRecolorRenderer.Draw(canvas, result, coverage, regionMap, mappings, Lightness,
                    padUvEdges ? (allUvCoverage ? allUvCoverage : coverage) : null, repeatAxes, regions.Patterns, this);
                Graphics.CopyTexture(result, canvas);
            }
            finally
            {
                if (result) RenderTexture.ReleaseTemporary(result);
                if (regionMap) Object.DestroyImmediate(regionMap);
                if (allUvCoverage) Object.DestroyImmediate(allUvCoverage);
                Object.DestroyImmediate(coverage);
            }
        }
    }

    internal static class PaletteRecolorRenderer
    {
        internal const int AnalysisSize = 768;
        private const string ShaderName = "Hidden/TTTPaletteRecolor/Recolor";
        private static readonly int SourceLabs = Shader.PropertyToID("_SourceLabs");
        private static readonly int TargetLabs = Shader.PropertyToID("_TargetLabs");
        private static readonly int ColorCount = Shader.PropertyToID("_ColorCount");
        private static readonly int EdgeSources = Shader.PropertyToID("_EdgeSources");
        private static readonly int EdgeDeltas = Shader.PropertyToID("_EdgeDeltas");
        private static readonly int Lightness = Shader.PropertyToID("_Lightness");
        private static readonly int UvCoverage = Shader.PropertyToID("_UvCoverage");
        private static readonly int UvOccupancy = Shader.PropertyToID("_UvOccupancy");
        private static readonly int PadUvEdges = Shader.PropertyToID("_PadUvEdges");
        private static readonly int RepeatAxes = Shader.PropertyToID("_RepeatAxes");
        private static readonly int Regions = Shader.PropertyToID("_Regions");
        private static readonly int PatternLight = Shader.PropertyToID("_PatternLight");
        private static readonly int PatternDark = Shader.PropertyToID("_PatternDark");
        private static readonly int PatternBase = Shader.PropertyToID("_PatternBase");
        private static readonly int PatternPair = Shader.PropertyToID("_PatternPair");
        private static readonly int FirstPlaid = Shader.PropertyToID("_FirstPlaid");

        internal static (int width, int height) AnalysisDimensions(int width, int height)
        {
            float scale = Mathf.Min(1f, (float)AnalysisSize / Mathf.Max(width, height));
            return (Mathf.Max(1, Mathf.RoundToInt(width * scale)), Mathf.Max(1, Mathf.RoundToInt(height * scale)));
        }

        internal static PaletteColors.SourceColor[] GetSources(PaletteMapping[] mappings) =>
            Array.ConvertAll(mappings, mapping => new PaletteColors.SourceColor { Color = mapping.Source, Share = mapping.Share });

        internal static bool HasChanges(PaletteMapping[] mappings)
        {
            foreach (var mapping in mappings)
            {
                if (mapping.ChangesColor) return true;
            }
            return false;
        }

        // A single bilinear sample skips threads and picks up alternating rows
        // of a weave when reducing by more than 2x. Filter only the analysis copy.
        private static void BlitInput(RenderTexture source, RenderTexture destination)
        {
            if (source.width <= 2 * destination.width && source.height <= 2 * destination.height)
            {
                Graphics.Blit(source, destination);
                return;
            }

            int width = Mathf.Max(destination.width, (source.width + 1) / 2);
            int height = Mathf.Max(destination.height, (source.height + 1) / 2);
            var half = RenderTexture.GetTemporary(width, height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
            try
            {
                half.filterMode = FilterMode.Bilinear;
                Graphics.Blit(source, half);
                BlitInput(half, destination);
            }
            finally { RenderTexture.ReleaseTemporary(half); }
        }

        internal static Texture2D ReadInput(RenderTexture source, int width, int height)
        {
            var active = RenderTexture.active;
            var srgbWrite = GL.sRGBWrite;
            var rgba8 = RenderTexture.GetTemporary(width, height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
            Texture2D texture = null;
            try
            {
                // TTT stores gamma-encoded channel values in a linear-format RenderTexture.
                GL.sRGBWrite = false;
                BlitInput(source, rgba8);
                RenderTexture.active = rgba8;
                texture = new Texture2D(width, height, TextureFormat.RGBA32, false, true) { hideFlags = HideFlags.HideAndDontSave };
                texture.ReadPixels(new Rect(0, 0, width, height), 0, 0, false);
                texture.Apply(false);
                return texture;
            }
            catch
            {
                if (texture) Object.DestroyImmediate(texture);
                throw;
            }
            finally
            {
                RenderTexture.active = active;
                GL.sRGBWrite = srgbWrite;
                RenderTexture.ReleaseTemporary(rgba8);
            }
        }

        internal static Color32[] EncodeRegions(PaletteRegions.Analysis regions, byte[] coverage)
        {
            var pixels = new Color32[regions.Labels.Length];
            for (int i = 0; i < pixels.Length; i++)
            {
                // B keeps UV coverage in the high bit and either a shade weight or tied labels below it.
                byte mask = coverage[i] == 0 ? (byte)0 : (byte)(128 | (regions.ShadeWeights?[i] ?? 0));
                // Spare bits in R (4..7) and A (4..6) carry the print or edge model. Keep the
                // original label and shade anchor intact for manual colours and outliers.
                int model = regions.EdgePairs?[i] ?? 0;
                if (model == 0) model = regions.Patterns?.ModelAt(i) ?? 0;
                byte label = (byte)((regions.Labels[i] & 15) | ((model & 15) << 4));
                byte anchor = (byte)((regions.ShadeAnchors?[i] ?? 0) | (model & 112));
                if (model == 0 && anchor == 0 && mask != 0 && regions.Ties != null &&
                    regions.Ties[i].Others != 0 && regions.Strength[i] < byte.MaxValue)
                {
                    label = regions.Ties[i].Closest;
                    mask = (byte)(128 | regions.Ties[i].Others);
                }
                pixels[i] = new Color32(label, regions.Strength[i], mask, anchor);
            }

            return pixels;
        }

        internal static Texture2D CreateRegionMap(PaletteRegions.Analysis regions, int width, int height, byte[] coverage) =>
            CreateRegionMap(EncodeRegions(regions, coverage), width, height);

        internal static Texture2D CreateRegionMap(Color32[] pixels, int width, int height)
        {
            var map = new Texture2D(width, height, TextureFormat.RGBA32, false, true)
            {
                filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Clamp,
                hideFlags = HideFlags.HideAndDontSave,
                name = "Palette Recolor Regions"
            };
            try
            {
                map.SetPixels32(pixels);
                map.Apply(false, true);
                return map;
            }
            catch
            {
                Object.DestroyImmediate(map);
                throw;
            }
        }

        internal static void Draw(Texture source, RenderTexture destination, Texture coverage, Texture regionMap,
            PaletteMapping[] mappings, float lightness, Texture uvOccupancy = null, Vector2 repeatAxes = default,
            PalettePatterns patterns = null, PaletteRecolorLayer palette = null)
        {
            var previous = RenderTexture.active;
            var srgbWrite = GL.sRGBWrite;
            Material material = null;
            try
            {
                // TTT's canvas stores gamma-encoded RGB in a non-sRGB texture.
                GL.sRGBWrite = false;
                if (!coverage || !regionMap || !HasChanges(mappings))
                {
                    Graphics.Blit(source, destination);
                    return;
                }

                var shader = Shader.Find(ShaderName);
                if (shader == null || !shader.isSupported)
                    throw new InvalidOperationException("配色補正シェーダーを使用できません。Unity の Console を確認してください。");

                material = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
                var fromLabs = new Vector4[PaletteColors.MaxColors];
                var toLabs = new Vector4[PaletteColors.MaxColors];
                var edgeSources = new Vector4[PaletteColors.MaxColors];
                var edgeDeltas = new Vector4[PaletteColors.MaxColors];
                var count = Mathf.Min(mappings.Length, PaletteColors.MaxColors);
                for (int i = 0; i < count; i++)
                {
                    fromLabs[i] = PaletteColors.ToLab(mappings[i].Source);
                    bool changes = mappings[i].ChangesColor;
                    // Automatic rows use 0/1, explicit rows use -1/2 (unchanged/changed).
                    fromLabs[i].w = mappings[i].Role == 0 ? (changes ? 1f : 0f) : (changes ? 2f : -1f);
                    toLabs[i] = PaletteColors.ToLab(mappings[i].Target);
                    edgeSources[i] = mappings[i].Source;
                    if (changes)
                    {
                        // W names the other active mappings that agree on this target.
                        byte sameTarget = 0;
                        for (int j = 0; j < count; j++)
                            if (j != i && mappings[j].ChangesColor && mappings[j].Target == mappings[i].Target)
                                sameTarget |= PaletteRegions.OtherColorBit(i, j);
                        toLabs[i].w = sameTarget;
                        edgeDeltas[i] = PaletteColors.EffectiveColor(fromLabs[i], toLabs[i], lightness) - mappings[i].Source;
                    }
                }
                material.SetVectorArray(SourceLabs, fromLabs);
                material.SetVectorArray(TargetLabs, toLabs);
                material.SetVectorArray(EdgeSources, edgeSources);
                material.SetVectorArray(EdgeDeltas, edgeDeltas);
                if (patterns != null && palette && !string.IsNullOrEmpty(palette.PresetId))
                {
                    Vector4 primary = PaletteColors.ToLab(palette.BaseColor);
                    primary.w = 1;
                    material.SetVector(PatternBase, primary);
                    Vector4 pair = PaletteColors.ToLab(palette.SecondaryColor);
                    pair.w = patterns.PrintCount;
                    material.SetVector(PatternPair, pair);
                }
                else material.SetVector(PatternBase, Vector4.zero);
                material.SetInt(FirstPlaid, patterns?.FirstPlaid ?? 65);
                if (patterns != null)
                {
                    material.SetVectorArray(PatternLight, patterns.Light);
                    material.SetVectorArray(PatternDark, patterns.Dark);
                }
                material.SetInt(ColorCount, count);
                material.SetFloat(Lightness, Mathf.Clamp01(lightness));
                material.SetTexture(UvCoverage, coverage);
                material.SetFloat(PadUvEdges, uvOccupancy ? 1f : 0f);
                if (uvOccupancy)
                {
                    material.SetTexture(UvOccupancy, uvOccupancy);
                    material.SetVector(RepeatAxes, new Vector4(repeatAxes.x, repeatAxes.y, 0f, 0f));
                }
                material.SetTexture(Regions, regionMap);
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
