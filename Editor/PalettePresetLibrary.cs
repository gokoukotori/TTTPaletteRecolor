using UnityEngine;

namespace TTTPaletteRecolor.Editor
{
    internal readonly struct PalettePreset
    {
        internal readonly string Id;
        internal readonly string Name;
        internal readonly int Category;
        internal readonly Color Base;
        internal readonly Color Secondary;
        internal readonly Color Accent;
        internal readonly Color Detail;

        internal PalettePreset(string id, string name, int category, int baseRgb, int secondaryRgb, int accentRgb, int detailRgb)
        {
            Id = id;
            Name = name;
            Category = category;
            Base = FromRgb(baseRgb);
            Secondary = FromRgb(secondaryRgb);
            Accent = FromRgb(accentRgb);
            Detail = FromRgb(detailRgb);
        }

        private static Color FromRgb(int rgb) =>
            new Color32((byte)((rgb >> 16) & 0xFF), (byte)((rgb >> 8) & 0xFF), (byte)(rgb & 0xFF), byte.MaxValue);
    }

    internal static class PalettePresetLibrary
    {
        private const int Flowers = 0;
        private const int Waters = 1;
        private const int Earth = 2;
        private const int Minerals = 3;
        private const int Sweets = 4;
        private const int Classic = 5;
        private const int Neon = 6;
        private const int Street = 7;
        private const int Seasons = 8;

        internal static readonly string[] Categories =
        {
            "花と果実", "空と水辺", "森と大地", "石と金属", "菓子と飲み物",
            "クラシック", "夜とネオン", "スポーツと街着", "和色と四季"
        };

