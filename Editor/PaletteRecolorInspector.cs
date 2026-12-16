using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using nadena.dev.ndmf.preview;
using net.rs64.TexTransTool.MultiLayerImage;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

[assembly: InternalsVisibleTo("TTTPaletteRecolor.Editor.Tests")]

namespace TTTPaletteRecolor.Editor
{
    [CustomEditor(typeof(PaletteRecolorLayer))]
    internal sealed class PaletteRecolorInspector : UnityEditor.Editor
    {
        private const string AddLayerCommand = PaletteRecolorLayer.MenuPath + "を追加";
        private const string AddMenu = "GameObject/" + AddLayerCommand;
        private const string CanvasMenu = "CONTEXT/MultiLayerImageCanvas/" + AddLayerCommand;
        private const string FolderMenu = "CONTEXT/LayerFolder/" + AddLayerCommand;
        private const string LayerName = "配色補正";
        private const float MaximumMatchingDistance = .045f;
        private const double AnalysisDelay = .15;
        private const string CustomPaletteId = "custom";
        internal const string GeneratedPaletteId = "generated";
        private const string GeneratedPaletteName = "ベース色から生成";
        private const int ManualRole = PaletteMapping.ManualRole;
        private const int DetailRole = PaletteMapping.DetailRole;
        private const int LibraryTab = 0;
        private const int HarmonyTab = 1;
        private static readonly string[] RoleLabels = { "自動", "ベース", "ペア", "アクセント", "元色を維持", "任意色", "ディテール" };
        private static readonly string[] ModeLabels = { "パレット集", "配色理論" };
        private static readonly GUIContent BaseLabel = new("ベース");
        private static readonly GUIContent SecondaryLabel = new("ペア");
        private static readonly GUIContent AccentLabel = new("アクセント");
        private static readonly GUIContent DetailLabel = new("ディテール");
        private static readonly GUIContent GeneratedPaletteLabel = new(GeneratedPaletteName);
        private static readonly GUIContent HarmonyBaseLabel = new("生成の基準色");
        private static readonly GUIContent RestoreSourceLabel = new("元色", "使用 UV から抽出したベース色に戻します。");
        private static readonly string[] HarmonyRuleLabels = Array.ConvertAll(PaletteHarmony.Rules, rule => rule.Label);
        private readonly PaletteLibraryView library = new();
        private readonly UvIslandSelectionView uvSelection = new();

        private PaletteColors.SourceColor[] sources;
        private Color[] originalPalette;
        private PaletteColors.Candidate fixedPalette;
        private PaletteMapping[] loadedMappings;
        private int[] roles;
        private Color[] manualColors;
        private Color baseColor;
        private Color secondaryColor;
        private Color accentColor;
        private Color detailColor;
        private Color harmonyBaseColor;
        private Color[] harmonyColors;
        private int harmonyRuleIndex;
        private bool keepHarmonyBase;
        private string presetId;
        private int mode;
        private bool showDetails;
        private float lightness;
        private Texture2D input;
        private Hash128? analyzedInput;
        private AnalysisInput inputData;
        private Texture2D inputMask;
        private PaletteRegions.Analysis inputAnalysis;
        private Texture2D inputRegions;
        private Texture2D before;
        private Texture2D after;
        private string message;
        private MessageType messageType;
        private double analyzeAfter;
        private double initializationDeadline;
        private bool analysisPending;
        private int analysisRevision;
        private bool analyzing;
        private Texture2D pendingSnapshot;
        private CancellationTokenSource partSearch;

        private PaletteRecolorLayer Layer => (PaletteRecolorLayer)target;
        private bool IsGeneratedPalette => presetId == GeneratedPaletteId;
        private Color HarmonySeed => harmonyBaseColor.a == 0f ? originalPalette[0] : harmonyBaseColor;
        internal bool HasSourceColors => sources?.Length > 0;
        internal bool IsAnalysisPending => analysisPending;
        internal bool IsHarmonyTab => mode == HarmonyTab;

        [MenuItem(AddMenu, true, 10)]
        private static bool CanAddSelection(MenuCommand command) => FindCanvas(GetMenuTarget(command)?.transform) != null;

        [MenuItem(AddMenu, false, 10)]
        private static void AddSelection(MenuCommand command) => AddLayer(GetMenuTarget(command));

        private static GameObject GetMenuTarget(MenuCommand command) =>
            command?.context as GameObject ?? Selection.activeGameObject;

        [MenuItem(CanvasMenu)]
        private static void AddToCanvas(MenuCommand command) => AddLayer(((Component)command.context).gameObject);

        [MenuItem(FolderMenu, true)]
        private static bool CanAddToFolder(MenuCommand command) => FindCanvas(((Component)command.context).transform) != null;

        [MenuItem(FolderMenu)]
        private static void AddToFolder(MenuCommand command) => AddLayer(((Component)command.context).gameObject);

        private static MultiLayerImageCanvas FindCanvas(Transform container)
        {
            while (container != null)
            {
                if (container.TryGetComponent<MultiLayerImageCanvas>(out var canvas)) return canvas;
                if (!container.TryGetComponent<LayerFolder>(out _)) return null;
                container = container.parent;
            }
            return null;
        }

