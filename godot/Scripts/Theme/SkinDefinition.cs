using System.Collections.Generic;
using Godot;

namespace Game.Theme;

/// <summary>
/// 물범 캐릭터 스킨 정의 리소스.
/// 기본 내장 스킨 8종(SkinId 0~7)뿐 아니라 추후 PNG+JSON 커스텀 스킨 확장을 고려해
/// 텍스처·매니페스트 경로·커스텀 여부 필드를 분리해 둔다.
/// </summary>
[GlobalClass]
public partial class SkinDefinition : Resource
{
    [Export]
    public int SkinId { get; set; }

    [Export]
    public string SkinKey { get; set; } = string.Empty;

    [Export]
    public string DisplayName { get; set; } = string.Empty;

    [Export(PropertyHint.MultilineText)]
    public string Description { get; set; } = string.Empty;

    [Export]
    public Color AccentTint { get; set; } = Colors.White;

    [Export]
    public Texture2D? SpriteTexture { get; set; }

    /// <summary>추후 사용자 PNG+JSON 커스텀 스킨 로더에서 참조할 매니페스트 경로.</summary>
    [Export]
    public string CustomManifestPath { get; set; } = string.Empty;

    [Export]
    public bool IsCustomSkin { get; set; }
}

/// <summary>
/// 기본 제공 물범 스킨 8종(SkinId 0~7) 카탈로그.
/// </summary>
public static class SealSkinCatalog
{
    public const int DefaultSkinId = 0;
    public const int DefaultSkinCount = 8;

    private static readonly (int Id, string Key, string Name, string Desc, Color Tint)[] BuiltInDefinitions =
    [
        (0, "default_harp", "기본 하프", "포근한 흰 털의 기본 하프 물범입니다.", new Color(0.92f, 0.96f, 0.99f, 1.0f)),
        (1, "beanie", "비니", "따뜻한 털 비니를 눌러쓴 물범입니다.", new Color(0.94f, 0.45f, 0.36f, 1.0f)),
        (2, "sunglasses", "선글라스", "빙하 반사광을 막는 쿨한 선글라스 물범입니다.", new Color(0.26f, 0.31f, 0.38f, 1.0f)),
        (3, "crown", "왕관", "황금 왕관을 쓴 물범 왕국의 귀족입니다.", new Color(0.98f, 0.80f, 0.24f, 1.0f)),
        (4, "scarf", "목도리", "포근한 니트 목도리를 두른 물범입니다.", new Color(0.35f, 0.78f, 0.62f, 1.0f)),
        (5, "snorkel", "스노클", "얼음 바다 탐험용 스노클을 착용한 물범입니다.", new Color(0.32f, 0.72f, 0.96f, 1.0f)),
        (6, "bucket", "양동이", "생선 양동이를 머리에 얹은 장난꾸러기 물범입니다.", new Color(0.68f, 0.74f, 0.80f, 1.0f)),
        (7, "mackerel_hat", "고등어 모자", "신선한 고등어 모자를 쓴 미식가 물범입니다.", new Color(0.45f, 0.64f, 0.88f, 1.0f))
    ];

    public static bool IsValidDefaultSkinId(int skinId) =>
        skinId is >= 0 and < DefaultSkinCount;

    public static Godot.Collections.Array<SkinDefinition> CreateDefaultSkinArray()
    {
        var skins = new Godot.Collections.Array<SkinDefinition>();
        foreach (var def in BuiltInDefinitions)
        {
            skins.Add(new SkinDefinition
            {
                SkinId = def.Id,
                SkinKey = def.Key,
                DisplayName = def.Name,
                Description = def.Desc,
                AccentTint = def.Tint,
                SpriteTexture = ArtTextureLoader.LoadSkinTexture(def.Id),
                CustomManifestPath = string.Empty,
                IsCustomSkin = false
            });
        }

        return skins;
    }

    public static IReadOnlyList<SkinDefinition> CreateDefaultSkins()
    {
        var list = new List<SkinDefinition>(BuiltInDefinitions.Length);
        foreach (var skin in CreateDefaultSkinArray())
        {
            list.Add(skin);
        }

        return list;
    }

    public static string GetDefaultSkinName(int skinId)
    {
        if (IsValidDefaultSkinId(skinId))
        {
            return BuiltInDefinitions[skinId].Name;
        }

        return BuiltInDefinitions[DefaultSkinId].Name;
    }
}
