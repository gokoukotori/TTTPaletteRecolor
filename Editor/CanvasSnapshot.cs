using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using net.rs64.TexTransCore;
using net.rs64.TexTransCore.MultiLayerImageCanvas;
using net.rs64.TexTransTool;
using net.rs64.TexTransTool.MultiLayerImage;
using UnityEngine;
using CoreLayer = net.rs64.TexTransCore.MultiLayerImageCanvas.LayerObject<net.rs64.TexTransTool.ITexTransToolForUnity>;
using UnityFolder = net.rs64.TexTransTool.MultiLayerImage.LayerFolder;
using Object = UnityEngine.Object;

namespace TTTPaletteRecolor.Editor
{
    internal static class CanvasSnapshot
    {
        private static readonly Lazy<TttBindings> Bindings = new Lazy<TttBindings>(() => new TttBindings());

        internal static bool IsReady => Bindings.Value.BlendingObject.GetValue(null) != null;

        internal static Texture2D Capture(MultiLayerImageCanvas canvas, Transform adjustment, int maxDimension)
        {
            if (!canvas)
                throw new ArgumentNullException(nameof(canvas));
            if (maxDimension < 1)
                throw new ArgumentOutOfRangeException(nameof(maxDimension));
            if (SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.Null)
                throw new InvalidOperationException("MLIC の解析には Unity のグラフィックスデバイスが必要です。");

            var path = GetAdjustmentPath(canvas.transform, adjustment);
            var size = GetCanvasSize(canvas, maxDimension);
            var bindings = Bindings.Value;

            if (bindings.BlendingObject.GetValue(null) == null)
                throw new InvalidOperationException("TexTransTool の初期化が完了していません。少し待ってから再試行してください。");

            var domainRoot = (GameObject)bindings.FindDomainMarker.Invoke(null, new object[] { canvas.gameObject });
            var renderers = (domainRoot ? domainRoot.transform : canvas.transform.root).GetComponentsInChildren<Renderer>(true);
            var target = canvas.TargetTexture?.SelectTexture;
            var targetMaterials = new HashSet<Material>();
            if (target)
            {
                foreach (var renderer in renderers)
                {
                    foreach (var material in renderer.sharedMaterials)
                    {
                        if (material && !targetMaterials.Contains(material) &&
                            material.GetTexturePropertyNameIDs().Any(id => material.GetTexture(id) == target))
                            targetMaterials.Add(material);
                    }
                }
            }

            try
            {
                using var disk = (IDisposable)bindings.DiskConstructor.Invoke(new object[] { true });
                var engine = (ITexTransToolForUnity)bindings.EngineConstructor.Invoke(new object[] { disk });
                using var domain = (IDisposable)bindings.DomainConstructor.Invoke(new object[] { renderers, engine });
                var context = bindings.ContextConstructor.Invoke(new object[] { domain, size, targetMaterials });
                var probe = adjustment ? new SnapshotLayer(adjustment.GetComponent<ExternalToolAsLayer>().Clipping) : null;

                using var composition = new Canvas<ITexTransToolForUnity>(
                    size.width, size.height, BuildLayers(canvas.transform, adjustment, path, probe, context, bindings));
                using var image = engine.CreateRenderTexture(size.width, size.height);
                var evaluator = new CanvasContext<ITexTransToolForUnity>(engine);
                try
                {
                    evaluator.EvaluateForFlattened(image, null, CanvasContext<ITexTransToolForUnity>.ToBelowFlattened(composition.RootLayers));
                    if (probe == null)
                        return ReadPixels(engine.GetReferenceRenderTexture(image));
                    return probe.TakeSnapshot();
                }
                finally
                {
                    probe?.ReleaseSnapshot();
                }
            }
            catch (TargetInvocationException error) when (error.InnerException != null)
            {
                throw new InvalidOperationException("TexTransTool が解析用の画像を生成できませんでした。 " + error.InnerException.Message, error.InnerException);
            }
        }

        private static Dictionary<Transform, Transform> GetAdjustmentPath(Transform canvas, Transform adjustment)
        {
            var path = new Dictionary<Transform, Transform>();
            if (!adjustment)
                return path;
            if (adjustment == canvas || !adjustment.IsChildOf(canvas) || !adjustment.TryGetComponent<ExternalToolAsLayer>(out _))
                throw new InvalidOperationException("選択された補正レイヤーが MLIC の配下にありません。");

            for (var child = adjustment; child != canvas; child = child.parent)
            {
                var parent = child.parent;
                if (parent != canvas && !parent.TryGetComponent<UnityFolder>(out _))
                    throw new InvalidOperationException("補正レイヤーを MLIC または LayerFolder の直下に配置してください。");
                path.Add(parent, child);
            }
            return path;
        }