        private static void AddLayer(GameObject parent)
        {
            if (parent == null || FindCanvas(parent.transform) == null) return;

            Undo.IncrementCurrentGroup();
            var group = Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName("配色補正レイヤーを追加");
            var child = new GameObject(LayerName);
            Undo.RegisterCreatedObjectUndo(child, "配色補正レイヤーを追加");
            Undo.SetTransformParent(child.transform, parent.transform, "配色補正レイヤーを追加");
            // MLIC composites siblings from bottom to top.
            child.transform.SetAsFirstSibling();
            Undo.AddComponent<PaletteRecolorLayer>(child);
            Undo.CollapseUndoOperations(group);
            Selection.activeGameObject = child;
        }

        private void OnEnable()
        {
            LoadSaved();
            mode = IsGeneratedPalette ? HarmonyTab : LibraryTab;
            Undo.undoRedoPerformed += OnUndo;
            EditorApplication.hierarchyChanged += ScheduleAnalysis;
            EditorApplication.projectChanged += ScheduleAnalysis;
            ObjectChangeEvents.changesPublished += OnSourcesChanged;
            ScheduleAnalysis();
        }

        private void OnDisable()
        {
            analysisRevision++;
            if (pendingSnapshot) DestroyImmediate(pendingSnapshot);
            CancelPartSearch();
            Undo.undoRedoPerformed -= OnUndo;
            EditorApplication.hierarchyChanged -= ScheduleAnalysis;
            EditorApplication.projectChanged -= ScheduleAnalysis;
            ObjectChangeEvents.changesPublished -= OnSourcesChanged;
            CancelAnalysis();
            ReleasePreviews();
        }

        private void OnUndo()
        {
            if (!target) return;

            CancelPartSearch();
            if (analyzing) ScheduleAnalysis();
            ReloadLayerChanges();
            RefreshScenePreview();
        }

        private void OnSourcesChanged(ref ObjectChangeEventStream changes)
        {
            if (!target) return;

            var canvas = FindCanvas(Layer.transform.parent);
            if (!canvas) return;
            var scope = UvCoverageMask.FindScope(canvas);

            for (int i = 0; i < changes.length; i++)
            {
                var eventType = changes.GetEventType(i);
                if (eventType == ObjectChangeKind.ChangeAssetObjectProperties)
                {
                    changes.GetChangeAssetObjectPropertiesEvent(i, out var asset);
                    if (EditorUtility.InstanceIDToObject(asset.instanceId) is Material or Mesh or Texture2D)
                        ScheduleAnalysis();
                    continue;
                }
                if (eventType != ObjectChangeKind.ChangeGameObjectOrComponentProperties) continue;

                changes.GetChangeGameObjectOrComponentPropertiesEvent(i, out var change);
                var changed = EditorUtility.InstanceIDToObject(change.instanceId);
                if (changed == Layer)
                {
                    if (!ReferenceEquals(loadedMappings, Layer.Mappings) ||
                        presetId != (Layer.PresetId ?? string.Empty) || !HarmonySettingsMatch() || !UvSelectionMatches())
                        ReloadLayerChanges();
                    continue;
                }

                var changedTransform = changed is Component component ? component.transform : (changed as GameObject)?.transform;
                if (changedTransform != null && (changedTransform.IsChildOf(canvas.transform) ||
                    (changed is Renderer or MeshFilter && changedTransform.IsChildOf(scope))))
                    ScheduleAnalysis();
            }
        }

        private bool UvSelectionMatches() => (inputData?.Selection).AsSpan().SequenceEqual(Layer.SelectedUvIslands);

        private void ReloadLayerChanges()
        {
            if (!UvSelectionMatches())
            {
                var canvas = FindCanvas(Layer.transform.parent);
                if (input && canvas && !analysisPending)
                {
                    try
                    {
                        // Undo already restored the saved mappings along with the selection.
                        AnalyzeCoverage(canvas, updateMappings: false);
                    }
                    catch (Exception ex)
                    {
                        SetMessage("MLIC を分析できませんでした。 " + ex.GetBaseException().Message, MessageType.Error);
                    }
                }
                else
                    ScheduleAnalysis();
            }
            else
            {
                LoadSaved();
                RefreshAfter();
            }
            Repaint();
        }

        private void ScheduleAnalysis()
        {
            if (!target) return;

            analysisRevision++;
            double now = EditorApplication.timeSinceStartup;
            analyzeAfter = now + AnalysisDelay;
            if (analysisPending) return;

            analysisPending = true;
            initializationDeadline = now + 10;
            EditorApplication.update += AnalyzeWhenReady;
            Repaint();
        }

        private void CancelAnalysis()
        {
            if (!analysisPending) return;

            analysisPending = false;
            EditorApplication.update -= AnalyzeWhenReady;
        }

