using System;
using Game.Domain;
using Godot;

namespace Game.Theme;

/// <summary>
/// 현재 활성 ThemeData를 보관하고 런타임 테마 전환 시 C# 이벤트(OnThemeChanged)로 구독 계층에 알린다.
/// </summary>
[GlobalClass]
public partial class ThemeManager : Node
{
    [Export]
    public ThemeData? DefaultTheme { get; set; }

    [Export]
    public Godot.Collections.Array<ThemeData> AvailableThemes { get; set; } = new();

    [Export]
    public Godot.Collections.Array<SkinDefinition> AvailableSkins { get; set; } = new();

    /// <summary>현재 적용 중인 테마 리소스.</summary>
    public ThemeData? CurrentTheme { get; private set; }

    /// <summary>테마가 설정되거나 런타임에 변경될 때 발생하는 C# 이벤트.</summary>
    public event Action<ThemeData>? OnThemeChanged;

    public override void _Ready()
    {
        if (AvailableSkins.Count == 0)
        {
            AvailableSkins = SealSkinCatalog.CreateDefaultSkinArray();
        }

        if (CurrentTheme is not null)
        {
            return;
        }

        if (DefaultTheme is not null)
        {
            SetTheme(DefaultTheme);
            return;
        }

        foreach (var theme in AvailableThemes)
        {
            if (theme is not null)
            {
                SetTheme(theme);
                return;
            }
        }
    }

    /// <summary>
    /// 런타임 활성 테마를 교체하고 구독자에게 OnThemeChanged 이벤트를 전파한다.
    /// </summary>
    public bool SetTheme(ThemeData? theme)
    {
        if (theme is null)
        {
            return false;
        }

        if (ReferenceEquals(CurrentTheme, theme))
        {
            return false;
        }

        CurrentTheme = theme;
        OnThemeChanged?.Invoke(theme);
        return true;
    }

    /// <summary>
    /// AvailableThemes 또는 DefaultTheme에서 ThemeId가 일치하는 테마를 찾아 전환한다.
    /// </summary>
    public bool SetThemeById(string themeId)
    {
        if (string.IsNullOrWhiteSpace(themeId))
        {
            return false;
        }

        if (DefaultTheme is not null &&
            string.Equals(DefaultTheme.ThemeId, themeId, StringComparison.Ordinal))
        {
            return SetTheme(DefaultTheme);
        }

        foreach (var theme in AvailableThemes)
        {
            if (theme is not null &&
                string.Equals(theme.ThemeId, themeId, StringComparison.Ordinal))
            {
                return SetTheme(theme);
            }
        }

        return false;
    }

    /// <summary>
    /// 현재 활성 테마 기준으로 지정된 RoleId의 표시 구성을 조회한다.
    /// </summary>
    public RoleConfig? GetRoleConfig(RoleId roleId) => CurrentTheme?.GetRoleConfig(roleId);

    /// <summary>
    /// 등록된 스킨 목록에서 SkinId에 해당하는 SkinDefinition을 조회한다. 없으면 기본 스킨(0)을 반환한다.
    /// </summary>
    public SkinDefinition? GetSkinDefinition(int skinId)
    {
        if (AvailableSkins.Count == 0)
        {
            AvailableSkins = SealSkinCatalog.CreateDefaultSkinArray();
        }

        SkinDefinition? fallback = null;
        foreach (var skin in AvailableSkins)
        {
            if (skin is null)
            {
                continue;
            }

            if (skin.SkinId == skinId)
            {
                return skin;
            }

            if (skin.SkinId == SealSkinCatalog.DefaultSkinId)
            {
                fallback = skin;
            }
        }

        return fallback ?? (AvailableSkins.Count > 0 ? AvailableSkins[0] : null);
    }
}
