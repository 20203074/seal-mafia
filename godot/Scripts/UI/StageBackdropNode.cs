using Game.Network;
using Game.Theme;
using Godot;

namespace Game.UI;

/// <summary>
/// 2D 셰이더 기반 라이브 무대 배경 및 페이즈별 주간·석양·심야 색감 대수술 노드.
/// - 북극 유빙 마을(ArcticOcean): 낮(청량한 빙하 하늘·에메랄드 빙해·유빙 조각·눈송이) / 투표(극지 노을 앰버) / 밤(심야 남색 + 오로라 커튼 + 별빛 + 스포트라이트 비네팅)
/// - 탈출! 아쿠아리움(AquariumTank): 낮(햇빛 광선 God rays + 밝은 터쿼이즈 수조 + 다층 기포) / 투표(코랄 석양 수조) / 밤(심해 야간 수조 + 발광 기포 + 달빛 광선)
/// </summary>
[GlobalClass]
public partial class StageBackdropNode : Control
{
    private const string ArcticShaderCode = """
        shader_type canvas_item;
        uniform vec4 water_top : source_color = vec4(0.42, 0.84, 0.98, 1.0);
        uniform vec4 water_bottom : source_color = vec4(0.10, 0.48, 0.72, 1.0);
        uniform vec4 aurora_color : source_color = vec4(0.24, 0.98, 0.76, 1.0);
        uniform float night_factor : hint_range(0.0, 1.0) = 0.0;
        uniform float vote_factor : hint_range(0.0, 1.0) = 0.0;

        float hash21(vec2 p) {
            return fract(sin(dot(p, vec2(127.1, 311.7))) * 43758.5453123);
        }

        float snow_layer(vec2 uv, float cols, float speedY, float driftX, float time) {
            vec2 p = uv * vec2(cols, cols * 0.56);
            p.y -= time * speedY;
            p.x += sin(uv.y * 5.0 + time * 0.9) * driftX;
            vec2 id = floor(p);
            vec2 gv = fract(p) - 0.5;
            float rnd = hash21(id);
            float active = step(0.76, rnd);
            vec2 jitter = vec2((rnd - 0.5) * 0.45, (fract(rnd * 17.3) - 0.5) * 0.45);
            float r = mix(0.05, 0.14, fract(rnd * 9.1));
            float d = length(gv - jitter);
            return smoothstep(r, r * 0.15, d) * active;
        }

        float mini_floe_layer(vec2 uv, float time) {
            // 화면 외곽 바다 위를 천천히 떠다니는 작은 유빙 조각들 (중앙 메인 테이블 영역은 비워둠)
            float centerDist = length((uv - vec2(0.5, 0.5)) * vec2(1.15, 1.0));
            float outerMask = smoothstep(0.32, 0.48, centerDist);
            vec2 p = uv * vec2(7.0, 4.2);
            p.x -= time * 0.045;
            vec2 id = floor(p);
            vec2 gv = fract(p) - 0.5;
            float rnd = hash21(id + vec2(3.7, 9.2));
            float active = step(0.72, rnd);
            vec2 offset = vec2((rnd - 0.5) * 0.34, (fract(rnd * 11.1) - 0.5) * 0.32);
            vec2 q = gv - offset;
            float angle = atan(q.y, q.x);
            float poly = 0.16 + 0.04 * sin(angle * 5.0 + rnd * 12.0);
            float d = length(q * vec2(1.0, 1.45));
            float shape = smoothstep(poly, poly - 0.025, d);
            return shape * active * outerMask;
        }

        void fragment() {
            vec2 uv = UV;
            float t = TIME;

            // 1. 주간/석양/심야 빙해 수직 그라데이션
            vec3 col = mix(water_top.rgb, water_bottom.rgb, smoothstep(0.0, 0.96, uv.y));

            // 2. 선명한 북극해 물결 굴절 밴드
            float w1 = sin(uv.x * 13.0 + t * 1.15 + sin(uv.y * 9.0 - t * 0.55) * 1.3);
            float w2 = sin(uv.x * 23.0 - t * 0.85 + uv.y * 14.0);
            float crest = smoothstep(0.35, 0.92, (w1 + w2) * 0.5);
            vec3 waveTint = mix(vec3(0.68, 0.94, 1.0), vec3(1.0, 0.78, 0.54), vote_factor);
            waveTint = mix(waveTint, vec3(0.24, 0.56, 0.78), night_factor);
            col += waveTint * crest * mix(0.28, 0.16, night_factor);

            // 3. 수면 반짝임 잔물결(낮·투표 강조)
            float shimmer = smoothstep(0.72, 0.98, sin(uv.x * 38.0 + t * 2.1) * cos(uv.y * 26.0 - t * 1.4));
            col += waveTint * shimmer * (1.0 - night_factor * 0.65) * 0.22;

            // 4. 외곽을 떠다니는 작은 유빙 조각
            float floes = mini_floe_layer(uv, t);
            vec3 floeCol = mix(vec3(0.88, 0.97, 1.0), vec3(0.98, 0.82, 0.72), vote_factor * 0.65);
            floeCol = mix(floeCol, vec3(0.45, 0.68, 0.86), night_factor * 0.7);
            col = mix(col, floeCol, floes * 0.62);

            // 5. 밤에만 살아나는 생생한 북극 오로라 커튼 + 별빛
            if (night_factor > 0.01) {
                float band1 = sin(uv.x * 4.6 + t * 0.48) * 0.08 + cos(uv.x * 8.4 - t * 0.34) * 0.04;
                float d1 = abs(uv.y - (0.16 + band1));
                float curtain1 = exp(-d1 * 10.5) * (0.60 + 0.40 * sin(uv.x * 18.0 - t * 1.1));

                float band2 = cos(uv.x * 5.8 - t * 0.36) * 0.07 + sin(uv.x * 11.0 + t * 0.5) * 0.03;
                float d2 = abs(uv.y - (0.26 + band2));
                float curtain2 = exp(-d2 * 13.0) * (0.55 + 0.45 * cos(uv.x * 14.0 + t * 0.8));

                vec3 violetAurora = vec3(0.56, 0.36, 0.98);
                col += aurora_color.rgb * curtain1 * night_factor * 0.68;
                col += violetAurora * curtain2 * night_factor * 0.44;

                // 심야 반짝이는 별빛
                vec2 sGrid = floor(uv * vec2(48.0, 26.0));
                float sh = hash21(sGrid + vec2(17.0, 4.0));
                vec2 sCell = fract(uv * vec2(48.0, 26.0)) - 0.5;
                float star = smoothstep(0.16, 0.02, length(sCell)) * step(0.90, sh);
                float twinkle = 0.45 + 0.55 * sin(t * 2.8 + sh * 45.0);
                col += vec3(0.88, 0.96, 1.0) * star * twinkle * night_factor * 0.82;
            }

            // 6. 흩날리는 눈송이 파티클 (낮에는 상쾌하게, 밤에는 달빛에 은은하게)
            float snow1 = snow_layer(uv, 18.0, 0.32, 0.18, t);
            float snow2 = snow_layer(uv + vec2(0.41, 0.23), 28.0, 0.52, 0.24, t);
            float snowMask = clamp(snow1 + snow2 * 0.7, 0.0, 1.0);
            col += vec3(0.95, 0.99, 1.0) * snowMask * mix(0.48, 0.32, night_factor);

            COLOR = vec4(col, 1.0);
        }
        """;