        private async void AnalyzeWhenReady()
        {
            if (analyzing || EditorApplication.isCompiling || EditorApplication.isUpdating ||
                EditorApplication.timeSinceStartup < analyzeAfter) return;

            int revision = analysisRevision;
            var canvas = target ? FindCanvas(Layer.transform.parent) : null;
            try
            {
                if (canvas && !CanvasSnapshot.IsReady && EditorApplication.timeSinceStartup < initializationDeadline)
                {
                    analyzeAfter = EditorApplication.timeSinceStartup + AnalysisDelay;
                    return;
                }

                analyzing = true;
                if (canvas) await Analyze(canvas, revision);
                else ReleasePreviews();
            }
            catch (Exception ex)
            {
                if (revision == analysisRevision)
                {
                    analyzedInput = null;
                    SetMessage("MLIC を分析できませんでした。 " + ex.GetBaseException().Message, MessageType.Error);
                }
            }
            finally { analyzing = false; }
            // A newer request stays scheduled. Never publish or cancel it from an older job.
            if (revision != analysisRevision) return;
            CancelAnalysis();
            Repaint();
        }

        public override void OnInspectorGUI()
        {
            var parent = Layer.transform.parent;
            var canvas = FindCanvas(parent);
            if (canvas == null)
            {
                EditorGUILayout.HelpBox("MLIC またはそのレイヤーフォルダーの直下に配置してください。", MessageType.Warning);
                return;
            }

            EditorGUILayout.LabelField("対象  " + parent.name, EditorStyles.miniLabel);
            uvSelection.Draw(canvas, before, Layer.SelectedUvIslands, UvSelectionMatches() ? inputData?.Coverage : null, analysisPending,
                ToggleUvIsland, ClearUvIslandSelection, partSearch != null, FindOrCancelParts);
            if (analysisPending)
                EditorGUILayout.LabelField("UV から代表色を抽出しています…", EditorStyles.miniLabel);

            if (!string.IsNullOrEmpty(message))
                EditorGUILayout.HelpBox(message, messageType);
            if (!HasSourceColors) return;

            DrawActivePalette();
            EditorGUILayout.Space(6);
            mode = GUILayout.Toolbar(mode, ModeLabels);
            if (IsHarmonyTab)
                DrawGeneratedPalette();
            else
                library.Draw(presetId, baseColor, SelectPreset);

            if (PreviewSession.Current == null)
                EditorGUILayout.HelpBox("Scene ビューで確認するには NDMF のプレビューを有効にしてください。", MessageType.Info);

            EditorGUILayout.Space(6);
            SetShowDetails(EditorGUILayout.Foldout(showDetails, "色の割り当てと画像比較", true));
            if (!showDetails) return;

            EditorGUI.BeginChangeCheck();
            lightness = EditorGUILayout.Slider(
                new GUIContent("目標色の明るさを反映", "0 では元の明るさを保ちます。"),
                lightness, 0f, 1f);
            if (EditorGUI.EndChangeCheck()) UpdateLayer();
            if (input != null) DrawComparison();
            DrawMappings();
        }

        private void LoadSaved()
        {
            var saved = Layer.Mappings;
            if (!input)
            {
                sources = new PaletteColors.SourceColor[saved.Length];
                for (int i = 0; i < saved.Length; i++)
                    sources[i] = new PaletteColors.SourceColor { Color = saved[i].Source, Share = saved[i].Share };
            }

            roles = new int[sources.Length];
            manualColors = new Color[sources.Length];
            LoadHarmonySettings();
            ReadPaletteSettings(saved);
            RestoreTargets(saved);
            RebuildFixedPalette();
            message = null;
        }

        private void ReadPaletteSettings(PaletteMapping[] saved)
        {
            loadedMappings = saved;
            lightness = Layer.Lightness;
            originalPalette = PaletteColors.OriginalPalette(sources);
            baseColor = SavedOrOriginal(Layer.BaseColor, 0);
            secondaryColor = SavedOrOriginal(Layer.SecondaryColor, 1);
            accentColor = SavedOrOriginal(Layer.AccentColor, 2);
            detailColor = SavedOrOriginal(Layer.DetailColor, 3);
            presetId = Layer.PresetId ?? string.Empty;
            if (IsGeneratedPalette) LoadHarmonySettings();
            GenerateHarmonyColors();
            if (IsGeneratedPalette && harmonyColors.Length > 0)
                (baseColor, secondaryColor, accentColor, detailColor) =
                    (harmonyColors[0], harmonyColors[1], harmonyColors[2], harmonyColors[3]);
        }

        // A transparent serialized color represents a field that has never been set.
        private Color SavedOrOriginal(Color saved, int role) =>
            saved.a == 0f && originalPalette.Length > 0 ? originalPalette[role] : saved;

        private void LoadHarmonySettings()
        {
            harmonyRuleIndex = FindHarmonyRuleIndex(Layer.HarmonyRuleId);
            harmonyBaseColor = Layer.HarmonyBaseColor;
            keepHarmonyBase = Layer.KeepHarmonyBase;
        }

        private static int FindHarmonyRuleIndex(string id)
        {
            int index = Array.FindIndex(PaletteHarmony.Rules, rule => rule.Id == id);
            return index >= 0 ? index : Array.FindIndex(PaletteHarmony.Rules, rule => rule.Id == PaletteHarmony.DefaultRuleId);
        }

        private void GenerateHarmonyColors()
        {
            harmonyColors = originalPalette.Length > 0
                ? PaletteHarmony.Generate(PaletteHarmony.Rules[harmonyRuleIndex].Id, HarmonySeed, sources, keepHarmonyBase)
                : Array.Empty<Color>();
        }

