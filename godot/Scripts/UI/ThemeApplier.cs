using System;
using Game.Network;
using Game.Theme;
using Godot;

namespace Game.UI;

/// <summary>
/// ThemeManager.OnThemeChanged와 페이즈 전환 이벤트를 구독해
/// 2D 셰이더 무대 배경, 페이즈 무드 조명, 커스텀 한글 게임 폰트(display_font/body_font),
/// 아웃라인·드롭 섀도우가 적용된 보드게임풍 Godot.Theme 팔레트를 실시간 반영한다.
/// (BGM 크로스페이드 및 SFX 재생은 AudioManagerNode가 전담한다.)
/// </summary>
[GlobalClass]
public partial class ThemeApplier : Node
{
    private ThemeManager? _themeManager;
    private SessionSecurityBridge? _securityBridge;
    private Control? _themeRoot;
    private StageBackdropNode? _stageBackdrop;
    private GamePhase _currentPhase = GamePhase.Lobby;

    public event Action<ThemeData>? OnThemeApplied;

    /// <summary>
    /// res://Assets/Fonts/display_font.ttf(.otf)가 존재하면 해당 제목·배너용 폰트를 라벨/버튼에 적용한다.
    /// </summary>
    public static void ApplyDisplayFontIfAvailable(Control control)
    {
        var displayFont = ArtTextureLoader.LoadCustomFont("display_font");
        if (displayFont is not null)
        {
            control.AddThemeFontOverride("font", displayFont);
        }
    }

    public void Initialize(
        ThemeManager themeManager,
        SessionSecurityBridge? securityBridge,
        Control themeRoot,
        StageBackdropNode stageBackdrop)
    {
        Unsubscribe();

        _themeManager = themeManager;
        _securityBridge = securityBridge;
        _themeRoot = themeRoot;
        _stageBackdrop = stageBackdrop;

        _themeManager.OnThemeChanged += HandleThemeChanged;
        if (_securityBridge is not null)
        {
            _securityBridge.OnPhaseChanged += HandlePhaseChanged;
            _currentPhase = _securityBridge.CurrentPhaseSnapshot.Phase;
        }

        if (_themeManager.CurrentTheme is not null)
        {
            ApplyTheme(_themeManager.CurrentTheme);
        }

        _stageBackdrop.TransitionPhaseMood(_currentPhase);
    }

    public override void _ExitTree()
    {
        Unsubscribe();
    }

    private void Unsubscribe()
    {
        if (_themeManager is not null)
        {
            _themeManager.OnThemeChanged -= HandleThemeChanged;
        }

        if (_securityBridge is not null)
        {
            _securityBridge.OnPhaseChanged -= HandlePhaseChanged;
        }
    }

    private void HandleThemeChanged(ThemeData theme)
    {
        ApplyTheme(theme);
    }

    private void HandlePhaseChanged(PhaseSnapshot snapshot)
    {
        _currentPhase = snapshot.Phase;
        _stageBackdrop?.TransitionPhaseMood(_currentPhase);
    }

    public void ApplyTheme(ThemeData? theme)
    {
        if (theme is null)
        {
            return;
        }

        _stageBackdrop?.ApplyTheme(theme);

        if (_themeRoot is not null)
        {
            _themeRoot.Theme = BuildGodotTheme(theme);
        }

        OnThemeApplied?.Invoke(theme);
    }