    private const string AquariumShaderCode = """
        shader_type canvas_item;
        uniform vec4 water_top : source_color = vec4(0.34, 0.92, 0.94, 1.0);
        uniform vec4 water_bottom : source_color = vec4(0.08, 0.50, 0.66, 1.0);
        uniform vec4 caustic_color : source_color = vec4(0.84, 1.00, 1.00, 1.0);
        uniform float night_factor : hint_range(0.0, 1.0) = 0.0;
        uniform float vote_factor : hint_range(0.0, 1.0) = 0.0;

        float hash21(vec2 p) {
            return fract(sin(dot(p, vec2(127.1, 311.7))) * 43758.5453123);
        }

        float bubble_layer(vec2 uv, float cols, float speed, float time) {
            vec2 scaled = uv * vec2(cols, cols * 0.58);
            scaled.y += time * speed;
            vec2 cell_id = floor(scaled);
            vec2 cell_uv = fract(scaled) - 0.5;
            float rnd = hash21(cell_id);
            float active = step(0.68, rnd);
            vec2 offset = vec2(sin(time * 1.6 + rnd * 22.0) * 0.17, (rnd - 0.5) * 0.22);
            float radius = mix(0.08, 0.23, fract(rnd * 13.7));
            float d = length(cell_uv - offset);
            float ring = smoothstep(radius, radius - 0.04, d) * smoothstep(radius - 0.09, radius - 0.03, d);
            float spec = smoothstep(radius * 0.38, 0.0, length(cell_uv - offset - vec2(-radius * 0.32, -radius * 0.32)));
            float fill = smoothstep(radius, 0.0, d) * 0.20;
            return (ring * 0.72 + spec * 0.65 + fill) * active;
        }

        void fragment() {
            vec2 uv = UV;
            float t = TIME;

            // 1. 아쿠아리움 수조 물빛 그라데이션 (상단 수면이 밝고 하단이 깊은 수심)
            vec3 col = mix(water_top.rgb, water_bottom.rgb, smoothstep(0.0, 1.0, uv.y));

            // 2. 수면 상단 유리창을 비스듬히 뚫고 쏟아지는 햇빛 광선 (God Rays)
            float rayCoord = uv.x * 7.2 + uv.y * 2.6;
            float ray1 = pow(max(0.0, sin(rayCoord + t * 0.42)), 3.2);
            float ray2 = pow(max(0.0, sin(rayCoord * 1.7 - t * 0.30 + 1.5)), 4.2);
            float ray3 = pow(max(0.0, sin(rayCoord * 0.85 + t * 0.22 + 2.8)), 3.5);
            float rayFade = (1.0 - smoothstep(0.02, 0.94, uv.y));
            vec3 rayTint = mix(caustic_color.rgb, vec3(1.0, 0.84, 0.56), vote_factor);
            rayTint = mix(rayTint, vec3(0.45, 0.76, 1.0), night_factor);
            float rayPower = mix(0.42, 0.18, night_factor);
            col += rayTint * (ray1 * 0.55 + ray2 * 0.38 + ray3 * 0.32) * rayFade * rayPower;

            // 3. 수중 물결 굴절(Caustics) 패턴
            float c1 = sin(uv.x * 18.0 + t * 1.45 + cos(uv.y * 12.0 - t * 0.9));
            float c2 = cos(uv.x * 26.0 - t * 1.1 + uv.y * 15.0);
            float caustics = smoothstep(0.42, 0.96, (c1 + c2) * 0.5);
            col += rayTint * caustics * mix(0.18, 0.08, night_factor);

            // 4. 하단 모서리 은은한 산호/수초 실루엣 포인트
            float kelpWave = sin(uv.x * 16.0 + t * 1.3) * 0.025;
            float coralHeight = 0.085 + 0.055 * sin(uv.x * 9.0 + 0.6) + kelpWave;
            float coralEdge = smoothstep(1.0 - coralHeight, 1.0 - coralHeight + 0.025, uv.y) * smoothstep(0.24, 0.48, abs(uv.x - 0.5));
            vec3 coralCol = mix(vec3(0.98, 0.46, 0.38), vec3(0.16, 0.30, 0.48), night_factor * 0.75);
            col = mix(col, coralCol, coralEdge * 0.34);

            // 5. 상승하는 다층 기포 파티클 (밤에는 은은한 청록 발광 기포)
            float b1 = bubble_layer(uv, 11.0, 0.44, t);
            float b2 = bubble_layer(uv + vec2(0.37, 0.11), 17.0, 0.68, t);
            float b3 = bubble_layer(uv + vec2(0.71, 0.29), 24.0, 0.90, t);
            float bubbles = clamp(b1 + b2 * 0.78 + b3 * 0.52, 0.0, 1.0);
            vec3 bubbleTint = mix(vec3(0.92, 0.99, 1.0), vec3(0.45, 0.95, 1.0), night_factor);
            col += bubbleTint * bubbles * mix(0.62, 0.52, night_factor);

            COLOR = vec4(col, 1.0);
        }
        """;