        // Capture Unity objects on the editor thread. Only the independent arrays below
        // are read by the worker, so changing selection cannot mutate an in-flight job.
        private sealed class AnalysisInput
        {
            private readonly int width, height;
            private readonly int[] islands;
            private readonly List<(int Left, int Right)> seams = new();
            private readonly List<int> drawGroups = new();
            internal readonly Color32[] Pixels;
            internal readonly byte[] Coverage;
            internal readonly UvIslandId[] Selection;

            internal AnalysisInput(MultiLayerImageCanvas canvas, Texture2D image, Color32[] pixels, UvIslandId[] selection)
            {
                width = image.width;
                height = image.height;
                Pixels = pixels;
                Selection = (UvIslandId[])selection.Clone();
                Coverage = UvCoverageMask.CreatePixels(canvas, width, height, Selection);
                if (Coverage != null)
                    islands = UvCoverageMask.CreateIslandMap(canvas, width, height, Selection, seams, drawGroups);
            }

            internal PaletteRegions.Analysis Analyze(PaletteColors.SourceColor[] colors = null) =>
                Coverage == null ? null : PaletteRegions.Analyze(Pixels, width, height, Coverage, colors, islands, seams, drawGroups);
        }

        private async Task Analyze(MultiLayerImageCanvas canvas, int revision)
        {
            var snapshot = CanvasSnapshot.Capture(canvas, Layer.transform, PaletteRecolorRenderer.AnalysisSize);
            pendingSnapshot = snapshot;
            Texture2D display = null;
            try
            {
                // Hierarchy and project changes may concern an unrelated asset. Check the
                // composite and mesh data so dynamic TTT layer dependencies remain covered.
                Hash128? key = null;
                var texture = canvas.TargetTexture?.SelectTexture;
                if (texture)
                {
                    var hash = UvCoverageMask.LayoutHash(canvas, texture, snapshot.width, snapshot.height);
                    hash.Append(snapshot.GetRawTextureData<byte>());
                    if (input && analyzedInput == hash && UvSelectionMatches()) return;
                    key = hash;
                }
                var data = new AnalysisInput(canvas, snapshot, snapshot.GetPixels32(), Layer.SelectedUvIslands);
                var analysis = await Task.Run(() => data.Analyze());
                if (revision != analysisRevision || !this || !target) return;
                if (!canvas || canvas != FindCanvas(Layer.transform.parent) ||
                    !data.Selection.AsSpan().SequenceEqual(Layer.SelectedUvIslands))
                {
                    ScheduleAnalysis();
                    return;
                }
                display = MakeDisplayTexture(snapshot.width, snapshot.height);
                display.SetPixels32(data.Pixels);
                display.Apply(false, true);
                if (input) DestroyImmediate(input);
                if (before) DestroyImmediate(before);
                uvSelection.Release();
                input = snapshot;
                before = display;
                snapshot = display = null;
                ApplyAnalysis(data, analysis, updateMappings: true, recordMappingUndo: true);
                analyzedInput = key;
            }
            finally
            {
                pendingSnapshot = null;
                if (snapshot) DestroyImmediate(snapshot);
                if (display != null) DestroyImmediate(display);
            }
        }

        private void AnalyzeCoverage(MultiLayerImageCanvas canvas, bool updateMappings = true, bool recordMappingUndo = true)
        {
            // A click and its remapping belong to the same Undo operation.
            var data = new AnalysisInput(canvas, input, inputData.Pixels, Layer.SelectedUvIslands);
            ApplyAnalysis(data, data.Analyze(), updateMappings, recordMappingUndo);
        }

        private void ApplyAnalysis(AnalysisInput data, PaletteRegions.Analysis analysis, bool updateMappings, bool recordMappingUndo)
        {
            analyzedInput = null;
            var previousMappings = Layer.Mappings;
            bool coverageChanged = !(inputData?.Coverage).AsSpan().SequenceEqual(data.Coverage);
            ReleaseComparison();
            inputData = data;
            inputAnalysis = analysis;
            sources = inputAnalysis?.Sources ?? Array.Empty<PaletteColors.SourceColor>();
            roles = new int[sources.Length];
            manualColors = new Color[sources.Length];
            ReadPaletteSettings(previousMappings);
            message = null;
            if (sources.Length == 0)
            {
                string emptyMessage;
                if (data.Selection.Length > 0)
                    emptyMessage = data.Coverage != null ? "選択した UV に補正位置より下の可視色がありません。" :
                        "選択した UV が見つかりません。選択をクリアするか、対象のメッシュを確認してください。";
                else
                    emptyMessage = data.Coverage != null ? "使用中の UV 内に、補正位置より下の可視色がありません。" :
                        "対象テクスチャを使うメッシュの UV が見つかりません。";
                SetMessage(emptyMessage, MessageType.Warning);
                if (coverageChanged && previousMappings.Length > 0) RefreshScenePreview();
                return;
            }

            int unmatched = RestoreTargets(previousMappings);
            RebuildFixedPalette();
            if (unmatched > 0 && updateMappings)
                SetMessage($"再分析で対応する色が見つからず、{unmatched} 件の手動指定を外しました。", MessageType.Warning);
            if (updateMappings && previousMappings.Length > 0)
                UpdateLayer(recordMappingUndo);
            else
                RefreshAfter();
            if (coverageChanged && previousMappings.Length > 0) RefreshScenePreview();
        }

