using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace TTTPaletteRecolor.Editor
{
    internal sealed class PaletteLibraryView
    {
        private const string FavoritesKey = "GokouKotori.TTTPaletteRecolor.FavoritePresets";
        private const int AllCategories = 0;
        private const int FavoritesCategory = 1;
        private const int FirstPresetCategory = 2;
        private const float CardHeight = 47f;
        private const float Gap = 5f;
        private const float FavoriteWidth = 24f;

        private static readonly string[] CategoryOptions = BuildCategoryOptions();
        private static readonly Dictionary<string, GUIContent> PaletteLabels = BuildPaletteLabels();
        private static readonly GUIContent RandomLabel = new GUIContent("ランダム", "表示中のパレットから選びます。");
        private static readonly GUIContent AddFavoriteLabel = new GUIContent("☆", "お気に入りに追加");
        private static readonly GUIContent RemoveFavoriteLabel = new GUIContent("★", "お気に入りから外す");
        private static readonly System.Random Random = new System.Random();
        private static HashSet<string> favorites;
        private static int favoritesVersion;

        private readonly List<PalettePreset> visible = new List<PalettePreset>();
        private int category;
        private string search = string.Empty;
        private bool sortByBase;
        private Color previousBaseColor;
        private bool filterChanged = true;
        private int seenFavoritesVersion;
        private Vector2 scroll;
        private string revealId;

        private static HashSet<string> Favorites => favorites ??= new HashSet<string>(
            EditorPrefs.GetString(FavoritesKey, string.Empty).Split(new[] { '|' }, StringSplitOptions.RemoveEmptyEntries),
            StringComparer.Ordinal);

        internal void Draw(string activeId, Color baseColor, Action<PalettePreset> apply)
        {
            UpdateResults(baseColor);
            int randomIndex = -1;

            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.LabelField("パレット集", EditorStyles.boldLabel);
                bool canPick = visible.Count > 1 || (visible.Count == 1 && visible[0].Id != activeId);
                using (new EditorGUI.DisabledScope(!canPick))
                    if (GUILayout.Button(RandomLabel, GUILayout.Width(82f)))
                        randomIndex = PickRandomIndex(activeId);
            }

            EditorGUI.BeginChangeCheck();
            using (new EditorGUILayout.HorizontalScope())
            {
                category = EditorGUILayout.Popup(category, CategoryOptions, GUILayout.Width(
                    Mathf.Clamp(EditorGUIUtility.currentViewWidth * .42f, 98f, 160f)));
                search = EditorGUILayout.TextField(search, EditorStyles.toolbarSearchField, GUILayout.MinWidth(60f));
            }
            using (new EditorGUILayout.HorizontalScope())
            {
                sortByBase = GUILayout.Toggle(sortByBase, "ベース色に近い順");
                GUILayout.FlexibleSpace();
                GUILayout.Label($"{visible.Count} 件", EditorStyles.miniLabel);
            }
            if (EditorGUI.EndChangeCheck())
            {
                filterChanged = true;
                scroll = Vector2.zero;
            }

            int revealIndex = randomIndex;
            if (revealId != null && Event.current.type == EventType.Repaint)
            {
                revealIndex = visible.FindIndex(preset => preset.Id == revealId);
                revealId = null;
            }
            int clickedIndex = DrawResults(activeId, revealIndex);
            var selectedIndex = randomIndex >= 0 ? randomIndex : clickedIndex;
            if (selectedIndex < 0) return;

            var selected = visible[selectedIndex];
            if (sortByBase)
                revealId = selected.Id;
            apply(selected);
        }

        private void UpdateResults(Color baseColor)
        {
            bool newBase = sortByBase && previousBaseColor != baseColor;
            if (!filterChanged && !newBase && seenFavoritesVersion == favoritesVersion)
                return;

            visible.Clear();
            var term = search.Trim();
            foreach (var preset in PalettePresetLibrary.Presets)
            {
                bool inCategory = category == AllCategories || category == FirstPresetCategory + preset.Category ||
                    (category == FavoritesCategory && Favorites.Contains(preset.Id));
                if (inCategory && (term.Length == 0 || preset.Name.IndexOf(term, StringComparison.OrdinalIgnoreCase) >= 0 ||
                    PalettePresetLibrary.Categories[preset.Category].IndexOf(term, StringComparison.OrdinalIgnoreCase) >= 0))
                    visible.Add(preset);
            }

            if (sortByBase)
            {
                Vector3 basis = PaletteColors.ToLab(baseColor);
                visible.Sort((left, right) =>
                {
                    float first = (PaletteColors.ToLab(left.Base) - basis).sqrMagnitude;
                    float second = (PaletteColors.ToLab(right.Base) - basis).sqrMagnitude;
                    int order = first.CompareTo(second);
                    return order == 0 ? string.CompareOrdinal(left.Id, right.Id) : order;
                });
            }

            seenFavoritesVersion = favoritesVersion;
            previousBaseColor = baseColor;
            filterChanged = false;
        }

        private int DrawResults(string activeId, int revealIndex)
        {
            int columns = Mathf.Clamp(Mathf.FloorToInt((EditorGUIUtility.currentViewWidth - 40f) / 120f), 1, 5);
            int rows = Mathf.CeilToInt(visible.Count / (float)columns);
            float contentHeight = Mathf.Max(30f, rows * CardHeight + Mathf.Max(0, rows - 1) * Gap);
            float height = Mathf.Min(contentHeight, 260f);
            Rect viewport = GUILayoutUtility.GetRect(0f, height, GUILayout.ExpandWidth(true));
            float scrollbar = contentHeight > height ? GUI.skin.verticalScrollbar.fixedWidth + 2f : 0f;
            float contentWidth = Mathf.Max(0f, viewport.width - scrollbar);
            float cardWidth = Mathf.Max(0f, (contentWidth - (columns - 1) * Gap) / columns);
            var viewRect = new Rect(0f, 0f, contentWidth, contentHeight);

            if (revealIndex >= 0)
            {
                float top = revealIndex / columns * (CardHeight + Gap);
                float bottom = top + CardHeight;
                if (top < scroll.y)
                    scroll.y = top;
                else if (bottom > scroll.y + height)
                    scroll.y = bottom - height;
            }

            int clicked = -1;
            scroll = GUI.BeginScrollView(viewport, scroll, viewRect);
            if (visible.Count == 0)
                GUI.Label(viewRect, "条件に合うパレットがありません。", EditorStyles.centeredGreyMiniLabel);

            for (int i = 0; i < visible.Count; i++)
            {
                var rect = new Rect(i % columns * (cardWidth + Gap), i / columns * (CardHeight + Gap), cardWidth, CardHeight);
                if (DrawCard(rect, visible[i], visible[i].Id == activeId))
                    clicked = i;
            }
            GUI.EndScrollView();
            return clicked;
        }

        private static bool DrawCard(Rect bounds, PalettePreset preset, bool active)
        {
            var favoriteRect = new Rect(bounds.xMax - FavoriteWidth, bounds.y, FavoriteWidth, bounds.height);
            var selectRect = new Rect(bounds.x, bounds.y, Mathf.Max(0f, bounds.width - FavoriteWidth - 1f), bounds.height);
            bool favorite = Favorites.Contains(preset.Id);
            var favoriteLabel = favorite ? RemoveFavoriteLabel : AddFavoriteLabel;
            bool selected = GUI.Toggle(selectRect, active, PaletteLabels[preset.Id], EditorStyles.miniButton) != active;
            if (GUI.Toggle(favoriteRect, favorite, favoriteLabel, EditorStyles.miniButton) != favorite)
            {
                if (favorite)
                    Favorites.Remove(preset.Id);
                else
                    Favorites.Add(preset.Id);
                EditorPrefs.SetString(FavoritesKey, string.Join("|", Favorites));
                favoritesVersion++;
            }

            if (Event.current.type == EventType.Repaint && selectRect.width > 10f)
            {
                var swatch = new Rect(selectRect.x + 4f, selectRect.y + 5f, selectRect.width - 8f, 17f);
                DrawSwatches(swatch, preset);
                var label = new Rect(swatch.x, swatch.yMax + 2f, swatch.width, 17f);
                GUI.Label(label, preset.Name, active ? EditorStyles.miniBoldLabel : EditorStyles.miniLabel);
            }
            return selected;
        }

        private static void DrawSwatches(Rect rect, PalettePreset preset)
        {
            float first = Mathf.Round(rect.width * .42f);
            float second = Mathf.Round(rect.width * .26f);
            float third = Mathf.Round(rect.width * .18f);
            EditorGUI.DrawRect(new Rect(rect.x, rect.y, first, rect.height), preset.Base);
            EditorGUI.DrawRect(new Rect(rect.x + first, rect.y, second, rect.height), preset.Secondary);
            EditorGUI.DrawRect(new Rect(rect.x + first + second, rect.y, third, rect.height), preset.Accent);
            EditorGUI.DrawRect(new Rect(rect.x + first + second + third, rect.y, rect.width - first - second - third, rect.height), preset.Detail);
        }

        private int PickRandomIndex(string activeId)
        {
            int index = Random.Next(visible.Count);
            if (visible.Count > 1 && visible[index].Id == activeId)
                index = (index + Random.Next(1, visible.Count)) % visible.Count;
            return index;
        }

        private static string[] BuildCategoryOptions()
        {
            var options = new string[PalettePresetLibrary.Categories.Length + FirstPresetCategory];
            options[AllCategories] = "すべてのカテゴリ";
            options[FavoritesCategory] = "お気に入り";
            Array.Copy(PalettePresetLibrary.Categories, 0, options, FirstPresetCategory, PalettePresetLibrary.Categories.Length);
            return options;
        }

        private static Dictionary<string, GUIContent> BuildPaletteLabels()
        {
            var labels = new Dictionary<string, GUIContent>(PalettePresetLibrary.Presets.Length, StringComparer.Ordinal);
            foreach (var preset in PalettePresetLibrary.Presets)
                labels.Add(preset.Id, new GUIContent(string.Empty, $"{preset.Name}（{PalettePresetLibrary.Categories[preset.Category]}）"));
            return labels;
        }
    }
}