    private const string VignetteOverlayShaderCode = """
        shader_type canvas_item;
        uniform vec4 mood_tint : source_color = vec4(0.0, 0.0, 0.0, 0.0);
        uniform float vignette_strength : hint_range(0.0, 1.0) = 0.08;

        void fragment() {
            vec2 centered = UV - vec2(0.5);
            // 중앙 원형 테이블에 시선을 모으는 타원형 스포트라이트 비네팅
            float dist = length(centered * vec2(1.08, 1.0));
            float vig = smoothstep(0.30, 0.86, dist) * vignette_strength;
            vec3 edgeDark = mix(vec3(0.02, 0.05, 0.14), mood_tint.rgb * 0.45, clamp(mood_tint.a * 2.0, 0.0, 0.5));
            vec3 finalRgb = mix(mood_tint.rgb, edgeDark, vig * 0.75);
            float finalAlpha = clamp(mood_tint.a + vig * 0.78, 0.0, 0.84);
            COLOR = vec4(finalRgb, finalAlpha);
        }
        """;

    private readonly record struct BackdropVisualState(
        Color WaterTop,
        Color WaterBottom,
        float NightFactor,
        float VoteFactor,
        Color MoodTint,
        float VignetteStrength);

    private ColorRect _shaderRect = null!;
    private ColorRect? _shaderWarmupRect;
    private int _shaderWarmupFramesRemaining;
    private TextureRect _customBgTextureRect = null!;
    private ColorRect _moodOverlayRect = null!;