        // IDs identify presets saved in the editor. Keep them stable when revising display names or colors.
        internal static readonly PalettePreset[] Presets =
        {
            new("rose-and-ivy", "薔薇と蔦", Flowers, 0xB64B65, 0xF3D9CF, 0x365C47, 0x6C354F),
            new("plum-sprig", "梅の小枝", Flowers, 0xA04574, 0xE9B5BB, 0x563A41, 0xF4D8C2),
            new("apricot-bloom", "杏の花", Flowers, 0xE99079, 0xF5E5D2, 0x6D8A6C, 0xB97A60),
            new("fig-skin", "いちじくの皮", Flowers, 0x663E66, 0xC89AA2, 0xB8C676, 0x372A48),
            new("citrus-leaves", "柑橘と若葉", Flowers, 0xE99C31, 0xF4DE94, 0x497457, 0xFFF1D4),
            new("iris-at-dawn", "朝のアイリス", Flowers, 0x7773AF, 0xD7CAF0, 0xD4A043, 0x4C486F),
            new("wild-berries", "野いちご", Flowers, 0xC84958, 0xF0B5B2, 0x74926E, 0x59433C),

            new("quiet-lake", "湖の朝", Waters, 0x4E879F, 0xC5DADB, 0x856B52, 0xD8A978),
            new("tide-pool", "潮だまり", Waters, 0x246B79, 0x8DBDAF, 0xF09A79, 0x153E4C),
            new("sea-fog", "朝霧の海", Waters, 0x7296A6, 0xE2E8E5, 0x525674, 0xB77D67),
            new("blue-horizon", "夏の水平線", Waters, 0x397EBF, 0xB8DAEB, 0xFFD368, 0x235775),
            new("sunset-surf", "夕暮れの波", Waters, 0x3D5277, 0xD09A9E, 0xF4A764, 0xF8D6B9),
            new("green-lagoon", "緑の入り江", Waters, 0x2A8F86, 0xA1D4BE, 0xE4C176, 0x174F57),
            new("glacier-stream", "氷河の流れ", Waters, 0x68AFD1, 0xE5F4F7, 0x2D5E8E, 0x8AC3B8),

            new("cedar-grove", "杉林の小径", Earth, 0x3E5942, 0xAF9C79, 0xCE8054, 0xDED4BE),
            new("mossy-wall", "苔むした石垣", Earth, 0x6D783F, 0xC0B6A0, 0x714C42, 0x454D39),
            new("clay-canyon", "赤土の谷", Earth, 0xA95C4A, 0xD9AD82, 0x487275, 0x6E4E58),
            new("golden-meadow", "干し草の丘", Earth, 0xB3934C, 0xE4CD91, 0x506449, 0xF6E6CA),
            new("sage-and-dune", "セージと砂丘", Earth, 0x839A79, 0xE7D4AE, 0x9A6255, 0x41554B),
            new("fern-canopy", "シダの木陰", Earth, 0x327456, 0x91AF77, 0xDBB481, 0x593F32),
            new("autumn-soil", "落ち葉の絨毯", Earth, 0x7D5042, 0xCE9F71, 0xBD5638, 0xA8A27D),

            new("copper-patina", "銅板の緑青", Minerals, 0x468E82, 0xA4BC9C, 0xBA6944, 0x2A5051),
            new("smoky-quartz", "煙水晶", Minerals, 0x786773, 0xC2ABB4, 0xDDD1B9, 0x4A3F52),
            new("steel-rivet", "鋼板とリベット", Minerals, 0x545E6D, 0xA6B2BA, 0xD78F47, 0xE8D7BB),
            new("jade-cabochon", "翡翠のカボション", Minerals, 0x347E67, 0x9EC8A5, 0xC7A55B, 0x304B42),
            new("pink-granite", "桃色の花崗岩", Minerals, 0xA77D80, 0xD8C2B5, 0x526269, 0xE6D8D2),
            new("slate-and-tin", "粘板岩と錫", Minerals, 0x44505C, 0xB8C0BE, 0x8B9DAE, 0xC48871),
            new("malachite-veins", "孔雀石の縞", Minerals, 0x227260, 0x8ECAAA, 0x273A3C, 0xD3CBB1),

            new("peach-sorbet", "桃のソルベ", Sweets, 0xEEA299, 0xF9DFC3, 0xB07193, 0x915E66),
            new("matcha-parfait", "抹茶パフェ", Sweets, 0x78944D, 0xEEDDB6, 0x93536E, 0x515641),
            new("blackberry-cream", "ベリーとクリーム", Sweets, 0x7D497D, 0xF2E6DF, 0xD88FA8, 0x504060),
            new("caramel-flan", "カラメルプリン", Sweets, 0xC18343, 0xF6DB9F, 0x714840, 0xFFF0DB),
            new("lemon-soda", "レモンソーダ", Sweets, 0xE7CD54, 0xEEF2C9, 0x519EAD, 0xF5A96E),
            new("cocoa-mint", "ココアとミント", Sweets, 0x715351, 0xA5D8BD, 0xE6C5A6, 0x447868),
            new("blueberry-milk", "ブルーベリーミルク", Sweets, 0x8F85B9, 0xE5D8E9, 0x557FA2, 0xF7ECF2),

            new("burgundy-velvet", "深紅のベルベット", Classic, 0x743A4A, 0xB998A0, 0xD2B367, 0x352E45),
            new("old-library", "古い書斎", Classic, 0x414E46, 0xC1A884, 0x8F513E, 0xDAD1A9),
            new("navy-tailcoat", "紺の燕尾服", Classic, 0x354466, 0xB9C4D0, 0xD29D64, 0x584B51),
            new("porcelain-cup", "磁器のティーカップ", Classic, 0xE6DED0, 0x667E99, 0xB57B61, 0x85566A),
            new("opera-stalls", "劇場の客席", Classic, 0x483342, 0x9A5063, 0xBEA476, 0xE9D6C1),
            new("forest-tweed", "緑のツイード", Classic, 0x555E47, 0xB7B096, 0xA26A4C, 0x697A67),
            new("lavender-silk", "藤色の絹", Classic, 0x7B687E, 0xD3C3CE, 0x715365, 0xD9C4AA),

            new("sign-after-rain", "雨上がりの看板", Neon, 0x293C59, 0x168C9A, 0xF374A8, 0xD6DBF8),
            new("purple-arcade", "紫のゲーム街", Neon, 0x472D75, 0x885CCF, 0xF8A64F, 0x50C2A7),
            new("laser-mint", "ミント色のレーザー", Neon, 0x164F57, 0x42D2B4, 0xD8EF83, 0x365B93),
            new("midnight-vending", "真夜中の自販機", Neon, 0x30334F, 0xBBBBE4, 0xEF636E, 0x59899E),
            new("electric-violet", "紫電", Neon, 0x5D4CAB, 0xF2A5C8, 0x63DDD8, 0x252C52),
            new("amber-crossing", "深夜の交差点", Neon, 0x3B4241, 0x969D90, 0xF5B337, 0xC56754),
            new("ultraviolet-club", "青紫の照明", Neon, 0x3D397E, 0x688AD0, 0xE97DB8, 0x73E2AA),

            new("team-jacket", "赤のチームジャケット", Street, 0xBC4B45, 0xE8DDD0, 0x334B5E, 0xE4AC66),
            new("blue-court", "青いコート", Street, 0x3669B3, 0xD1E0EF, 0xE5AF5E, 0x34435B),
            new("cargo-olive", "カーキのカーゴ", Street, 0x6D7452, 0xD0C8A8, 0xD37C50, 0x424744),
            new("skate-tape", "スケートのグリップテープ", Street, 0x4C495E, 0xA69BC6, 0xE9CE68, 0xDF766D),
            new("orange-runner", "橙のランニングシューズ", Street, 0xDC744C, 0xF1DEBA, 0x427A76, 0x944A5D),
            new("track-green", "緑のトラックウェア", Street, 0x337960, 0xE0E7D6, 0xBBA052, 0x3F566D),
            new("washed-denim", "色落ちしたデニム", Street, 0x5A7697, 0xA9BDD0, 0xB96B61, 0xE4CFAB),

            new("paper-and-indigo", "藍と和紙", Seasons, 0x38596D, 0xE7DCC1, 0xAE6453, 0x707355),
            new("persimmon-leaves", "柿の葉", Seasons, 0xAD7350, 0xD0B476, 0x6E6E4A, 0xEADBBA),
            new("winter-plum", "雪と寒梅", Seasons, 0xE3DBDF, 0x887081, 0xAF536D, 0x53636A),
            new("night-firefly", "宵の蛍", Seasons, 0x354C56, 0x6C8C7C, 0xDCD483, 0xA77467),
            new("azuki-and-rice", "小豆と白米", Seasons, 0x805569, 0xE0D3BC, 0x9C9B65, 0x947356),
            new("blue-morning-glory", "青い朝顔", Seasons, 0x596FAC, 0xCAD8EA, 0xAA6D96, 0x384970),
            new("cedar-and-frost", "霜の降りた杉", Seasons, 0x496361, 0xC7D2CA, 0xA48670, 0x456A81)
        };
    }
}