        private static (int width, int height) GetCanvasSize(MultiLayerImageCanvas canvas, int maxDimension)
        {
            var description = canvas.tttImportedCanvasDescription;
            var target = canvas.TargetTexture?.SelectTexture;
            if (!description && !target)
                throw new InvalidOperationException("画像サイズを決めるため、MLIC の対象テクスチャを設定してください。");

            // Same resolution selection as MultiLayerImageCanvas.Apply, then fit within the preview size.
            int width = description ? description.Width : Mathf.ClosestPowerOfTwo(target.width);
            int height = description ? description.Height : Mathf.ClosestPowerOfTwo(target.height);
            if (width < 1 || height < 1)
                throw new InvalidOperationException("MLIC の画像サイズが無効です。");
            float scale = Mathf.Min(1f, (float)maxDimension / Mathf.Max(width, height));
            return (Mathf.Max(1, Mathf.RoundToInt(width * scale)), Mathf.Max(1, Mathf.RoundToInt(height * scale)));
        }

        private static List<CoreLayer> BuildLayers(Transform parent, Transform adjustment, Dictionary<Transform, Transform> path,
            SnapshotLayer probe, object context, TttBindings bindings)
        {
            var layers = new List<CoreLayer>();
            int firstIndex = path.TryGetValue(parent, out var lastChild) ? lastChild.GetSiblingIndex() : 0;
            try
            {
                // TTT composites from the last sibling upwards. Leave upper siblings out of the snapshot.
                for (int i = parent.childCount - 1; i >= firstIndex; i--)
                {
                    var child = parent.GetChild(i);
                    var layer = child.GetComponent(bindings.LayerType);
                    if (child == adjustment)
                    {
                        if (!(layer is ExternalToolAsLayer))
                            throw new InvalidOperationException("この GameObject で補正レイヤーを最初の MLIC レイヤーにしてください。");
                        layers.Add(probe);
                    }
                    else if (child == lastChild)
                    {
                        var folder = layer as UnityFolder;
                        if (!folder)
                            throw new InvalidOperationException("補正レイヤーの親にある LayerFolder が MLIC に認識されていません。");
                        if (!folder.gameObject.activeSelf)
                            throw new InvalidOperationException("補正レイヤーの親の LayerFolder を有効にしてください。");
                        layers.Add(BuildFolder(folder, adjustment, path, probe, context, bindings));
                    }
                    else if (layer)
                    {
                        layers.Add((CoreLayer)bindings.GetLayerObject.Invoke(layer, new[] { context }));
                    }
                }
                return layers;
            }
            catch
            {
                foreach (var layer in layers)
                    layer.Dispose();
                throw;
            }
        }

        private static CoreLayer BuildFolder(UnityFolder folder, Transform adjustment, Dictionary<Transform, Transform> path,
            SnapshotLayer probe, object context, TttBindings bindings)
        {
            var alphaMask = (AlphaMask<ITexTransToolForUnity>)bindings.GetAlphaMask.Invoke(folder, new[] { context });
            List<CoreLayer> children = null;
            try
            {
                // Build the same Core folder as TTT, with the child list cut at the snapshot position.
                children = BuildLayers(folder.transform, adjustment, path, probe, context, bindings);
                if (folder.PassThrough && !folder.Clipping)
                    return new PassThoughtFolder<ITexTransToolForUnity>(true, alphaMask, false, children);

                var engine = (ITexTransToolForUnity)bindings.ContextEngine.GetValue(context);
                var blendKey = engine.QueryBlendKey(folder.BlendTypeKey);
                var alphaOperation = folder.Clipping ? AlphaOperation.Inherit : AlphaOperation.Normal;
                return new LayerFolder<ITexTransToolForUnity>(true, alphaMask, alphaOperation, folder.Clipping, blendKey, children);
            }
            catch
            {
                alphaMask.Dispose();
                if (children != null)
                    foreach (var child in children)
                        child.Dispose();
                throw;
            }
        }