        private void FindOrCancelParts()
        {
            if (partSearch != null) CancelPartSearch();
            else _ = FindSimilarParts();
        }

        private void CancelPartSearch()
        {
            partSearch?.Cancel();
            partSearch = null;
        }

        internal async Task FindSimilarParts()
        {
            if (!input || analysisPending || partSearch != null || Layer.SelectedUvIslands.Length == 0) return;
            var canvas = FindCanvas(Layer.transform.parent);
            var selection = (UvIslandId[])Layer.SelectedUvIslands.Clone();
            using var search = new CancellationTokenSource();
            partSearch = search;
            message = null;
            try
            {
                DinoFeatures.CheckModel();
                var texture = canvas.TargetTexture.SelectTexture;
                var pixels = inputData.Pixels;
                var parts = new PalettePartMask(canvas, input.width, input.height, pixels);
                var features = await DinoFeatures.Extract(canvas, input, pixels, parts, search.Token);
                if (search.IsCancellationRequested || !target || !selection.AsSpan().SequenceEqual(Layer.SelectedUvIslands)) return;
                if (!canvas || canvas != FindCanvas(Layer.transform.parent) || texture != canvas.TargetTexture.SelectTexture ||
                    analysisPending || !input || !parts.Matches(canvas) ||
                    (!ReferenceEquals(pixels, inputData.Pixels) && !System.Linq.Enumerable.SequenceEqual(pixels, inputData.Pixels)))
                {
                    SetMessage("解析中に対象が変わったため、UV 選択を保持しました。再度解析してください。", MessageType.Info);
                    return;
                }
                var updated = parts.Expand(selection, features);
                partSearch = null;
                if (updated.Length > selection.Length)
                    ChangeUvSelection(updated);
                else
                    SetMessage("追加できる類似部位が見つかりませんでした。", MessageType.Info);
            }
            catch (Exception ex)
            {
                if (!search.IsCancellationRequested)
                    SetMessage("DINOv3 で解析できませんでした。 " + ex.GetBaseException().Message, MessageType.Warning);
            }
            finally
            {
                if (partSearch == search) partSearch = null;
                if (target) Repaint();
            }
        }

        internal void ToggleUvIsland(UvIslandId island)
        {
            var selection = Layer.SelectedUvIslands;
            int index = Array.IndexOf(selection, island);
            var updated = new UvIslandId[selection.Length + (index < 0 ? 1 : -1)];
            if (index < 0)
            {
                Array.Copy(selection, updated, selection.Length);
                updated[selection.Length] = island;
            }
            else
            {
                Array.Copy(selection, updated, index);
                Array.Copy(selection, index + 1, updated, index, updated.Length - index);
            }
            ChangeUvSelection(updated);
        }

        internal void ClearUvIslandSelection()
        {
            if (Layer.SelectedUvIslands.Length > 0)
                ChangeUvSelection(Array.Empty<UvIslandId>());
        }

        private void ChangeUvSelection(UvIslandId[] selection)
        {
            CancelPartSearch();
            Undo.IncrementCurrentGroup();
            Undo.RegisterCompleteObjectUndo(Layer, "UV アイランドの選択を変更");
            Layer.SetSelectedUvIslands(selection);
            var canvas = FindCanvas(Layer.transform.parent);
            try
            {
                if (input && canvas && !analysisPending)
                    AnalyzeCoverage(canvas, recordMappingUndo: false);
                else
                    ScheduleAnalysis();
            }
            catch (Exception ex)
            {
                SetMessage("MLIC を分析できませんでした。 " + ex.GetBaseException().Message, MessageType.Error);
            }
            PrefabUtility.RecordPrefabInstancePropertyModifications(Layer);
            EditorUtility.SetDirty(Layer);
            RefreshScenePreview();
            Repaint();
        }

        private bool SourcesMatch(PaletteMapping[] mappings)
        {
            if (mappings.Length != sources.Length) return false;

            for (int i = 0; i < mappings.Length; i++)
                if (mappings[i].Source != sources[i].Color ||
                    !Mathf.Approximately(mappings[i].Share, sources[i].Share)) return false;
            return true;
        }

        private int RestoreTargets(PaletteMapping[] saved)
        {
            var available = new bool[sources.Length];
            var labs = Array.ConvertAll(sources, item => PaletteColors.ToLab(item.Color));
            int unmatched = 0;
            foreach (var mapping in saved)
            {
                if (mapping.Role == 0) continue;
                Vector3 source = PaletteColors.ToLab(mapping.Source);
                float closestDistance = MaximumMatchingDistance * MaximumMatchingDistance;
                int closest = -1;
                for (int i = 0; i < sources.Length; i++)
                {
                    if (available[i]) continue;
                    float distance = (labs[i] - source).sqrMagnitude;
                    if (distance >= closestDistance) continue;
                    closestDistance = distance;
                    closest = i;
                }
                if (closest < 0)
                {
                    unmatched++;
                    continue;
                }
                available[closest] = true;
                roles[closest] = Mathf.Clamp(mapping.Role, 0, RoleLabels.Length - 1);
                manualColors[closest] = mapping.Target;
            }
            return unmatched;
        }

