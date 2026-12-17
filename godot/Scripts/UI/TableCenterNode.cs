using System;
using Game.Network;
using Game.Theme;
using Godot;

namespace Game.UI;

/// <summary>
/// 화면 중앙에 그려지는 원형 유빙(북극 유빙 마을) / 수족관 플로트 테이블(탈출! 아쿠아리움) 렌더링 노드.
/// - `godot/Assets/Art/Tables/table_arctic.png` 또는 `table_aquarium.png`가 존재하면 고품질 PNG를 자동 우선 렌더링한다.
/// - PNG가 없을 때는 입체 단면(두께·그림자·균열 하이라이트 / 코랄-옐로우-시안 튜브 플로트)이 살아있는 프로시저럴 그래픽으로 폴백한다.
/// </summary>
[GlobalClass]
public partial class TableCenterNode : Control
{
    private StageBackdropStyle _style = StageBackdropStyle.ArcticOcean;
    private Color _surfaceColor = new(0.92f, 0.98f, 1.00f, 0.97f);
    private Color _rimColor = new(0.50f, 0.84f, 0.98f, 1.0f);
    private Color _accentColor = new(0.18f, 0.56f, 0.80f, 0.90f);
    private Color _shadowColor = new(0.02f, 0.08f, 0.16f, 0.48f);
    private GamePhase _currentPhase = GamePhase.Lobby;
    private float _pulseTime;

    private TextureRect _customTableRect = null!;
    private CenterContainer _centerEmblemContainer = null!;
    private Label _centerRoundLabel = null!;
    private Label _centerPhaseLabel = null!;
    private Tween? _emblemFadeTween;
    private bool _emblemDimmed;
    private bool _hasCustomTexture;
    private bool _built;

    /// <summary>
    /// 현재 중앙 원형 테이블의 중심 좌표와 (rx, ry) 반경을 반환한다.
    /// 말풍선/핑 오버레이 안전 배치 계산에 사용된다.
    /// </summary>
    public (Vector2 Center, float Rx, float Ry) GetTableEllipseMetrics()
    {
        var rectSize = Size;
        var center = rectSize * 0.5f;
        var rx = Mathf.Clamp(rectSize.X * 0.31f, 95f, 310f);
        var ry = Mathf.Clamp(rectSize.Y * 0.28f, 72f, 200f);
        return (center, rx, ry);
    }

    public override void _Ready()
    {
        EnsureBuilt();
    }

    private void EnsureBuilt()
    {
        if (_built)
        {
            return;
        }

        _built = true;
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        MouseFilter = MouseFilterEnum.Ignore;
        Resized += LayoutCustomTableTexture;

        // PNG 드롭인 중앙 테이블 슬롯 (투명 배경 보존 + 비율 유지 + Mipmap 필터링)
        _customTableRect = new TextureRect
        {
            Name = "CustomTableTextureRect",
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
            TextureFilter = TextureFilterEnum.LinearWithMipmaps,
            Visible = false,
            MouseFilter = MouseFilterEnum.Ignore
        };
        AddChild(_customTableRect);

        _centerEmblemContainer = new CenterContainer
        {
            Name = "TableCenterEmblem",
            MouseFilter = MouseFilterEnum.Ignore
        };
        AddChild(_centerEmblemContainer);
        _centerEmblemContainer.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);

        var stack = new VBoxContainer
        {
            Alignment = BoxContainer.AlignmentMode.Center,
            MouseFilter = MouseFilterEnum.Ignore
        };
        stack.AddThemeConstantOverride("separation", 2);
        _centerEmblemContainer.AddChild(stack);

        _centerRoundLabel = new Label
        {
            Text = "ROUND 1",
            HorizontalAlignment = HorizontalAlignment.Center,
            MouseFilter = MouseFilterEnum.Ignore
        };
        _centerRoundLabel.AddThemeFontSizeOverride("font_size", 18);
        _centerRoundLabel.AddThemeConstantOverride("outline_size", 3);
        _centerRoundLabel.AddThemeColorOverride("font_outline_color", new Color(1f, 1f, 1f, 0.85f));
        ThemeApplier.ApplyDisplayFontIfAvailable(_centerRoundLabel);
        stack.AddChild(_centerRoundLabel);