    private ShaderMaterial _arcticMaterial = null!;
    private ShaderMaterial _aquariumMaterial = null!;
    private ShaderMaterial _moodMaterial = null!;

    private StageBackdropStyle _currentStyle = StageBackdropStyle.ArcticOcean;
    private GamePhase _currentPhase = GamePhase.Lobby;
    private BackdropVisualState _currentState;
    private Tween? _moodTween;
    private bool _built;

    public override void _Ready()
    {
        EnsureBuilt();
    }

    public override void _Process(double delta)
    {
        if (_shaderWarmupRect is null)
        {
            return;
        }

        _shaderWarmupFramesRemaining--;
        if (_shaderWarmupFramesRemaining <= 0)
        {
            _shaderWarmupRect.QueueFree();
            _shaderWarmupRect = null;
        }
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

        _arcticMaterial = new ShaderMaterial { Shader = new Shader { Code = ArcticShaderCode } };
        _aquariumMaterial = new ShaderMaterial { Shader = new Shader { Code = AquariumShaderCode } };
        _moodMaterial = new ShaderMaterial { Shader = new Shader { Code = VignetteOverlayShaderCode } };

        _shaderRect = new ColorRect
        {
            Name = "WaterShaderRect",
            Color = Colors.White,
            Material = _arcticMaterial,
            MouseFilter = MouseFilterEnum.Ignore
        };
        AddChild(_shaderRect);
        _shaderRect.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);

