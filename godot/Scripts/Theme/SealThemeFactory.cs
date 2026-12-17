using System.Collections.Generic;
using Game.Domain;
using Godot;

namespace Game.Theme;

/// <summary>
/// .tres 파일이 아직 없는 초기 실행 환경에서도 즉시 실행할 수 있도록
/// 확정된 물범 세계관 7종 역할군과 대비되는 무대 테마 2종(북극 유빙 마을 / 탈출! 아쿠아리움)을 생성하는 팩토리.
/// </summary>
public static class SealThemeFactory
{
    public const string ArcticThemeId = "arctic";
    public const string AquariumThemeId = "aquarium";
    public const string DefaultSealThemeId = ArcticThemeId;
    public const string DefaultSealThemeResourcePath = "res://Resources/Themes/seal_theme.tres";

    public static IReadOnlyList<(RoleId RoleId, string FileSlug, string BadgeSlug, string DisplayName, string Description)> DefaultRoleDefinitions { get; } =
    [
        (
            RoleId.Citizen,
            "seal_citizen",
            "citizen",
            "물범",
            "시민 진영 일반 주민. 밤 행동은 없으며 낮 토론과 투표로 포식자를 찾아내세요."
        ),
        (
            RoleId.Investigator,
            "seal_investigator",
            "investigator",
            "바이칼 물범",
            "시민 진영 조사관. 밤마다 생존자 1명이 누구를 방문했는지 추적합니다."
        ),
        (
            RoleId.Doctor,
            "seal_doctor",
            "doctor",
            "하프 물범",
            "시민 진영 의사. 밤마다 생존자 1명(본인 포함)을 보호해 범고래의 습격을 막습니다."
        ),
        (
            RoleId.Police,
            "seal_police",
            "police",
            "코끼리 물범",
            "시민 진영 경찰. 밤마다 생존자 1명의 소속 진영(시민 vs 포식자)을 판별합니다."
        ),
        (
            RoleId.Mafia,
            "seal_mafia",
            "mafia",
            "범고래",
            "포식자 진영 주력. 밤마다 생존자 1명을 지목해 탈락시킵니다. (밤당 1명 처치)"
        ),
        (
            RoleId.Blocker,
            "seal_blocker",
            "blocker",
            "레오파드 물범",
            "포식자 진영 방해꾼. 밤마다 생존자 1명의 밤 행동을 무효화합니다."
        ),
        (
            RoleId.Insane,
            "seal_insane",
            "insane",
            "점박이 물범",
            "시민 진영 변수 역할. 실제 능력 없이 시민 특수 직업으로 위장되어 왜곡된 정보를 받습니다."
        )
    ];

    public static Godot.Collections.Array<RoleConfig> CreateDefaultRoleConfigs()
    {
        var roles = new Godot.Collections.Array<RoleConfig>();
        foreach (var def in DefaultRoleDefinitions)
        {
            roles.Add(new RoleConfig
            {
                RoleId = def.RoleId,
                DisplayName = def.DisplayName,
                Description = def.Description,
                IconTexture = ArtTextureLoader.LoadRoleBadgeTexture(def.BadgeSlug)
            });
        }

        return roles;
    }

    /// <summary>
    /// 테마 1: 북극 유빙 마을 (arctic) — 깊은 북극해 물결 + 오로라 + 원형 유빙 테이블 + 차가운 빙하 UI 프레임.
    /// </summary>
    public static ThemeData CreateDefaultSealTheme() => CreateArcticTheme();

