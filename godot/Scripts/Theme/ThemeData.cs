using Game.Domain;
using Godot;

namespace Game.Theme;

/// <summary>
/// 배경 2D 셰이더 무대 프리셋 구분.
/// </summary>
public enum StageBackdropStyle
{
    ArcticOcean,
    AquariumTank
}

/// <summary>
/// 게임 전체의 아트·색상·셰이더 무대·오디오·역할 표시 구성을 묶는 테마 데이터 리소스.
/// </summary>
[GlobalClass]
public partial class ThemeData : Resource
{
    [Export]
    public string ThemeId { get; set; } = string.Empty;

    [Export]
    public string ThemeName { get; set; } = string.Empty;

    [Export]
    public string Subtitle { get; set; } = string.Empty;

    [Export]
    public StageBackdropStyle BackdropStyle { get; set; } = StageBackdropStyle.ArcticOcean;

    [ExportGroup("Textures")]
    [Export]
    public Texture2D? BackgroundTexture { get; set; }

    [Export]
    public Texture2D? TableTexture { get; set; }

    [Export]
    public Texture2D? UiFrameTexture { get; set; }

    [ExportGroup("Color Palette")]
    [Export]
    public Color PrimaryColor { get; set; } = new(0.10f, 0.23f, 0.36f, 0.92f);

    [Export]
    public Color SecondaryColor { get; set; } = new(0.16f, 0.35f, 0.52f, 0.95f);

    [Export]
    public Color AccentColor { get; set; } = new(0.38f, 0.86f, 0.98f, 1.0f);

    [Export]
    public Color BackgroundTint { get; set; } = new(0.05f, 0.13f, 0.23f, 1.0f);

    [Export]
    public Color DangerColor { get; set; } = new(0.95f, 0.36f, 0.42f, 1.0f);

    [Export]
    public Color TextColor { get; set; } = new(0.95f, 0.98f, 1.0f, 1.0f);

    [Export]
    public Color PanelShadowColor { get; set; } = new(0.02f, 0.06f, 0.12f, 0.55f);

    [ExportGroup("Stage & Tabletop")]
    [Export]
    public Color WaterDeepColor { get; set; } = new(0.03f, 0.10f, 0.21f, 1.0f);

    [Export]
    public Color WaterShallowColor { get; set; } = new(0.09f, 0.27f, 0.44f, 1.0f);

    [Export]
    public Color AuroraOrCausticColor { get; set; } = new(0.28f, 0.90f, 0.78f, 1.0f);

    [Export]
    public Color TableSurfaceColor { get; set; } = new(0.84f, 0.95f, 1.0f, 0.94f);

    [Export]
    public Color TableRimColor { get; set; } = new(0.58f, 0.84f, 0.96f, 1.0f);

    [Export]
    public Color TableAccentColor { get; set; } = new(0.20f, 0.56f, 0.78f, 0.85f);

    [ExportGroup("Audio")]
    [Export]
    public AudioStream? LobbyBgm { get; set; }

    [Export]
    public AudioStream? DayBgm { get; set; }

    [Export]
    public AudioStream? NightBgm { get; set; }

    [Export]
    public AudioStream? ButtonClickSfx { get; set; }

    [Export]
    public AudioStream? PhaseTransitionSfx { get; set; }

    [Export]
    public AudioStream? EliminationSfx { get; set; }

    [ExportGroup("Roles")]
    [Export]
    public Godot.Collections.Array<RoleConfig> Roles { get; set; } = new();

    /// <summary>
    /// 테마에 등록된 역할 목록에서 지정된 RoleId의 표시 구성을 조회한다.
    /// </summary>
    public RoleConfig? GetRoleConfig(RoleId roleId)
    {
        foreach (var roleConfig in Roles)
        {
            if (roleConfig is not null && roleConfig.RoleId == roleId)
            {
                return roleConfig;
            }
        }

        return null;
    }

    public bool TryGetRoleConfig(RoleId roleId, out RoleConfig? config)
    {
        config = GetRoleConfig(roleId);
        return config is not null;
    }
}