    private static Godot.Theme BuildGodotTheme(ThemeData data)
    {
        var uiTheme = new Godot.Theme();

        // 커스텀 한글 게임 폰트 자동 드롭인 로드 (godot/Assets/Fonts/body_font.*, display_font.*)
        var displayFont = ArtTextureLoader.LoadCustomFont("display_font");
        var bodyFont = ArtTextureLoader.LoadCustomFont("body_font") ?? displayFont;
        if (bodyFont is not null)
        {
            uiTheme.DefaultFont = bodyFont;
            uiTheme.SetFont("font", "Label", bodyFont);
            uiTheme.SetFont("font", "Button", displayFont ?? bodyFont);
            uiTheme.SetFont("font", "OptionButton", bodyFont);
            uiTheme.SetFont("font", "LineEdit", bodyFont);
            uiTheme.SetFont("normal_font", "RichTextLabel", bodyFont);
        }

        StyleBox panelStyle;
        if (data.UiFrameTexture is not null)
        {
            var textureStyle = new StyleBoxTexture
            {
                Texture = data.UiFrameTexture
            };
            textureStyle.SetContentMarginAll(10f);
            panelStyle = textureStyle;
        }
        else
        {
            // 밝은 낮 배경 위에서도 묵직하게 대비가 살아나는 보드게임형 반투명 프레임
            var flatPanel = new StyleBoxFlat
            {
                BgColor = data.PrimaryColor,
                BorderColor = data.AccentColor with { A = 0.82f },
                ShadowColor = data.PanelShadowColor,
                ShadowSize = 8,
                ShadowOffset = new Vector2(0f, 4f)
            };
            flatPanel.SetBorderWidthAll(3);
            flatPanel.SetCornerRadiusAll(14);
            flatPanel.SetContentMarginAll(10f);
            panelStyle = flatPanel;
        }

        var buttonNormal = new StyleBoxFlat
        {
            BgColor = data.SecondaryColor,
            BorderColor = data.AccentColor with { A = 0.82f },
            ShadowColor = data.PanelShadowColor with { A = 0.45f },
            ShadowSize = 4,
            ShadowOffset = new Vector2(0f, 2f)
        };
        buttonNormal.SetBorderWidthAll(2);
        buttonNormal.SetCornerRadiusAll(10);
        buttonNormal.SetContentMarginAll(7f);

        var buttonHover = new StyleBoxFlat
        {
            BgColor = data.SecondaryColor.Lightened(0.18f),
            BorderColor = Colors.White with { A = 0.92f },
            ShadowColor = data.AccentColor with { A = 0.42f },
            ShadowSize = 6,
            ShadowOffset = new Vector2(0f, 2f)
        };
        buttonHover.SetBorderWidthAll(2);
        buttonHover.SetCornerRadiusAll(10);
        buttonHover.SetContentMarginAll(7f);

        var buttonPressed = new StyleBoxFlat
        {
            BgColor = data.AccentColor.Darkened(0.20f),
            BorderColor = data.AccentColor
        };
        buttonPressed.SetBorderWidthAll(2);
        buttonPressed.SetCornerRadiusAll(10);
        buttonPressed.SetContentMarginAll(7f);

        var buttonDisabled = new StyleBoxFlat
        {
            BgColor = data.PrimaryColor.Darkened(0.26f) with { A = 0.72f },
            BorderColor = data.SecondaryColor with { A = 0.34f }
        };
        buttonDisabled.SetBorderWidthAll(1);
        buttonDisabled.SetCornerRadiusAll(10);
        buttonDisabled.SetContentMarginAll(7f);

        var inputStyle = new StyleBoxFlat
        {
            BgColor = data.BackgroundTint.Darkened(0.14f) with { A = 0.94f },
            BorderColor = data.AccentColor with { A = 0.78f }
        };
        inputStyle.SetBorderWidthAll(2);
        inputStyle.SetCornerRadiusAll(9);
        inputStyle.SetContentMarginAll(6f);

        var inputReadOnlyStyle = new StyleBoxFlat
        {
            BgColor = data.PrimaryColor.Darkened(0.30f) with { A = 0.68f },
            BorderColor = data.SecondaryColor with { A = 0.34f }
        };
        inputReadOnlyStyle.SetBorderWidthAll(1);
        inputReadOnlyStyle.SetCornerRadiusAll(9);
        inputReadOnlyStyle.SetContentMarginAll(6f);

        var progressBg = new StyleBoxFlat
        {
            BgColor = data.BackgroundTint.Darkened(0.28f) with { A = 0.92f },
            BorderColor = data.AccentColor with { A = 0.58f }
        };
        progressBg.SetBorderWidthAll(2);
        progressBg.SetCornerRadiusAll(7);

        var progressFill = new StyleBoxFlat
        {
            BgColor = data.AccentColor
        };
        progressFill.SetCornerRadiusAll(6);

        uiTheme.SetStylebox("panel", "PanelContainer", panelStyle);
        uiTheme.SetStylebox("normal", "Button", buttonNormal);
        uiTheme.SetStylebox("hover", "Button", buttonHover);
        uiTheme.SetStylebox("pressed", "Button", buttonPressed);
        uiTheme.SetStylebox("disabled", "Button", buttonDisabled);
        uiTheme.SetStylebox("normal", "OptionButton", buttonNormal);
        uiTheme.SetStylebox("hover", "OptionButton", buttonHover);
        uiTheme.SetStylebox("pressed", "OptionButton", buttonPressed);
        uiTheme.SetStylebox("disabled", "OptionButton", buttonDisabled);
        uiTheme.SetStylebox("normal", "LineEdit", inputStyle);
        uiTheme.SetStylebox("read_only", "LineEdit", inputReadOnlyStyle);
        uiTheme.SetStylebox("focus", "LineEdit", buttonHover);
        uiTheme.SetStylebox("background", "ProgressBar", progressBg);
        uiTheme.SetStylebox("fill", "ProgressBar", progressFill);

        // 밝은 낮 무대에서도 글자가 선명하게 읽히도록 아웃라인 + 드롭 섀도우 기본 적용
        var outlineColor = new Color(0.03f, 0.08f, 0.16f, 0.88f);
        var shadowColor = new Color(0.0f, 0.0f, 0.0f, 0.48f);

        uiTheme.SetColor("font_color", "Label", data.TextColor);
        uiTheme.SetColor("font_outline_color", "Label", outlineColor);
        uiTheme.SetColor("font_shadow_color", "Label", shadowColor);
        uiTheme.SetConstant("outline_size", "Label", 2);
        uiTheme.SetConstant("shadow_offset_x", "Label", 0);
        uiTheme.SetConstant("shadow_offset_y", "Label", 2);

        uiTheme.SetColor("font_color", "Button", data.TextColor);
        uiTheme.SetColor("font_hover_color", "Button", Colors.White);
        uiTheme.SetColor("font_pressed_color", "Button", Colors.White);
        uiTheme.SetColor("font_disabled_color", "Button", data.TextColor with { A = 0.45f });
        uiTheme.SetColor("font_outline_color", "Button", outlineColor);
        uiTheme.SetConstant("outline_size", "Button", 2);

        uiTheme.SetColor("font_color", "OptionButton", data.TextColor);
        uiTheme.SetColor("font_hover_color", "OptionButton", Colors.White);
        uiTheme.SetColor("font_pressed_color", "OptionButton", Colors.White);
        uiTheme.SetColor("font_disabled_color", "OptionButton", data.TextColor with { A = 0.42f });
        uiTheme.SetColor("font_outline_color", "OptionButton", outlineColor);
        uiTheme.SetConstant("outline_size", "OptionButton", 2);
        uiTheme.SetColor("font_color", "LineEdit", data.TextColor);
        uiTheme.SetColor("font_uneditable_color", "LineEdit", data.TextColor with { A = 0.48f });
        uiTheme.SetColor("font_placeholder_color", "LineEdit", data.TextColor with { A = 0.68f });
        uiTheme.SetColor("default_color", "RichTextLabel", data.TextColor);

        // 1280x720 기준(바둑판 축소 시에도 선명히 읽히는 폰트 스케일)
        uiTheme.SetFontSize("font_size", "Label", 16);
        uiTheme.SetFontSize("font_size", "Button", 15);
        uiTheme.SetFontSize("font_size", "LineEdit", 15);
        uiTheme.SetFontSize("font_size", "OptionButton", 15);
        uiTheme.SetFontSize("normal_font_size", "RichTextLabel", 14);

        return uiTheme;
    }
}