    public static ThemeData CreateArcticTheme()
    {
        return new ThemeData
        {
            ThemeId = ArcticThemeId,
            ThemeName = "북극 유빙 마을",
            Subtitle = "맑은 빙하 바다와 밤하늘 오로라 아래 둥근 유빙 원탁",
            BackdropStyle = StageBackdropStyle.ArcticOcean,
            TableTexture = ArtTextureLoader.LoadTableTexture(ArcticThemeId),
            PrimaryColor = new Color(0.08f, 0.21f, 0.35f, 0.88f),
            SecondaryColor = new Color(0.14f, 0.37f, 0.56f, 0.95f),
            AccentColor = new Color(0.45f, 0.90f, 1.00f, 1.0f),
            BackgroundTint = new Color(0.06f, 0.16f, 0.28f, 1.0f),
            DangerColor = new Color(0.98f, 0.38f, 0.42f, 1.0f),
            TextColor = new Color(0.97f, 0.99f, 1.00f, 1.0f),
            PanelShadowColor = new Color(0.02f, 0.08f, 0.16f, 0.55f),
            // 낮 기준 청량한 북극 빙하 바다 팔레트 (밤/투표 전환은 StageBackdropNode 셰이더에서 극적으로 분리)
            WaterDeepColor = new Color(0.10f, 0.44f, 0.66f, 1.0f),
            WaterShallowColor = new Color(0.38f, 0.80f, 0.95f, 1.0f),
            AuroraOrCausticColor = new Color(0.26f, 0.98f, 0.78f, 1.0f),
            TableSurfaceColor = new Color(0.92f, 0.98f, 1.00f, 0.97f),
            TableRimColor = new Color(0.50f, 0.84f, 0.98f, 1.0f),
            TableAccentColor = new Color(0.18f, 0.56f, 0.80f, 0.90f),
            Roles = CreateDefaultRoleConfigs()
        };
    }

    /// <summary>
    /// 테마 2: 탈출! 아쿠아리움 (aquarium) — 햇살이 쏟아지는 터쿼이즈 수조 + 기포 + 코랄·시안 플로트 테이블.
    /// </summary>
    public static ThemeData CreateAquariumTheme()
    {
        return new ThemeData
        {
            ThemeId = AquariumThemeId,
            ThemeName = "탈출! 아쿠아리움",
            Subtitle = "햇살 광선과 기포가 피어오르는 대형 수족관 원형 플로트",
            BackdropStyle = StageBackdropStyle.AquariumTank,
            TableTexture = ArtTextureLoader.LoadTableTexture(AquariumThemeId),
            PrimaryColor = new Color(0.05f, 0.28f, 0.36f, 0.88f),
            SecondaryColor = new Color(0.10f, 0.47f, 0.56f, 0.95f),
            AccentColor = new Color(1.00f, 0.56f, 0.36f, 1.0f),
            BackgroundTint = new Color(0.05f, 0.24f, 0.33f, 1.0f),
            DangerColor = new Color(1.00f, 0.36f, 0.38f, 1.0f),
            TextColor = new Color(0.98f, 0.99f, 1.00f, 1.0f),
            PanelShadowColor = new Color(0.02f, 0.12f, 0.18f, 0.50f),
            // 낮 기준 햇살이 비추는 밝은 터쿼이즈 수족관 팔레트
            WaterDeepColor = new Color(0.08f, 0.48f, 0.62f, 1.0f),
            WaterShallowColor = new Color(0.32f, 0.88f, 0.92f, 1.0f),
            AuroraOrCausticColor = new Color(0.84f, 1.00f, 1.00f, 1.0f),
            TableSurfaceColor = new Color(1.00f, 0.96f, 0.88f, 0.97f),
            TableRimColor = new Color(1.00f, 0.50f, 0.36f, 1.0f),
            TableAccentColor = new Color(0.12f, 0.72f, 0.78f, 0.92f),
            Roles = CreateDefaultRoleConfigs()
        };
    }

    /// <summary>
    /// res://Resources/Themes/seal_theme.tres가 이미 존재하면 로드하고, 없으면 코드 팩토리 기본 테마(북극 유빙 마을)를 반환한다.
    /// </summary>
    public static ThemeData LoadOrCreateDefaultSealTheme()
    {
        if (ResourceLoader.Exists(DefaultSealThemeResourcePath))
        {
            var loaded = ResourceLoader.Load<ThemeData>(DefaultSealThemeResourcePath);
            if (loaded is not null)
            {
                return loaded;
            }
        }

        return CreateArcticTheme();
    }
}