        private static Texture2D ReadPixels(RenderTexture source)
        {
            var previousActive = RenderTexture.active;
            var previousSrgbWrite = GL.sRGBWrite;
            var rgba8 = RenderTexture.GetTemporary(source.width, source.height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
            Texture2D texture = null;
            try
            {
                // TTT stores gamma-encoded channel values in a linear-format RenderTexture.
                GL.sRGBWrite = false;
                Graphics.Blit(source, rgba8);
                RenderTexture.active = rgba8;
                texture = new Texture2D(source.width, source.height, TextureFormat.RGBA32, false, true)
                {
                    hideFlags = HideFlags.HideAndDontSave
                };
                texture.ReadPixels(new Rect(0, 0, source.width, source.height), 0, 0, false);
                texture.Apply(false);
                return texture;
            }
            catch
            {
                if (texture)
                    Object.DestroyImmediate(texture);
                throw;
            }
            finally
            {
                RenderTexture.active = previousActive;
                GL.sRGBWrite = previousSrgbWrite;
                RenderTexture.ReleaseTemporary(rgba8);
            }
        }

        private sealed class SnapshotLayer : GrabLayer<ITexTransToolForUnity>
        {
            private Texture2D snapshot;

            internal SnapshotLayer(bool clipping) : base(true, new NoMask<ITexTransToolForUnity>(), clipping) { }

            public override void GrabImage(ITexTransToolForUnity engine, EvaluateContext<ITexTransToolForUnity> context,
                ITTRenderTexture target)
            {
                if (!snapshot)
                    snapshot = ReadPixels(engine.GetReferenceRenderTexture(target));
            }

            internal Texture2D TakeSnapshot()
            {
                if (!snapshot)
                    throw new InvalidOperationException("この位置では補正レイヤーに画像が渡りません。クリッピング設定と直下のレイヤーを確認してください。");
                var result = snapshot;
                snapshot = null;
                return result;
            }

            internal void ReleaseSnapshot()
            {
                if (snapshot)
                    Object.DestroyImmediate(snapshot);
                snapshot = null;
            }
        }

        // Only the TTT Unity-domain and component-to-Core conversion APIs are internal.
        // Keep version-sensitive reflection here and use the public Core evaluator for compositing.
        private sealed class TttBindings
        {
            private const BindingFlags Methods = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
            internal readonly Type LayerType;
            internal readonly MethodInfo GetLayerObject;
            internal readonly MethodInfo GetAlphaMask;
            internal readonly MethodInfo FindDomainMarker;
            internal readonly FieldInfo BlendingObject;
            internal readonly ConstructorInfo DiskConstructor;
            internal readonly ConstructorInfo EngineConstructor;
            internal readonly ConstructorInfo DomainConstructor;
            internal readonly ConstructorInfo ContextConstructor;
            internal readonly FieldInfo ContextEngine;

            internal TttBindings()
            {
                var runtime = typeof(MultiLayerImageCanvas).Assembly;
                var editor = FindAssembly("net.rs64.tex-trans-tool.editor");
                var ttceUnity = FindAssembly("net.rs64.ttce-unity");
                LayerType = FindType(runtime, "net.rs64.TexTransTool.MultiLayerImage.IMultiLayerImageCanvasLayer");
                var context = FindType(runtime, "net.rs64.TexTransTool.MultiLayerImage.GenerateLayerObjectContext");
                var disk = FindType(editor, "net.rs64.TexTransTool.UnityDiskUtil");
                var domain = FindType(editor, "net.rs64.TexTransTool.NotWorkDomain");
                var engine = FindType(runtime, "net.rs64.TexTransTool.TTCEUnityWithTTT4Unity");
                var marker = FindType(editor, "net.rs64.TexTransTool.DomainMarkerFinder");
                var compute = FindType(ttceUnity, "net.rs64.TexTransCoreEngineForUnity.ComputeObjectUtility");
                var domainInterface = FindType(runtime, "net.rs64.TexTransTool.IDomain");

                GetLayerObject = Required(LayerType.GetMethod("GetLayerObject", Methods), "GetLayerObject");
                GetAlphaMask = Required(typeof(AbstractLayer).GetMethod("GetAlphaMaskObject", Methods), "GetAlphaMaskObject");
                FindDomainMarker = Required(marker.GetMethod("FindMarker", Methods), "FindMarker");
                BlendingObject = Required(compute.GetField("BlendingObject", Methods), "BlendingObject");
                DiskConstructor = Constructor(disk, typeof(bool));
                EngineConstructor = Constructor(engine, typeof(ITexTransUnityDiskUtil));
                DomainConstructor = Constructor(domain, typeof(IEnumerable<Renderer>), typeof(ITexTransToolForUnity));
                ContextConstructor = Constructor(context, domainInterface, typeof(ValueTuple<int, int>), typeof(HashSet<Material>));
                ContextEngine = Required(context.GetField("Engine", Methods), "GenerateLayerObjectContext.Engine");
            }

            private static Assembly FindAssembly(string name) =>
                Required(AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == name), name);

            private static Type FindType(Assembly assembly, string name) => Required(assembly.GetType(name), name);

            private static ConstructorInfo Constructor(Type type, params Type[] parameters) =>
                Required(type.GetConstructor(Methods, null, parameters, null), type.Name + " constructor");

            private static T Required<T>(T member, string name) where T : class =>
                member ?? throw new NotSupportedException("インストールされている TexTransTool の解析 API に対応していません。 " + name);
        }
    }
}