        _customBgTextureRect = new TextureRect
        {
            Name = "CustomBackgroundTexture",
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCovered,
            TextureFilter = TextureFilterEnum.LinearWithMipmaps,
            Visible = false,
            MouseFilter = MouseFilterEnum.Ignore
        };
        AddChild(_customBgTextureRect);
        _customBgTextureRect.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);

        _moodOverlayRect = new ColorRect
        {
            Name = "PhaseMoodOverlay",
            Color = Colors.White,
            Material = _moodMaterial,
            MouseFilter = MouseFilterEnum.Ignore
        };
        AddChild(_moodOverlayRect);
        _moodOverlayRect.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);

        _currentState = ResolveTargetState(_currentStyle, _currentPhase);
        ApplyStateImmediate(_currentState);

        // D3D12 첫 테마 전환 시 셰이더 PSO 동시 컴파일로 인한 프레임 스톨 방지용 2프레임 미세 프리웜
        _shaderWarmupRect = new ColorRect
        {
            Name = "AquariumShaderWarmup",
            Color = new Color(1f, 1f, 1f, 0.004f),
            Material = _aquariumMaterial,
            Position = Vector2.Zero,
            Size = new Vector2(2f, 2f),
            MouseFilter = MouseFilterEnum.Ignore
        };
        AddChild(_shaderWarmupRect);
        _shaderWarmupFramesRemaining = 2;
    }

    public void ApplyTheme(ThemeData theme)
    {
        EnsureBuilt();
        _currentStyle = theme.BackdropStyle;

        if (theme.BackgroundTexture is not null)
        {
            _customBgTextureRect.Texture = theme.BackgroundTexture;
            _customBgTextureRect.Visible = true;
        }
        else
        {
            _customBgTextureRect.Texture = null;
            _customBgTextureRect.Visible = false;
        }

        if (_currentStyle == StageBackdropStyle.AquariumTank)
        {
            _aquariumMaterial.SetShaderParameter("caustic_color", theme.AuroraOrCausticColor);
            _shaderRect.Material = _aquariumMaterial;
        }
        else
        {
            _arcticMaterial.SetShaderParameter("aurora_color", theme.AuroraOrCausticColor);
            _shaderRect.Material = _arcticMaterial;
        }

        var target = ResolveTargetState(_currentStyle, _currentPhase);
        _moodTween?.Kill();
        ApplyStateImmediate(target);
    }

    public void TransitionPhaseMood(GamePhase phase)
    {
        EnsureBuilt();
        _currentPhase = phase;

        var target = ResolveTargetState(_currentStyle, phase);
        _moodTween?.Kill();

        if (!IsInsideTree())
        {
            ApplyStateImmediate(target);
            return;
        }

        var start = _currentState;
        _moodTween = CreateTween();
        _moodTween.SetEase(Tween.EaseType.Out).SetTrans(Tween.TransitionType.Cubic);
        _moodTween.TweenMethod(
            Callable.From<float>(w =>
            {
                var blended = new BackdropVisualState(
                    start.WaterTop.Lerp(target.WaterTop, w),
                    start.WaterBottom.Lerp(target.WaterBottom, w),
                    Mathf.Lerp(start.NightFactor, target.NightFactor, w),
                    Mathf.Lerp(start.VoteFactor, target.VoteFactor, w),
                    start.MoodTint.Lerp(target.MoodTint, w),
                    Mathf.Lerp(start.VignetteStrength, target.VignetteStrength, w));
                ApplyStateImmediate(blended);
            }),
            0.0f,
            1.0f,
            0.62f);
    }

    private void ApplyStateImmediate(BackdropVisualState state)
    {
        _currentState = state;

        var activeMat = _currentStyle == StageBackdropStyle.AquariumTank ? _aquariumMaterial : _arcticMaterial;
        activeMat.SetShaderParameter("water_top", state.WaterTop);
        activeMat.SetShaderParameter("water_bottom", state.WaterBottom);
        activeMat.SetShaderParameter("night_factor", state.NightFactor);
        activeMat.SetShaderParameter("vote_factor", state.VoteFactor);

        _moodMaterial.SetShaderParameter("mood_tint", state.MoodTint);
        _moodMaterial.SetShaderParameter("vignette_strength", state.VignetteStrength);
    }

    private static BackdropVisualState ResolveTargetState(StageBackdropStyle style, GamePhase phase)
    {
        if (style == StageBackdropStyle.AquariumTank)
        {
            return phase switch
            {
                // 심야 수조: 깊은 사파이어 수심 + 달빛 광선 + 발광 기포 + 강한 스포트라이트 비네팅
                GamePhase.Night => new BackdropVisualState(
                    WaterTop: new Color(0.02f, 0.11f, 0.25f, 1f),
                    WaterBottom: new Color(0.02f, 0.06f, 0.16f, 1f),
                    NightFactor: 1.0f,
                    VoteFactor: 0.0f,
                    MoodTint: new Color(0.01f, 0.04f, 0.14f, 0.24f),
                    VignetteStrength: 0.68f),

                // 투표: 석양 코랄·앰버 수조로 긴장감 강조
                GamePhase.DayVote => new BackdropVisualState(
                    WaterTop: new Color(0.92f, 0.52f, 0.32f, 1f),
                    WaterBottom: new Color(0.24f, 0.28f, 0.44f, 1f),
                    NightFactor: 0.10f,
                    VoteFactor: 1.0f,
                    MoodTint: new Color(0.60f, 0.18f, 0.06f, 0.10f),
                    VignetteStrength: 0.34f),

                // 결과: 황혼 리프 톤
                GamePhase.Result => new BackdropVisualState(
                    WaterTop: new Color(0.14f, 0.48f, 0.60f, 1f),
                    WaterBottom: new Color(0.05f, 0.24f, 0.38f, 1f),
                    NightFactor: 0.36f,
                    VoteFactor: 0.0f,
                    MoodTint: new Color(0.03f, 0.08f, 0.16f, 0.14f),
                    VignetteStrength: 0.32f),

                // 낮 토론·로비·역할 배정: 햇살 쏟아지는 밝은 터쿼이즈 수조
                _ => new BackdropVisualState(
                    WaterTop: new Color(0.34f, 0.92f, 0.94f, 1f),
                    WaterBottom: new Color(0.08f, 0.50f, 0.66f, 1f),
                    NightFactor: 0.0f,
                    VoteFactor: 0.0f,
                    MoodTint: new Color(0.0f, 0.0f, 0.0f, 0.0f),
                    VignetteStrength: 0.05f)
            };
        }

        // 북극 유빙 마을 (ArcticOcean)
        return phase switch
        {
            // 심야: 깊은 북극 밤바다 + 선명한 오로라 커튼 + 별빛 + 중앙 스포트라이트
            GamePhase.Night => new BackdropVisualState(
                WaterTop: new Color(0.02f, 0.05f, 0.15f, 1f),
                WaterBottom: new Color(0.04f, 0.13f, 0.28f, 1f),
                NightFactor: 1.0f,
                VoteFactor: 0.0f,
                MoodTint: new Color(0.01f, 0.03f, 0.13f, 0.22f),
                VignetteStrength: 0.70f),

            // 투표: 극지 노을(앰버·코랄) 긴장감 톤
            GamePhase.DayVote => new BackdropVisualState(
                WaterTop: new Color(0.92f, 0.50f, 0.28f, 1f),
                WaterBottom: new Color(0.34f, 0.19f, 0.36f, 1f),
                NightFactor: 0.12f,
                VoteFactor: 1.0f,
                MoodTint: new Color(0.62f, 0.18f, 0.06f, 0.10f),
                VignetteStrength: 0.36f),

            // 결과: 은은한 북극 황혼 + 오로라
            GamePhase.Result => new BackdropVisualState(
                WaterTop: new Color(0.11f, 0.30f, 0.50f, 1f),
                WaterBottom: new Color(0.06f, 0.19f, 0.36f, 1f),
                NightFactor: 0.48f,
                VoteFactor: 0.0f,
                MoodTint: new Color(0.03f, 0.07f, 0.15f, 0.14f),
                VignetteStrength: 0.34f),

            // 낮 토론·로비·역할 배정: 맑은 빙하 하늘 + 밝은 에메랄드-세룰리안 북극해
            _ => new BackdropVisualState(
                WaterTop: new Color(0.42f, 0.84f, 0.98f, 1f),
                WaterBottom: new Color(0.10f, 0.48f, 0.72f, 1f),
                NightFactor: 0.0f,
                VoteFactor: 0.0f,
                MoodTint: new Color(0.0f, 0.0f, 0.0f, 0.0f),
                VignetteStrength: 0.06f)
        };
    }
}