        _centerPhaseLabel = new Label
        {
            Text = "물범 원탁",
            HorizontalAlignment = HorizontalAlignment.Center,
            MouseFilter = MouseFilterEnum.Ignore
        };
        _centerPhaseLabel.AddThemeFontSizeOverride("font_size", 26);
        _centerPhaseLabel.AddThemeConstantOverride("outline_size", 4);
        _centerPhaseLabel.AddThemeColorOverride("font_outline_color", new Color(1f, 1f, 1f, 0.88f));
        ThemeApplier.ApplyDisplayFontIfAvailable(_centerPhaseLabel);
        stack.AddChild(_centerPhaseLabel);
    }

    /// <summary>
    /// 활성 말풍선/핑이 테이블 위에 떠 있는 동안 중앙 페이즈 안내 문구 알파를 0.16으로 부드럽게 낮춰
    /// 말풍선·화살표 가독성에 시각적으로 양보한다.
    /// </summary>
    public void SetCenterTextDimmed(bool dimmed)
    {
        EnsureBuilt();
        if (_emblemDimmed == dimmed)
        {
            return;
        }

        _emblemDimmed = dimmed;
        var targetAlpha = dimmed ? 0.16f : 1.0f;

        _emblemFadeTween?.Kill();
        if (!IsInsideTree())
        {
            _centerEmblemContainer.Modulate = new Color(1f, 1f, 1f, targetAlpha);
            return;
        }

        _emblemFadeTween = CreateTween();
        _emblemFadeTween.SetEase(Tween.EaseType.Out).SetTrans(Tween.TransitionType.Cubic);
        _emblemFadeTween.TweenProperty(_centerEmblemContainer, "modulate:a", targetAlpha, 0.22f);
    }

    public override void _ExitTree()
    {
        _emblemFadeTween?.Kill();
    }

    public override void _Process(double delta)
    {
        _pulseTime += (float)delta;
        QueueRedraw();
    }

    public void ApplyTheme(ThemeData theme)
    {
        EnsureBuilt();
        _style = theme.BackdropStyle;
        _surfaceColor = theme.TableSurfaceColor;
        _rimColor = theme.TableRimColor;
        _accentColor = theme.TableAccentColor;
        _shadowColor = theme.PanelShadowColor;

        var tableTex = theme.TableTexture ?? ArtTextureLoader.LoadTableTexture(theme.ThemeId);
        _hasCustomTexture = tableTex is not null;
        _customTableRect.Texture = tableTex;
        _customTableRect.Visible = _hasCustomTexture;
        LayoutCustomTableTexture();

        if (_style == StageBackdropStyle.AquariumTank && _hasCustomTexture)
        {
            // 수조 플로트 PNG의 터쿼이즈 물결 위에서 선명히 읽히는 화이트 + 짙은 청록 아웃라인
            _centerRoundLabel.AddThemeColorOverride("font_color", new Color(0.96f, 0.99f, 1.0f, 0.96f));
            _centerPhaseLabel.AddThemeColorOverride("font_color", Colors.White);
            _centerRoundLabel.AddThemeColorOverride("font_outline_color", new Color(0.03f, 0.20f, 0.28f, 0.95f));
            _centerPhaseLabel.AddThemeColorOverride("font_outline_color", new Color(0.03f, 0.20f, 0.28f, 0.96f));
            _centerRoundLabel.AddThemeConstantOverride("outline_size", 4);
            _centerPhaseLabel.AddThemeConstantOverride("outline_size", 5);
        }
        else
        {
            // 밝은 빙하 유빙 PNG 위에서 선명히 읽히는 짙은 빙하 네이비 + 밝은 설광 아웃라인
            var inkColor = _style == StageBackdropStyle.AquariumTank
                ? new Color(0.07f, 0.30f, 0.39f, 0.96f)
                : new Color(0.06f, 0.20f, 0.36f, 0.98f);

            _centerRoundLabel.AddThemeColorOverride("font_color", inkColor with { A = 0.88f });
            _centerPhaseLabel.AddThemeColorOverride("font_color", inkColor);
            _centerRoundLabel.AddThemeColorOverride("font_outline_color", new Color(1f, 1f, 1f, 0.92f));
            _centerPhaseLabel.AddThemeColorOverride("font_outline_color", new Color(1f, 1f, 1f, 0.95f));
            _centerRoundLabel.AddThemeConstantOverride("outline_size", 4);
            _centerPhaseLabel.AddThemeConstantOverride("outline_size", 5);
        }

        ThemeApplier.ApplyDisplayFontIfAvailable(_centerRoundLabel);
        ThemeApplier.ApplyDisplayFontIfAvailable(_centerPhaseLabel);
        UpdatePhaseTint();
        QueueRedraw();
    }

    public void UpdateCenterText(GamePhase phase, int roundNumber)
    {
        EnsureBuilt();
        _currentPhase = phase;
        _centerRoundLabel.Text = roundNumber > 0 ? $"ROUND {roundNumber}" : "TABLETOP";
        _centerPhaseLabel.Text = phase switch
        {
            GamePhase.RoleAssign => "역할 배정",
            GamePhase.Night => "심야 행동",
            GamePhase.DayDiscussion => "낮 토론",
            GamePhase.DayVote => "처형 투표",
            GamePhase.Result => "최종 결과",
            _ => "물범 원탁"
        };
        UpdatePhaseTint();
        QueueRedraw();
    }

    private void UpdatePhaseTint()
    {
        var tableTint = _currentPhase switch
        {
            GamePhase.Night => new Color(0.76f, 0.86f, 1.00f, 1.0f),
            GamePhase.DayVote => new Color(1.00f, 0.92f, 0.84f, 1.0f),
            _ => Colors.White
        };

        _customTableRect.Modulate = tableTint;
    }

    private void LayoutCustomTableTexture()
    {
        if (!_built || !_hasCustomTexture)
        {
            return;
        }

        var (center, rx, ry) = GetTableEllipseMetrics();
        var w = rx * 2.26f;
        var h = ry * 2.34f;
        _customTableRect.Position = new Vector2(center.X - w * 0.5f, center.Y - h * 0.5f);
        _customTableRect.Size = new Vector2(w, h);
    }

    public override void _Draw()
    {
        var rectSize = Size;
        if (rectSize.X < 60f || rectSize.Y < 60f)
        {
            return;
        }

        var (center, rx, ry) = GetTableEllipseMetrics();

        // 1. 외곽 잔물결 파동 링 (PNG 테이블 뒤에서도 물 위 부유감 연출)
        var ripplePhase = (_pulseTime * 0.45f) % 1.0f;
        var rippleAlpha = (1.0f - ripplePhase) * 0.46f;
        var rippleScale = 1.04f + ripplePhase * 0.17f;
        DrawEllipseOutline(center, rx * rippleScale, ry * rippleScale, Colors.White with { A = rippleAlpha }, 3.2f, 44);

        if (_hasCustomTexture)
        {
            // 드롭인 PNG 테이블이 존재할 때는 배경 물결 파동만 그리고 PNG 자체에 맡긴다.
            return;
        }

        var moodMul = _currentPhase switch
        {
            GamePhase.Night => new Color(0.78f, 0.87f, 1.0f, 1.0f),
            GamePhase.DayVote => new Color(1.0f, 0.92f, 0.84f, 1.0f),
            _ => Colors.White
        };

        if (_style == StageBackdropStyle.ArcticOcean)
        {
            DrawArcticIceFloeTable(center, rx, ry, moodMul);
        }
        else
        {
            DrawAquariumFloatTable(center, rx, ry, moodMul);
        }
    }

    private void DrawArcticIceFloeTable(Vector2 center, float rx, float ry, Color moodMul)
    {
        // 깊은 수중 그림자
        DrawStylizedEllipse(center + new Vector2(0f, 18f), rx * 1.05f, ry * 1.06f, _shadowColor, facetedIce: true);

        // 입체 유빙 하단 단면 (짙은 빙하 블루 두께)
        var deepIceSide = new Color(0.22f, 0.54f, 0.78f, 1.0f) * moodMul;
        DrawStylizedEllipse(center + new Vector2(0f, 12f), rx * 1.03f, ry * 1.03f, deepIceSide, facetedIce: true);

        // 입체 유빙 중간 테두리 (밝은 빙하 시안 단면)
        var midIceSide = _rimColor * moodMul;
        DrawStylizedEllipse(center + new Vector2(0f, 6f), rx * 1.015f, ry * 1.015f, midIceSide, facetedIce: true);

        // 메인 유빙 상단 설원 표면
        var surface = _surfaceColor * moodMul;
        DrawStylizedEllipse(center, rx, ry, surface, facetedIce: true);

        // 상단 좌상 설광 하이라이트 베벨
        var highlight = new Color(1f, 1f, 1f, 0.62f) * moodMul;
        DrawStylizedEllipse(center + new Vector2(-rx * 0.04f, -ry * 0.04f), rx * 0.90f, ry * 0.88f, highlight, facetedIce: true);

        // 내부 빙하 문양 링
        DrawEllipseOutline(center, rx * 0.86f, ry * 0.84f, _accentColor with { A = 0.50f }, 3.0f, 40);
        DrawEllipseOutline(center, rx * 0.55f, ry * 0.53f, _accentColor with { A = 0.28f }, 2.0f, 32);

        // 유빙 표면 균열 및 반사 하이라이트 선
        var crackColor = new Color(0.42f, 0.76f, 0.94f, 0.68f) * moodMul;
        DrawLine(center + new Vector2(-rx * 0.72f, -ry * 0.14f), center + new Vector2(-rx * 0.46f, -ry * 0.02f), crackColor, 2.8f, antialiased: true);
        DrawLine(center + new Vector2(-rx * 0.46f, -ry * 0.02f), center + new Vector2(-rx * 0.34f, ry * 0.16f), crackColor, 2.2f, antialiased: true);
        DrawLine(center + new Vector2(rx * 0.42f, ry * 0.24f), center + new Vector2(rx * 0.70f, ry * 0.08f), crackColor, 2.8f, antialiased: true);
        DrawLine(center + new Vector2(rx * 0.28f, -ry * 0.56f), center + new Vector2(rx * 0.48f, -ry * 0.34f), crackColor, 2.4f, antialiased: true);
    }

    private void DrawAquariumFloatTable(Vector2 center, float rx, float ry, Color moodMul)
    {
        // 수조 플로트 드롭 섀도우
        DrawStylizedEllipse(center + new Vector2(0f, 15f), rx * 1.05f, ry * 1.06f, _shadowColor, facetedIce: false);

        // 부풀어 오른 코랄-오렌지 튜브 하단 입체 그림자 링
        var coralDark = new Color(0.86f, 0.34f, 0.24f, 1.0f) * moodMul;
        DrawStylizedEllipse(center + new Vector2(0f, 8f), rx * 1.03f, ry * 1.03f, coralDark, facetedIce: false);

        // 코랄-오렌지 메인 외곽 튜브 링
        var coralMain = _rimColor * moodMul;
        DrawStylizedEllipse(center, rx * 1.02f, ry * 1.02f, coralMain, facetedIce: false);

        // 4방향 선명한 옐로우 플로트 스트라이프 마커
        var sunnyYellow = new Color(1.0f, 0.85f, 0.32f, 0.96f) * moodMul;
        for (var i = 0; i < 4; i++)
        {
            var angle = i * Mathf.Pi * 0.5f + Mathf.Pi * 0.25f;
            var p1 = center + new Vector2(Mathf.Cos(angle) * rx * 0.83f, Mathf.Sin(angle) * ry * 0.83f);
            var p2 = center + new Vector2(Mathf.Cos(angle) * rx * 1.01f, Mathf.Sin(angle) * ry * 1.01f);
            DrawLine(p1, p2, sunnyYellow, 12.0f, antialiased: true);
        }

        // 시안 테두리 내측 링
        var cyanRing = _accentColor * moodMul;
        DrawStylizedEllipse(center, rx * 0.88f, ry * 0.87f, cyanRing, facetedIce: false);

        // 따뜻한 모래·크림색 중앙 플로트 데크
        var deck = _surfaceColor * moodMul;
        DrawStylizedEllipse(center, rx * 0.81f, ry * 0.80f, deck, facetedIce: false);

        // 튜브 상단 글로시 광택 하이라이트 + 중앙 장식 링
        DrawEllipseOutline(center, rx * 0.95f, ry * 0.94f, Colors.White with { A = 0.55f }, 3.2f, 44);
        DrawEllipseOutline(center, rx * 0.54f, ry * 0.52f, cyanRing with { A = 0.36f }, 2.4f, 36);
    }

    private void DrawStylizedEllipse(Vector2 center, float rx, float ry, Color color, bool facetedIce)
    {
        var segments = facetedIce ? 18 : 44;
        var points = new Vector2[segments];
        for (var i = 0; i < segments; i++)
        {
            var angle = i * Mathf.Tau / segments;
            var jitter = facetedIce
                ? 1.0f + 0.045f * MathF.Sin(i * 2.7f) + 0.025f * MathF.Cos(i * 4.1f)
                : 1.0f;
            points[i] = center + new Vector2(Mathf.Cos(angle) * rx * jitter, Mathf.Sin(angle) * ry * jitter);
        }

        DrawColoredPolygon(points, color);
    }

    private void DrawEllipseOutline(Vector2 center, float rx, float ry, Color color, float width, int segments)
    {
        var points = new Vector2[segments + 1];
        for (var i = 0; i <= segments; i++)
        {
            var angle = i * Mathf.Tau / segments;
            points[i] = center + new Vector2(Mathf.Cos(angle) * rx, Mathf.Sin(angle) * ry);
        }

        DrawPolyline(points, color, width, antialiased: true);
    }
}
