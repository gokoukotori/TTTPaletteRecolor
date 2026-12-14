using System;
using System.Collections.Generic;
using net.rs64.TexTransTool.MultiLayerImage;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace TTTPaletteRecolor.Editor
{
    internal sealed class UvIslandSelectionView
    {
        private const float MaximumHeight = 240f;
        private static readonly Color32 IslandEdge = new(234, 239, 246, 175);
        private static readonly Color32 SelectedFill = new(35, 182, 220, 112);
        private static readonly Color32 SelectedEdge = new(123, 231, 255, 248);

        private bool? expanded;
        private Texture2D source;
        private Texture2D overlay;
        private List<UvIsland> islands;
        private int[] islandMap;
        private byte[] shownCoverage;
        private string error;

        internal void Draw(MultiLayerImageCanvas canvas, Texture2D preview, UvIslandId[] selection, byte[] coverage,
            bool pending, Action<UvIslandId> toggle, Action clear, bool findingParts, Action findOrCancel)
        {
            var status = selection.Length == 0 ? "全使用 UV" : $"{selection.Length} 件選択中";
            using (new EditorGUILayout.HorizontalScope())
            {
                expanded = EditorGUILayout.Foldout(expanded ?? selection.Length > 0,
                    $"UV アイランド（{status}）", true);
                using (new EditorGUI.DisabledScope(selection.Length == 0 || pending))
                    if (GUILayout.Button("選択をクリア", EditorStyles.miniButton, GUILayout.ExpandWidth(false)))
                    {
                        clear();
                        return;
                    }
            }

            if (expanded != true || !preview) return;
            if (source != preview && !pending) BuildMap(canvas, preview);
            if (!string.IsNullOrEmpty(error))
            {
                EditorGUILayout.HelpBox(error, MessageType.Error);
                return;
            }
            if (islandMap == null || islands.Count == 0) return;

            var selectedCoverage = selection.Length > 0 ? coverage : null;
            if (!overlay || !ReferenceEquals(selectedCoverage, shownCoverage)) RefreshOverlay(selectedCoverage);
            if (selectedCoverage != null)
            {
                int resolved = 0;
                foreach (var island in islands)
                    if (Array.IndexOf(selection, island.Id) >= 0) resolved++;
                if (resolved < selection.Length)
                    EditorGUILayout.HelpBox($"選択先が見つからない UV が {selection.Length - resolved} 件あります。", MessageType.Warning);
            }
            EditorGUILayout.LabelField("クリックで選択・解除", EditorStyles.miniLabel);
            using (new EditorGUI.DisabledScope(!findingParts && (pending || selection.Length == 0)))
            {
                var label = findingParts ? "部位の解析を中止" : "DINOv3 で類似部位を追加";
                if (GUILayout.Button(new GUIContent(label, "選択した島を基に、似た色と形の部位や継ぎ目でつながる裏面を追加します。")))
                    findOrCancel();
            }

            var region = GetPreviewRect(preview.width, preview.height);
            var current = Event.current;
            if (current.type == EventType.Repaint)
            {
                EditorGUI.DrawTextureTransparent(region, preview, ScaleMode.StretchToFill);
                GUI.DrawTexture(region, overlay, ScaleMode.StretchToFill, true);
            }

            if (pending || !region.Contains(current.mousePosition)) return;
            int x = Mathf.Clamp(Mathf.FloorToInt((current.mousePosition.x - region.x) * preview.width / region.width),
                0, preview.width - 1);
            int y = preview.height - 1 - Mathf.Clamp(
                Mathf.FloorToInt((current.mousePosition.y - region.y) * preview.height / region.height),
                0, preview.height - 1);
            int islandIndex = islandMap[y * preview.width + x];
            if (islandIndex < 0) return;
            EditorGUIUtility.AddCursorRect(region, MouseCursor.Link);
            if (current.type == EventType.MouseDown && current.button == 0)
            {
                toggle(islands[islandIndex].Id);
                current.Use();
            }
        }

        private static Rect GetPreviewRect(int width, int height)
        {
            float aspect = (float)width / height;
            float availableHeight = Mathf.Clamp((EditorGUIUtility.currentViewWidth - 48f) / aspect, 32f, MaximumHeight);
            var available = GUILayoutUtility.GetRect(0f, availableHeight, GUILayout.ExpandWidth(true));
            float fittedWidth = Mathf.Min(available.width, available.height * aspect);
            float fittedHeight = fittedWidth / aspect;
            return new Rect(available.center.x - fittedWidth * .5f, available.center.y - fittedHeight * .5f,
                fittedWidth, fittedHeight);
        }

        private void BuildMap(MultiLayerImageCanvas canvas, Texture2D preview)
        {
            Release();
            source = preview;
            var target = canvas.TargetTexture?.SelectTexture;
            if (!target) return;
            try
            {
                islands = UvCoverageMask.FindIslands(canvas);
                if (islands.Count > 0)
                    islandMap = UvCoverageMask.CreateIslandMap(islands, target, preview.width, preview.height);
            }
            catch (Exception ex)
            {
                error = "UV アイランドを表示できませんでした。 " + ex.GetBaseException().Message;
            }
        }

        private void RefreshOverlay(byte[] coverage)
        {
            int width = source.width;
            int height = source.height;
            var pixels = new Color32[islandMap.Length];
            for (int i = 0; i < pixels.Length; i++)
            {
                int island = islandMap[i];
                if (island < 0) continue;
                bool edge = IsEdge(i, width, height, island);
                if (coverage != null && coverage[i] != 0)
                    pixels[i] = edge ? SelectedEdge : SelectedFill;
                else if (edge)
                    pixels[i] = IslandEdge;
            }

            if (overlay) Object.DestroyImmediate(overlay);
            overlay = new Texture2D(width, height, TextureFormat.RGBA32, false)
            {
                hideFlags = HideFlags.HideAndDontSave,
                filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Clamp
            };
            overlay.SetPixels32(pixels);
            overlay.Apply(false, true);
            shownCoverage = coverage;
        }

        private bool IsEdge(int i, int width, int height, int island)
        {
            int x = i % width;
            int y = i / width;
            return x == 0 || x == width - 1 || y == 0 || y == height - 1 ||
                islandMap[i - 1] != island || islandMap[i + 1] != island ||
                islandMap[i - width] != island || islandMap[i + width] != island;
        }

        internal void Release()
        {
            if (overlay) Object.DestroyImmediate(overlay);
            source = overlay = null;
            islands = null;
            islandMap = null;
            shownCoverage = null;
            error = null;
        }
    }
}