        private void DrawActivePalette()
        {
            var title = IsGeneratedPalette ? GeneratedPaletteName : fixedPalette != null
                ? Array.Find(PalettePresetLibrary.Presets, preset => preset.Id == presetId).Name ?? "カスタム"
                : "未選択";
            EditorGUILayout.LabelField(title, EditorStyles.boldLabel);

            var primary = DisplayedColor(0);
            var secondary = DisplayedColor(1);
            var accent = DisplayedColor(2);
            var detail = DisplayedColor(3);

            EditorGUI.BeginChangeCheck();
            using (new EditorGUILayout.HorizontalScope())
            {
                primary = DrawColorField(BaseLabel, primary);
                secondary = DrawColorField(SecondaryLabel, secondary);
                accent = DrawColorField(AccentLabel, accent);
                detail = DrawColorField(DetailLabel, detail);
            }
            bool changed = EditorGUI.EndChangeCheck();
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("ベース ↔ ペア"))
                {
                    (primary, secondary) = (secondary, primary);
                    changed = true;
                }
                if (GUILayout.Button("アクセント ↔ ディテール"))
                {
                    (accent, detail) = (detail, accent);
                    changed = true;
                }
            }
            if (changed) SetFixedPalette(CustomPaletteId, primary, secondary, accent, detail);
        }

        private static Color DrawColorField(GUIContent label, Color color)
        {
            using (new EditorGUILayout.VerticalScope(GUILayout.MinWidth(38f)))
            {
                EditorGUILayout.LabelField(label, EditorStyles.miniLabel);
                return EditorGUILayout.ColorField(GUIContent.none, color, true, false, false);
            }
        }

        internal void SelectPreset(PalettePreset preset)
        {
            if (string.IsNullOrEmpty(presetId) && Layer.Mappings.Length == 0)
                lightness = 1f;
            mode = LibraryTab;
            SetFixedPalette(preset.Id, preset.Base, preset.Secondary, preset.Accent, preset.Detail);
        }

        private void DrawGeneratedPalette()
        {
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                var card = GUILayoutUtility.GetRect(0f, 39f, GUILayout.ExpandWidth(true));
                if (GUI.Toggle(card, IsGeneratedPalette, GUIContent.none, EditorStyles.miniButton) && !IsGeneratedPalette)
                    SelectGeneratedPalette();
                if (Event.current.type == EventType.Repaint)
                {
                    GUI.Label(new Rect(card.x + 5f, card.y + 2f, card.width - 10f, 16f),
                        GeneratedPaletteLabel, EditorStyles.miniBoldLabel);
                    DrawSwatches(new Rect(card.x + 5f, card.y + 20f, card.width - 10f, 14f), harmonyColors);
                }

                int ruleIndex = EditorGUILayout.Popup("配色ルール", harmonyRuleIndex, HarmonyRuleLabels);
                var baseOverride = harmonyBaseColor;
                using (new EditorGUILayout.HorizontalScope())
                {
                    EditorGUI.BeginChangeCheck();
                    var seed = EditorGUILayout.ColorField(HarmonyBaseLabel, HarmonySeed, true, false, false);
                    if (EditorGUI.EndChangeCheck()) baseOverride = seed;
                    using (new EditorGUI.DisabledScope(baseOverride.a == 0f))
                        if (GUILayout.Button(RestoreSourceLabel, GUILayout.Width(42f))) baseOverride = Color.clear;
                }

                var rule = PaletteHarmony.Rules[ruleIndex];
                bool keep = keepHarmonyBase;
                using (new EditorGUI.DisabledScope(!rule.CanAdjustBase))
                {
                    bool value = EditorGUILayout.ToggleLeft("ベース色を固定", !rule.CanAdjustBase || keep);
                    if (rule.CanAdjustBase) keep = value;
                }
                if (ruleIndex != harmonyRuleIndex || baseOverride != harmonyBaseColor || keep != keepHarmonyBase)
                    SetHarmonyOptions(rule.Id, baseOverride, keep);
            }
        }

        internal void SetHarmonyOptions(string ruleId, Color baseOverride, bool keepBase)
        {
            harmonyRuleIndex = FindHarmonyRuleIndex(ruleId);
            harmonyBaseColor = baseOverride;
            keepHarmonyBase = keepBase;
            GenerateHarmonyColors();
            if (IsGeneratedPalette) SelectGeneratedPalette();
            Repaint();
        }

        internal void SelectGeneratedPalette()
        {
            if (harmonyColors.Length == 0) return;
            mode = HarmonyTab;
            SetFixedPalette(GeneratedPaletteId, harmonyColors[0], harmonyColors[1], harmonyColors[2], harmonyColors[3]);
        }

        private void SetFixedPalette(string id, Color primary, Color secondary, Color accent, Color detail)
        {
            presetId = id;
            baseColor = primary;
            secondaryColor = secondary;
            accentColor = accent;
            detailColor = detail;
            RebuildFixedPalette();
            UpdateLayer();
        }

        private void RebuildFixedPalette()
        {
            fixedPalette = null;
            if (string.IsNullOrEmpty(presetId) || sources.Length == 0) return;

            var palette = new[] { baseColor, secondaryColor, accentColor, detailColor };
            // Score the requested palette itself so the brightness slider can leave the color assignment stable.
            fixedPalette = PaletteColors.AssignPalette(sources, palette, inputAnalysis?.Boundaries, roles, manualColors, 1f);
        }

        private void DrawMappings()
        {
            EditorGUILayout.Space(6);
            EditorGUILayout.LabelField("元色 → 変更後", EditorStyles.boldLabel);
            EditorGUI.BeginChangeCheck();
            for (int i = 0; i < sources.Length; i++)
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    Rect rect = GUILayoutUtility.GetRect(48f, 16f, GUILayout.Width(48f));
                    EditorGUI.DrawRect(new Rect(rect.x, rect.y, 23f, rect.height), sources[i].Color);
                    EditorGUI.DrawRect(new Rect(rect.x + 25f, rect.y, 23f, rect.height), TargetAt(i));
                    EditorGUILayout.LabelField(sources[i].Share.ToString("P0"), EditorStyles.miniLabel, GUILayout.Width(38f));
                    var role = EditorGUILayout.Popup(roles[i], RoleLabels, GUILayout.MinWidth(70f));
                    if (role == ManualRole && roles[i] != ManualRole) manualColors[i] = TargetAt(i);
                    roles[i] = role;
                    if (role == ManualRole)
                        manualColors[i] = EditorGUILayout.ColorField(GUIContent.none, manualColors[i], true, false, false, GUILayout.Width(43f));
                }
            }
            if (EditorGUI.EndChangeCheck())
            {
                RebuildFixedPalette();
                UpdateLayer();
            }
        }

        private static void DrawSwatches(Rect rect, Color[] colors)
        {
            float width = rect.width / colors.Length;
            for (int i = 0; i < colors.Length; i++)
                EditorGUI.DrawRect(new Rect(rect.x + i * width, rect.y, width, rect.height), colors[i]);
        }

        internal Color DisplayedColor(int role) => fixedPalette?.Palette[role] ?? originalPalette[role];

        private Color TargetAt(int index)
        {
            switch (roles[index])
            {
                case PaletteMapping.KeepOriginalRole: return sources[index].Color;
                case ManualRole: return manualColors[index];
                case DetailRole: return DisplayedColor(3);
                case 0: return fixedPalette?.Colors[index] ?? sources[index].Color;
                default: return DisplayedColor(roles[index] - 1);
            }
        }

        private PaletteMapping[] BuildMappings()
        {
            var mappings = new PaletteMapping[sources.Length];
            for (int i = 0; i < mappings.Length; i++)
                mappings[i] = new PaletteMapping(sources[i].Color, TargetAt(i), sources[i].Share, roles[i]);
            return mappings;
        }

        private void DrawComparison()
        {
            EditorGUILayout.Space(6);
            EditorGUILayout.LabelField("補正対象の比較", EditorStyles.boldLabel);
            using (new EditorGUILayout.HorizontalScope())
            {
                DrawPreview("補正前", before);
                DrawPreview("補正後", after);
            }
            EditorGUILayout.LabelField("アバター上の合成は TTT プレビューに反映されます。", EditorStyles.wordWrappedMiniLabel);
        }

        private static void DrawPreview(string label, Texture2D texture)
        {
            using (new EditorGUILayout.VerticalScope())
            {
                EditorGUILayout.LabelField(label, EditorStyles.miniBoldLabel);
                var rect = GUILayoutUtility.GetRect(75f, 120f, GUILayout.ExpandWidth(true));
                if (texture != null && Event.current.type == EventType.Repaint)
                    EditorGUI.DrawTextureTransparent(rect, texture, ScaleMode.ScaleToFit);
            }
        }

        private void SetShowDetails(bool value)
        {
            if (showDetails == value) return;
            showDetails = value;
            if (showDetails) RefreshAfter();
            else ReleaseComparison();
        }

        private void ReleaseComparison()
        {
            if (after) DestroyImmediate(after);
            if (inputRegions) DestroyImmediate(inputRegions);
            if (inputMask) DestroyImmediate(inputMask);
            after = inputRegions = inputMask = null;
        }

        private void RefreshAfter()
        {
            if (!showDetails || input == null) return;

            var active = RenderTexture.active;
            var result = RenderTexture.GetTemporary(input.width, input.height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
            Texture2D display = null;
            Texture2D savedRegionMap = null;
            try
            {
                var mappings = Layer.MappingsWithBase();
                var analysis = inputAnalysis;
                if (inputData.Coverage != null && PaletteRecolorRenderer.HasChanges(mappings))
                {
                    if (!inputMask)
                        inputMask = UvCoverageMask.CreateTexture(inputData.Coverage, input.width, input.height);
                    if (!SourcesMatch(mappings))
                    {
                        analysis = inputData.Analyze(PaletteRecolorRenderer.GetSources(mappings));
                        savedRegionMap = PaletteRecolorRenderer.CreateRegionMap(analysis, input.width, input.height, inputData.Coverage);
                    }
                    else if (!inputRegions)
                        inputRegions = PaletteRecolorRenderer.CreateRegionMap(analysis, input.width, input.height, inputData.Coverage);
                    mappings = PaletteColors.AlignSavedShades(analysis.Sources, analysis.Boundaries, mappings);
                }
                PaletteRecolorRenderer.Draw(input, result, inputMask, savedRegionMap ? savedRegionMap : inputRegions,
                    mappings, Layer.Lightness, patterns: analysis?.Patterns, palette: Layer);
                RenderTexture.active = result;
                display = MakeDisplayTexture(input.width, input.height);
                display.ReadPixels(new Rect(0, 0, input.width, input.height), 0, 0, false);
                display.Apply(false, true);
                if (after != null) DestroyImmediate(after);
                after = display;
                display = null;
            }
            catch (Exception ex)
            {
                SetMessage("補正のプレビューを表示できません。 " + ex.GetBaseException().Message, MessageType.Error);
            }
            finally
            {
                RenderTexture.active = active;
                RenderTexture.ReleaseTemporary(result);
                if (display != null) DestroyImmediate(display);
                if (savedRegionMap != null) DestroyImmediate(savedRegionMap);
            }
        }

        private static Texture2D MakeDisplayTexture(int width, int height) =>
            new Texture2D(width, height, TextureFormat.RGBA32, false, false) { hideFlags = HideFlags.HideAndDontSave };

        private void UpdateLayer(bool recordUndo = true)
        {
            if (sources.Length == 0) return;

            var mappings = fixedPalette == null && Array.TrueForAll(roles, role => role == 0)
                ? Array.Empty<PaletteMapping>()
                : BuildMappings();
            if (!SettingsMatch(mappings))
            {
                if (recordUndo) Undo.SetCurrentGroupName("配色を変更");
                serializedObject.Update();
                var settings = serializedObject.FindProperty("regionPalette");
                settings.FindPropertyRelative("baseColor").colorValue = baseColor;
                settings.FindPropertyRelative("lightness").floatValue = lightness;
                settings.FindPropertyRelative("presetId").stringValue = presetId;
                settings.FindPropertyRelative("secondaryColor").colorValue = secondaryColor;
                settings.FindPropertyRelative("accentColor").colorValue = accentColor;
                settings.FindPropertyRelative("detailColor").colorValue = detailColor;
                if (IsGeneratedPalette)
                {
                    settings.FindPropertyRelative("harmonyRuleId").stringValue = PaletteHarmony.Rules[harmonyRuleIndex].Id;
                    settings.FindPropertyRelative("harmonyBaseColor").colorValue = harmonyBaseColor;
                    settings.FindPropertyRelative("keepHarmonyBase").boolValue = keepHarmonyBase;
                }

                var entries = settings.FindPropertyRelative("mappings");
                entries.arraySize = mappings.Length;
                for (int i = 0; i < mappings.Length; i++)
                {
                    var entry = entries.GetArrayElementAtIndex(i);
                    entry.FindPropertyRelative("source").colorValue = mappings[i].Source;
                    entry.FindPropertyRelative("target").colorValue = mappings[i].Target;
                    entry.FindPropertyRelative("share").floatValue = mappings[i].Share;
                    entry.FindPropertyRelative("role").intValue = mappings[i].Role;
                }
                bool applied = recordUndo ? serializedObject.ApplyModifiedProperties() :
                    serializedObject.ApplyModifiedPropertiesWithoutUndo();
                if (applied)
                    RefreshScenePreview();
            }
            loadedMappings = Layer.Mappings;
            RefreshAfter();
        }

        private void RefreshScenePreview()
        {
            ChangeNotifier.NotifyObjectUpdate(Layer);
            SceneView.RepaintAll();
        }

        private bool SettingsMatch(PaletteMapping[] mappings)
        {
            var saved = Layer.Mappings;
            if (saved.Length != mappings.Length || Layer.BaseColor != baseColor ||
                (Layer.PresetId ?? string.Empty) != presetId || Layer.SecondaryColor != secondaryColor ||
                Layer.AccentColor != accentColor || Layer.DetailColor != detailColor ||
                !Mathf.Approximately(Layer.Lightness, lightness)) return false;
            if (!HarmonySettingsMatch()) return false;

            for (int i = 0; i < saved.Length; i++)
            {
                if (saved[i].Source != mappings[i].Source || saved[i].Target != mappings[i].Target ||
                    saved[i].Role != mappings[i].Role || !Mathf.Approximately(saved[i].Share, mappings[i].Share)) return false;
            }
            return true;
        }

        private bool HarmonySettingsMatch() =>
            !IsGeneratedPalette || (Layer.HarmonyRuleId == PaletteHarmony.Rules[harmonyRuleIndex].Id &&
                Layer.HarmonyBaseColor == harmonyBaseColor && Layer.KeepHarmonyBase == keepHarmonyBase);

        private void SetMessage(string text, MessageType type)
        {
            message = text;
            messageType = type;
        }

        private void ReleasePreviews()
        {
            uvSelection.Release();
            ReleaseComparison();
            if (input != null) DestroyImmediate(input);
            if (before != null) DestroyImmediate(before);
            input = before = null;
            inputData = null;
            analyzedInput = null;
            inputAnalysis = null;
        }
    }
}
