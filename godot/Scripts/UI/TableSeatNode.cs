using System;
using Game.Domain;
using Game.Network;
using Game.Theme;
using Godot;

namespace Game.UI;

/// <summary>
/// 원형 테이블 둘레에 배치되는 개별 플레이어 좌석 노드.
/// - 우측 좌석 물범 스프라이트 좌우 반전(FlipH)으로 전원 테이블 중앙을 마주 보는 구도 유지 (UI·텍스트는 절대 반전 금지)
/// - 물범 스킨 아바타(숨쉬기 Tween + Mipmap 필터링), 닉네임 명찰, 생존/탈락(얼음 유령화+X 마크), 실시간 득표 배지
/// - 로컬 플레이어 전용 발광 받침 링 + '★ 나' 배지 강조
/// - Result 페이즈: 물범 아바타를 가리지 않고 축소·측면 이동시켜 공개 카드와 공존, 탈락자 카드도 Alpha=1.0 선명 유지 + '탈락' 스탬프 + 상단 진영 원형 메달
/// </summary>
[GlobalClass]
public partial class TableSeatNode : Control
{
    public const float SeatWidth = 152f;
    public const float SeatHeight = 152f;

    private static readonly Vector2 DefaultAvatarPos = new(26f, 10f);
    private const float RevealCardWidth = 88f;
    private const float RevealCardHeight = 120f;

    public long PeerId { get; private set; }
    public bool IsAliveState { get; private set; } = true;
    public bool IsSpeakingVisualActive { get; private set; }
    public VoiceChannelKind ActiveSpeakingChannel { get; private set; } = VoiceChannelKind.Muted;

    public event Action<long>? OnSeatClicked;

    private Panel _localPedestalRing = null!;
    private Panel _speakingRing = null!;
    private Panel _glowRing = null!;
    private Control _avatarPivot = null!;
    private TextureRect _avatarRect = null!;
    private Panel _deadOverlay = null!;
    private PanelContainer _localMeBadge = null!;
    private PanelContainer _speakingMicBadge = null!;
    private Label _speakingMicLabel = null!;
    private PanelContainer _nameplatePanel = null!;
    private Label _nameLabel = null!;
    private PanelContainer _voteBadgePanel = null!;
    private Label _voteBadgeLabel = null!;
    private Control _revealCardPanel = null!;
    private Panel _revealFallbackBg = null!;
    private TextureRect _revealFrameTextureRect = null!;
    private CardFactionMedallionNode _revealMedallion = null!;
    private TextureRect _revealIconRect = null!;
    private Label _revealTitleLabel = null!;
    private Label _revealSubLabel = null!;
    private PanelContainer _revealDeadStamp = null!;
    private Button _hitButton = null!;

    private StyleBoxFlat _localPedestalStyle = null!;
    private StyleBoxFlat _speakingRingStyle = null!;
    private StyleBoxFlat _speakingBadgeStyle = null!;
    private StyleBoxFlat _glowRingStyle = null!;
    private StyleBoxFlat _nameplateStyle = null!;
    private StyleBoxFlat _revealFallbackStyle = null!;

    private Tween? _idleTween;
    private Tween? _localPulseTween;
    private Tween? _speakingPulseTween;
    private Tween? _glowTween;
    private Tween? _revealTween;

    private bool _built;
    private bool _isLocal;
    private bool _faceLeft;
    private bool _isRevealLayoutActive;
    private int _seatIndex;
    private int _currentVoteCount;
    private Color _accentColor = new(0.42f, 0.88f, 1.0f, 1.0f);
    private Color _dangerColor = new(0.95f, 0.36f, 0.42f, 1.0f);

    public Vector2 SeatAvatarCenterInParent => Position + new Vector2(SeatWidth * 0.5f, 60f);

    public Vector2 SeatCenterInParent => Position + new Vector2(SeatWidth * 0.5f, SeatHeight * 0.5f);

    /// <summary>
    /// 현재 좌석(아바타 + 명찰 + Result 카드가 열려 있으면 카드 영역 포함)이 부모 스테이지에서 차지하는 바운딩 박스.
    /// </summary>
    public Rect2 GetOccupiedBoundsInParent()
    {
        var rect = new Rect2(Position, new Vector2(SeatWidth, SeatHeight));
        if (_built && _revealCardPanel.Visible)
        {
            var cardRect = new Rect2(Position + _revealCardPanel.Position, _revealCardPanel.Size);
            rect = rect.Merge(cardRect);
        }

        return rect;
    }

    public override void _Ready()
    {
        EnsureBuilt();
        StartBreathingAnimation();
    }

    public override void _ExitTree()
    {
        _idleTween?.Kill();
        _localPulseTween?.Kill();
        _speakingPulseTween?.Kill();
        _glowTween?.Kill();
        _revealTween?.Kill();
    }

    private void EnsureBuilt()
    {
        if (_built)
        {
            return;
        }

        _built = true;
        CustomMinimumSize = new Vector2(SeatWidth, SeatHeight);
        Size = new Vector2(SeatWidth, SeatHeight);
        PivotOffset = Size * 0.5f;

        // 0. 로컬 플레이어('나') 전용 황금 발광 받침 링
        _localPedestalStyle = new StyleBoxFlat
        {
            BgColor = new Color(1.0f, 0.86f, 0.28f, 0.24f),
            BorderColor = new Color(1.0f, 0.88f, 0.34f, 0.96f),
            ShadowColor = new Color(1.0f, 0.84f, 0.22f, 0.55f),
            ShadowSize = 14
        };
        _localPedestalStyle.SetBorderWidthAll(3);
        _localPedestalStyle.SetCornerRadiusAll(58);

        _localPedestalRing = new Panel
        {
            Name = "LocalMePedestalRing",
            Position = new Vector2(18, 4),
            Size = new Vector2(116, 112),
            Visible = false,
            MouseFilter = MouseFilterEnum.Ignore
        };
        _localPedestalRing.AddThemeStyleboxOverride("panel", _localPedestalStyle);
        AddChild(_localPedestalRing);

        // 0-B. 음성 발화 채널별 펄스 링 (아바타 뒤쪽 ZIndex=0 헤일로 배치로 물범 얼굴 색감 보존)
        _speakingRingStyle = new StyleBoxFlat
        {
            BgColor = new Color(0.18f, 0.96f, 0.78f, 0.24f),
            BorderColor = new Color(0.18f, 0.96f, 0.78f, 1.0f),
            ShadowColor = new Color(0.18f, 0.96f, 0.78f, 0.78f),
            ShadowSize = 16
        };
        _speakingRingStyle.SetBorderWidthAll(5);
        _speakingRingStyle.SetCornerRadiusAll(62);

        _speakingRing = new Panel
        {
            Name = "SpeakingPulseRing",
            Position = new Vector2(14, 0),
            Size = new Vector2(124, 118),
            PivotOffset = new Vector2(62, 59),
            Visible = false,
            MouseFilter = MouseFilterEnum.Ignore
        };
        _speakingRing.AddThemeStyleboxOverride("panel", _speakingRingStyle);
        AddChild(_speakingRing);

        // 1. 대상 선택 발광 링
        _glowRingStyle = new StyleBoxFlat
        {
            BgColor = new Color(0.42f, 0.88f, 1.0f, 0.24f),
            BorderColor = new Color(1.0f, 0.84f, 0.30f, 0.98f),
            ShadowColor = new Color(1.0f, 0.84f, 0.30f, 0.52f),
            ShadowSize = 12
        };
        _glowRingStyle.SetBorderWidthAll(4);
        _glowRingStyle.SetCornerRadiusAll(56);

        _glowRing = new Panel
        {
            Name = "SelectionGlowRing",
            Position = new Vector2(22, 6),
            Size = new Vector2(108, 108),
            Visible = false,
            MouseFilter = MouseFilterEnum.Ignore
        };
        _glowRing.AddThemeStyleboxOverride("panel", _glowRingStyle);
        AddChild(_glowRing);

        // 2. 물범 아바타 + 숨쉬기 피벗 (탈락 시 아바타에만 얼음 유령 오버레이를 붙이고 공개 카드는 완전 불투명 독립 유지)
        _avatarPivot = new Control
        {
            Name = "AvatarPivot",
            Position = DefaultAvatarPos,
            Size = new Vector2(100, 100),
            PivotOffset = new Vector2(50, 86),
            MouseFilter = MouseFilterEnum.Ignore
        };
        AddChild(_avatarPivot);

        _avatarRect = new TextureRect
        {
            Name = "SealAvatarRect",
            Position = Vector2.Zero,
            Size = new Vector2(100, 100),
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
            TextureFilter = TextureFilterEnum.LinearWithMipmaps,
            MouseFilter = MouseFilterEnum.Ignore
        };
        _avatarPivot.AddChild(_avatarRect);

        // 3. 탈락 얼음 유령 + X 오버레이 (AvatarPivot 자식으로 배치해 Result 축소 이동 시 물범과 함께 깔끔히 따라감)
        var deadStyle = new StyleBoxFlat
        {
            BgColor = new Color(0.55f, 0.78f, 0.95f, 0.26f),
            BorderColor = new Color(0.85f, 0.94f, 1.0f, 0.65f)
        };
        deadStyle.SetBorderWidthAll(2);
        deadStyle.SetCornerRadiusAll(50);

        _deadOverlay = new Panel
        {
            Name = "DeadOverlay",
            Position = Vector2.Zero,
            Size = new Vector2(100, 100),
            Visible = false,
            MouseFilter = MouseFilterEnum.Ignore
        };
        _deadOverlay.AddThemeStyleboxOverride("panel", deadStyle);
        _avatarPivot.AddChild(_deadOverlay);

        var deadMark = new Label
        {
            Text = "✕",
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Size = new Vector2(100, 100),
            MouseFilter = MouseFilterEnum.Ignore
        };
        deadMark.AddThemeFontSizeOverride("font_size", 46);
        deadMark.AddThemeColorOverride("font_color", new Color(0.96f, 0.30f, 0.36f, 0.92f));
        _deadOverlay.AddChild(deadMark);

        // 3-B. 로컬 플레이어 '★ 나' 강조 배지 (좌상단)
        var meBadgeStyle = new StyleBoxFlat
        {
            BgColor = new Color(1.0f, 0.84f, 0.24f, 0.98f),
            BorderColor = Colors.White,
            ShadowColor = new Color(0f, 0f, 0f, 0.45f),
            ShadowSize = 4
        };
        meBadgeStyle.SetBorderWidthAll(2);
        meBadgeStyle.SetCornerRadiusAll(12);
        meBadgeStyle.SetContentMarginAll(3f);

        _localMeBadge = new PanelContainer
        {
            Name = "LocalMeBadge",
            Position = new Vector2(4, 2),
            CustomMinimumSize = new Vector2(48, 26),
            Visible = false,
            ZIndex = 19,
            MouseFilter = MouseFilterEnum.Ignore
        };
        _localMeBadge.AddThemeStyleboxOverride("panel", meBadgeStyle);
        AddChild(_localMeBadge);

        var meBadgeLabel = new Label
        {
            Text = "★ 나",
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            MouseFilter = MouseFilterEnum.Ignore
        };
        meBadgeLabel.AddThemeFontSizeOverride("font_size", 13);
        meBadgeLabel.AddThemeColorOverride("font_color", new Color(0.14f, 0.09f, 0.02f, 1.0f));
        meBadgeLabel.AddThemeConstantOverride("outline_size", 0);
        meBadgeLabel.AddThemeConstantOverride("shadow_offset_y", 0);
        ThemeApplier.ApplyDisplayFontIfAvailable(meBadgeLabel);
        _localMeBadge.AddChild(meBadgeLabel);

        // 3-C. 발화 중 미니 마이크 아이콘 배지 (우하단 — 좌상단 '★ 나' 및 우상단 투표 배지와 비충돌)
        _speakingBadgeStyle = new StyleBoxFlat
        {
            BgColor = new Color(0.10f, 0.76f, 0.62f, 0.98f),
            BorderColor = Colors.White,
            ShadowColor = new Color(0f, 0f, 0f, 0.50f),
            ShadowSize = 5
        };
        _speakingBadgeStyle.SetBorderWidthAll(2);
        _speakingBadgeStyle.SetCornerRadiusAll(12);
        _speakingBadgeStyle.SetContentMarginAll(2f);

        _speakingMicBadge = new PanelContainer
        {
            Name = "SpeakingMicBadge",
            Position = new Vector2(106, 80),
            CustomMinimumSize = new Vector2(32, 26),
            Visible = false,
            ZIndex = 20,
            MouseFilter = MouseFilterEnum.Ignore
        };
        _speakingMicBadge.AddThemeStyleboxOverride("panel", _speakingBadgeStyle);
        AddChild(_speakingMicBadge);

        _speakingMicLabel = new Label
        {
            Text = "🎙",
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            MouseFilter = MouseFilterEnum.Ignore
        };
        _speakingMicLabel.AddThemeFontSizeOverride("font_size", 13);
        _speakingMicLabel.AddThemeColorOverride("font_color", Colors.White);
        _speakingMicLabel.AddThemeConstantOverride("outline_size", 0);
        _speakingMicBadge.AddChild(_speakingMicLabel);

        // 4. 닉네임 명찰 (항상 카드 아래에서 선명하게 유지)
        _nameplateStyle = new StyleBoxFlat
        {
            BgColor = new Color(0.05f, 0.13f, 0.24f, 0.95f),
            BorderColor = new Color(0.45f, 0.84f, 0.98f, 0.86f),
            ShadowColor = new Color(0f, 0f, 0f, 0.55f),
            ShadowSize = 5,
            ShadowOffset = new Vector2(0f, 2f)
        };
        _nameplateStyle.SetBorderWidthAll(2);
        _nameplateStyle.SetCornerRadiusAll(10);
        _nameplateStyle.SetContentMarginAll(4f);

        _nameplatePanel = new PanelContainer
        {
            Name = "NameplatePanel",
            Position = new Vector2(6, 112),
            Size = new Vector2(140, 34),
            ZIndex = 18,
            MouseFilter = MouseFilterEnum.Ignore
        };
        _nameplatePanel.AddThemeStyleboxOverride("panel", _nameplateStyle);
        AddChild(_nameplatePanel);

        _nameLabel = new Label
        {
            Name = "NameLabel",
            Text = "Player",
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            ClipText = true,
            MouseFilter = MouseFilterEnum.Ignore
        };
        _nameLabel.AddThemeFontSizeOverride("font_size", 15);
        _nameplatePanel.AddChild(_nameLabel);

        // 5. 실시간/최종 투표 득표 배지 (우상단 — Result 진입 시 즉시 숨김)
        var voteStyle = new StyleBoxFlat
        {
            BgColor = new Color(0.94f, 0.28f, 0.24f, 0.98f),
            BorderColor = new Color(1.0f, 0.92f, 0.72f, 1.0f),
            ShadowColor = new Color(0f, 0f, 0f, 0.45f),
            ShadowSize = 4
        };
        voteStyle.SetBorderWidthAll(2);
        voteStyle.SetCornerRadiusAll(13);
        voteStyle.SetContentMarginAll(4f);

        _voteBadgePanel = new PanelContainer
        {
            Name = "VoteBadge",
            Position = new Vector2(100, 2),
            CustomMinimumSize = new Vector2(48, 30),
            PivotOffset = new Vector2(24, 15),
            Visible = false,
            ZIndex = 14,
            MouseFilter = MouseFilterEnum.Ignore
        };
        _voteBadgePanel.AddThemeStyleboxOverride("panel", voteStyle);
        AddChild(_voteBadgePanel);

        _voteBadgeLabel = new Label
        {
            Text = "1표",
            HorizontalAlignment = HorizontalAlignment.Center,
            MouseFilter = MouseFilterEnum.Ignore
        };
        _voteBadgeLabel.AddThemeFontSizeOverride("font_size", 15);
        _voteBadgeLabel.AddThemeColorOverride("font_color", Colors.White);
        ThemeApplier.ApplyDisplayFontIfAvailable(_voteBadgeLabel);
        _voteBadgePanel.AddChild(_voteBadgeLabel);

        // 6. Result 실제 직업(TrueRole) 세로 3:4 보드게임 플립 카드
        //    - 항상 Alpha=1.0(완전 불투명 선명) 유지, 물범 아바타 옆(안쪽)에 나란히 세워 공존 구도 연출
        //    - 상단 HUD 및 하단 토스트 바와 안전 여백을 확보하도록 y=-10..+110(높이 120)에 배치
        _revealFallbackStyle = new StyleBoxFlat
        {
            BgColor = new Color(0.08f, 0.14f, 0.26f, 0.98f),
            BorderColor = new Color(1.0f, 0.84f, 0.32f, 1.0f),
            ShadowColor = new Color(0f, 0f, 0f, 0.65f),
            ShadowSize = 9
        };
        _revealFallbackStyle.SetBorderWidthAll(3);
        _revealFallbackStyle.SetCornerRadiusAll(12);

        _revealCardPanel = new Control
        {
            Name = "RevealFlipCard",
            Position = new Vector2(72f, -10f),
            Size = new Vector2(RevealCardWidth, RevealCardHeight),
            PivotOffset = new Vector2(RevealCardWidth * 0.5f, RevealCardHeight * 0.5f),
            Visible = false,
            Modulate = Colors.White,
            ZIndex = 16,
            MouseFilter = MouseFilterEnum.Ignore
        };
        AddChild(_revealCardPanel);

        _revealFallbackBg = new Panel
        {
            Name = "RevealFallbackBg",
            MouseFilter = MouseFilterEnum.Ignore
        };
        _revealCardPanel.AddChild(_revealFallbackBg);
        _revealFallbackBg.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        _revealFallbackBg.AddThemeStyleboxOverride("panel", _revealFallbackStyle);

        _revealFrameTextureRect = new TextureRect
        {
            Name = "RevealCardFramePng",
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
            TextureFilter = TextureFilterEnum.LinearWithMipmaps,
            Visible = false,
            MouseFilter = MouseFilterEnum.Ignore
        };
        _revealCardPanel.AddChild(_revealFrameTextureRect);
        _revealFrameTextureRect.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);

        // 상단 중앙 원형 메달 진영 엠블럼 슬롯
        _revealMedallion = new CardFactionMedallionNode
        {
            Name = "RevealTopMedallion",
            AnchorLeft = 0.435f,
            AnchorRight = 0.565f,
            AnchorTop = 0.048f,
            AnchorBottom = 0.132f,
            MouseFilter = MouseFilterEnum.Ignore
        };
        _revealCardPanel.AddChild(_revealMedallion);

        // 상단 아치 창 슬롯 (역할 배지 아이콘 정중앙 배치)
        var archSlot = new Control
        {
            Name = "RevealArchSlot",
            AnchorLeft = 0.19f,
            AnchorRight = 0.81f,
            AnchorTop = 0.175f,
            AnchorBottom = 0.505f,
            MouseFilter = MouseFilterEnum.Ignore
        };
        _revealCardPanel.AddChild(archSlot);

        _revealIconRect = new TextureRect
        {
            Name = "RevealRoleBadgeIcon",
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
            TextureFilter = TextureFilterEnum.LinearWithMipmaps,
            MouseFilter = MouseFilterEnum.Ignore
        };
        archSlot.AddChild(_revealIconRect);
        _revealIconRect.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);

        // 하단 크림색 텍스트 박스 슬롯 (직업명·생존/반전 문구)
        var creamSlot = new VBoxContainer
        {
            Name = "RevealCreamBoxSlot",
            AnchorLeft = 0.145f,
            AnchorRight = 0.855f,
            AnchorTop = 0.650f,
            AnchorBottom = 0.885f,
            Alignment = BoxContainer.AlignmentMode.Center,
            MouseFilter = MouseFilterEnum.Ignore
        };
        creamSlot.AddThemeConstantOverride("separation", 0);
        _revealCardPanel.AddChild(creamSlot);

        _revealTitleLabel = new Label
        {
            Text = string.Empty,
            HorizontalAlignment = HorizontalAlignment.Center,
            ClipText = true,
            MouseFilter = MouseFilterEnum.Ignore
        };
        _revealTitleLabel.AddThemeFontSizeOverride("font_size", 11);
        ThemeApplier.ApplyDisplayFontIfAvailable(_revealTitleLabel);
        creamSlot.AddChild(_revealTitleLabel);

        _revealSubLabel = new Label
        {
            Text = string.Empty,
            HorizontalAlignment = HorizontalAlignment.Center,
            ClipText = true,
            MouseFilter = MouseFilterEnum.Ignore
        };
        _revealSubLabel.AddThemeFontSizeOverride("font_size", 9);
        creamSlot.AddChild(_revealSubLabel);

        // 탈락자 공개 카드 우상단 '탈락' 스탬프 (카드는 Alpha=1.0 선명 유지하면서 탈락 여부 명확 구분)
        var deadStampStyle = new StyleBoxFlat
        {
            BgColor = new Color(0.86f, 0.16f, 0.22f, 0.98f),
            BorderColor = Colors.White,
            ShadowColor = new Color(0f, 0f, 0f, 0.45f),
            ShadowSize = 3
        };
        deadStampStyle.SetBorderWidthAll(2);
        deadStampStyle.SetCornerRadiusAll(8);
        deadStampStyle.SetContentMarginAll(2f);

        _revealDeadStamp = new PanelContainer
        {
            Name = "RevealDeadStamp",
            Position = new Vector2(RevealCardWidth - 34f, -6f),
            CustomMinimumSize = new Vector2(36, 20),
            Visible = false,
            ZIndex = 4,
            MouseFilter = MouseFilterEnum.Ignore
        };
        _revealDeadStamp.AddThemeStyleboxOverride("panel", deadStampStyle);
        _revealCardPanel.AddChild(_revealDeadStamp);

        var deadStampLbl = new Label
        {
            Text = "탈락",
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            MouseFilter = MouseFilterEnum.Ignore
        };
        deadStampLbl.AddThemeFontSizeOverride("font_size", 10);
        deadStampLbl.AddThemeColorOverride("font_color", Colors.White);
        deadStampLbl.AddThemeConstantOverride("outline_size", 0);
        ThemeApplier.ApplyDisplayFontIfAvailable(deadStampLbl);
        _revealDeadStamp.AddChild(deadStampLbl);

        // 7. 좌석 직접 클릭용 투명 히트 버튼
        var emptyBox = new StyleBoxEmpty();
        var hoverBox = new StyleBoxFlat
        {
            BgColor = new Color(1f, 1f, 1f, 0.12f),
            BorderColor = new Color(1f, 1f, 1f, 0.72f)
        };
        hoverBox.SetBorderWidthAll(2);
        hoverBox.SetCornerRadiusAll(16);

        _hitButton = new Button
        {
            Name = "SeatHitButton",
            Position = new Vector2(4, 4),
            Size = new Vector2(SeatWidth - 8, SeatHeight - 8),
            FocusMode = FocusModeEnum.None,
            MouseDefaultCursorShape = CursorShape.PointingHand
        };
        _hitButton.AddThemeStyleboxOverride("normal", emptyBox);
        _hitButton.AddThemeStyleboxOverride("hover", hoverBox);
        _hitButton.AddThemeStyleboxOverride("pressed", hoverBox);
        _hitButton.AddThemeStyleboxOverride("disabled", emptyBox);
        _hitButton.Pressed += () => OnSeatClicked?.Invoke(PeerId);
        AddChild(_hitButton);
    }

    /// <summary>
    /// 테이블 중심 기준 좌우 방향에 따라 물범 캐릭터 스프라이트만 좌우 반전(FlipH)해
    /// 모든 플레이어 물범이 테이블 중앙을 마주 보고 둘러앉은 구도를 만든다.
    /// (닉네임·배지·공개 카드 등 UI 요소는 절대 반전하지 않는다.)
    /// </summary>
    public void SetFacingDirection(bool faceLeft)
    {
        EnsureBuilt();
        _faceLeft = faceLeft;
        _avatarRect.FlipH = faceLeft;

        if (_isRevealLayoutActive)
        {
            PositionRevealCoexistenceImmediate();
        }
    }

    public void Configure(
        LobbyPlayerInfo info,
        int seatIndex,
        bool isLocal,
        Texture2D? skinTexture,
        ThemeData? theme)
    {
        EnsureBuilt();

        PeerId = info.PeerId;
        IsAliveState = info.IsAlive;
        _isLocal = isLocal;
        _seatIndex = seatIndex;

        if (theme is not null)
        {
            _accentColor = theme.AccentColor;
            _dangerColor = theme.DangerColor;
        }

        _avatarRect.Texture = skinTexture ?? ArtTextureLoader.LoadSkinTexture(info.SkinId);
        _avatarRect.FlipH = _faceLeft;

        var nameText = info.IsAlive
            ? (isLocal ? $"{info.DisplayName} (나)" : info.DisplayName)
            : (isLocal ? $"[탈락] {info.DisplayName} (나)" : $"[탈락] {info.DisplayName}");

        _nameLabel.Text = nameText;
        _deadOverlay.Visible = !info.IsAlive;

        // 로컬 플레이어 전용 발광 받침 링 & '★ 나' 배지 갱신
        _localPedestalRing.Visible = isLocal;
        _localMeBadge.Visible = isLocal;
        if (isLocal)
        {
            _localPedestalStyle.BorderColor = info.IsAlive
                ? new Color(1.0f, 0.88f, 0.34f, 0.96f)
                : new Color(0.82f, 0.68f, 0.38f, 0.65f);
            _localPedestalStyle.BgColor = info.IsAlive
                ? new Color(1.0f, 0.86f, 0.28f, 0.24f)
                : new Color(0.70f, 0.56f, 0.32f, 0.14f);
            StartLocalPedestalPulse();
        }
        else
        {
            _localPulseTween?.Kill();
            _localPedestalRing.Modulate = Colors.White;
        }

        // 좌석 자체 Modulate는 항상 불투명(1.0) 유지 — 탈락 유령화는 오직 물범 스프라이트에만 적용해 Result 카드 선명도 보장
        Modulate = Colors.White;

        if (info.IsAlive)
        {
            _avatarRect.Modulate = Colors.White;
            _nameLabel.AddThemeColorOverride("font_color", isLocal ? new Color(1.0f, 0.92f, 0.48f, 1.0f) : Colors.White);
            _nameplateStyle.BorderColor = isLocal ? new Color(1.0f, 0.86f, 0.30f, 1.0f) : _accentColor with { A = 0.85f };
            if (!_isRevealLayoutActive)
            {
                StartBreathingAnimation();
            }
        }
        else
        {
            _avatarRect.Modulate = new Color(0.66f, 0.85f, 1.00f, 0.52f);
            _nameLabel.AddThemeColorOverride("font_color", _dangerColor);
            _nameplateStyle.BorderColor = _dangerColor with { A = 0.90f };
            _idleTween?.Kill();
            if (!_isRevealLayoutActive)
            {
                _avatarPivot.Scale = Vector2.One;
                _avatarPivot.Position = DefaultAvatarPos;
            }
        }
    }

    public void SetInteractionState(bool canClick, bool isSelected, bool isPingSelected = false)
    {
        EnsureBuilt();
        _hitButton.Disabled = !canClick;
        _hitButton.MouseDefaultCursorShape = canClick ? CursorShape.PointingHand : CursorShape.Arrow;

        var showGlow = isSelected || isPingSelected;
        _glowRing.Visible = showGlow;

        if (showGlow)
        {
            var ringColor = isSelected
                ? new Color(1.0f, 0.82f, 0.25f, 1.0f)
                : _accentColor;
            _glowRingStyle.BorderColor = ringColor;
            _glowRingStyle.BgColor = ringColor with { A = 0.24f };
            _glowRingStyle.ShadowColor = ringColor with { A = 0.52f };

            if (_glowTween is null || !_glowTween.IsRunning())
            {
                _glowTween?.Kill();
                if (IsInsideTree())
                {
                    _glowTween = CreateTween().SetLoops();
                    _glowTween.TweenProperty(_glowRing, "modulate:a", 0.55f, 0.42f);
                    _glowTween.TweenProperty(_glowRing, "modulate:a", 1.0f, 0.42f);
                }
            }
        }
        else
        {
            _glowTween?.Kill();
            _glowRing.Modulate = Colors.White;
        }
    }

    public void SetVoteCount(int votes)
    {
        EnsureBuilt();
        var changed = votes != _currentVoteCount;
        _currentVoteCount = votes;

        if (votes <= 0)
        {
            _voteBadgePanel.Visible = false;
            return;
        }

        _voteBadgeLabel.Text = $"{votes}표";
        _voteBadgePanel.Visible = true;
        if (changed && IsInsideTree())
        {
            _voteBadgePanel.Scale = new Vector2(0.4f, 0.4f);
            var tw = CreateTween();
            tw.SetEase(Tween.EaseType.Out).SetTrans(Tween.TransitionType.Back);
            tw.TweenProperty(_voteBadgePanel, "scale", Vector2.One, 0.26f);
        }
    }

    public void ClearVoteBadge()
    {
        EnsureBuilt();
        _currentVoteCount = 0;
        _voteBadgePanel.Visible = false;
        _voteBadgePanel.Scale = Vector2.One;
    }

    public void ClearRevealAndVotes()
    {
        EnsureBuilt();
        ClearVoteBadge();
        _revealTween?.Kill();
        _isRevealLayoutActive = false;
        _revealCardPanel.Visible = false;
        _revealCardPanel.Scale = Vector2.One;
        _revealCardPanel.Modulate = Colors.White;
        _revealDeadStamp.Visible = false;

        // 물범 아바타·로컬 배지 원래 위치/크기로 복원
        _avatarPivot.Position = DefaultAvatarPos;
        _avatarPivot.Scale = Vector2.One;
        _localPedestalRing.Position = new Vector2(18, 4);
        _localPedestalRing.Size = new Vector2(116, 112);
        _localMeBadge.Position = new Vector2(4, 2);

        if (IsAliveState)
        {
            StartBreathingAnimation();
        }
    }

    public void SetSpeakingState(bool isSpeaking, VoiceChannelKind channel)
    {
        EnsureBuilt();

        var active = isSpeaking && channel != VoiceChannelKind.Muted;
        IsSpeakingVisualActive = active;
        ActiveSpeakingChannel = active ? channel : VoiceChannelKind.Muted;

        _speakingRing.Visible = active;
        _speakingMicBadge.Visible = active;

        if (!active)
        {
            _speakingPulseTween?.Kill();
            _speakingRing.Scale = Vector2.One;
            _speakingRing.Modulate = Colors.White;
            return;
        }

        var ringColor = channel switch
        {
            VoiceChannelKind.PredatorNightWhisper => new Color(1.00f, 0.24f, 0.30f, 1.0f),
            VoiceChannelKind.SpectatorOnly => new Color(0.76f, 0.62f, 1.00f, 1.0f),
            _ => new Color(0.18f, 0.96f, 0.78f, 1.0f)
        };

        _speakingRingStyle.BorderColor = ringColor;
        _speakingRingStyle.BgColor = ringColor with { A = 0.22f };
        _speakingRingStyle.ShadowColor = ringColor with { A = 0.68f };
        _speakingBadgeStyle.BgColor = ringColor.Darkened(0.18f) with { A = 0.98f };

        if ((_speakingPulseTween is null || !_speakingPulseTween.IsRunning()) && IsInsideTree())
        {
            _speakingPulseTween?.Kill();
            _speakingRing.Scale = Vector2.One;
            _speakingPulseTween = CreateTween().SetLoops();
            _speakingPulseTween.SetTrans(Tween.TransitionType.Sine).SetEase(Tween.EaseType.InOut);
            _speakingPulseTween.TweenProperty(_speakingRing, "scale", new Vector2(1.06f, 1.06f), 0.26f);
            _speakingPulseTween.Parallel().TweenProperty(_speakingRing, "modulate:a", 1.0f, 0.26f);
            _speakingPulseTween.TweenProperty(_speakingRing, "scale", Vector2.One, 0.26f);
            _speakingPulseTween.Parallel().TweenProperty(_speakingRing, "modulate:a", 0.72f, 0.26f);
        }
    }

    public void ClearSpeakingVisual() => SetSpeakingState(false, VoiceChannelKind.Muted);

    public void ResetAllVisualEffects()
    {
        EnsureBuilt();
        ClearRevealAndVotes();
        ClearSpeakingVisual();
        SetInteractionState(canClick: false, isSelected: false, isPingSelected: false);
    }

    public void PlayRoleRevealFlip(
        RevealedPlayerRole revealed,
        string trueRoleName,
        string displayRoleName,
        Texture2D? trueRoleIcon,
        float delaySeconds)
    {
        EnsureBuilt();

        // 결과 카드 공개 시 직전 투표 배지 즉시 숨김 + 탈락자 카드도 항상 Alpha=1.0 선명 유지
        ClearVoteBadge();
        _isRevealLayoutActive = true;
        _idleTween?.Kill();

        Modulate = Colors.White;
        _revealCardPanel.Modulate = Colors.White;
        _revealFrameTextureRect.Modulate = Colors.White;
        _revealIconRect.Modulate = Colors.White;

        // 상단 원형 메달 진영 엠블럼 설정 (Result이므로 실제 직업 TrueRole 기준)
        _revealMedallion.SetRole(revealed.TrueRole);

        var cardFramePng = ArtTextureLoader.LoadCardFrameForRole(revealed.TrueRole);
        if (cardFramePng is not null)
        {
            _revealFrameTextureRect.Texture = cardFramePng;
            _revealFrameTextureRect.Visible = true;
            _revealFallbackBg.Visible = false;
            ApplyCreamBoxInk(_revealTitleLabel, _revealSubLabel, revealed.TrueRole);
        }
        else
        {
            _revealFrameTextureRect.Texture = null;
            _revealFrameTextureRect.Visible = false;
            _revealFallbackBg.Visible = true;
            ApplyRoleCardFallbackColors(_revealFallbackStyle, revealed.TrueRole);
            _revealTitleLabel.AddThemeColorOverride("font_color", new Color(1.0f, 0.92f, 0.48f, 1.0f));
            _revealTitleLabel.AddThemeConstantOverride("outline_size", 2);
            _revealSubLabel.AddThemeColorOverride("font_color", new Color(0.92f, 0.96f, 1.0f, 0.95f));
            _revealSubLabel.AddThemeConstantOverride("outline_size", 1);
        }

        _revealIconRect.Texture = trueRoleIcon;
        _revealTitleLabel.Text = trueRoleName;
        var shortDisplay = displayRoleName.Replace(" 물범", string.Empty);
        _revealSubLabel.Text = revealed.TrueRole == RoleId.Insane
            ? $"위장:{shortDisplay}"
            : revealed.IsAlive ? "생존" : "탈락";
        _revealDeadStamp.Visible = !revealed.IsAlive;

        // 물범 아바타와 공개 카드가 서로 가리지 않고 나란히 공존하는 좌표 계산
        var (sealPos, cardPos, pedestalPos, meBadgePos) = ComputeRevealCoexistenceRects();
        _revealCardPanel.Position = cardPos;
        _revealCardPanel.Visible = true;
        _revealCardPanel.Scale = new Vector2(0.0f, 1.0f);

        _revealTween?.Kill();
        if (!IsInsideTree())
        {
            _avatarPivot.Position = sealPos;
            _avatarPivot.Scale = new Vector2(0.74f, 0.74f);
            _localPedestalRing.Position = pedestalPos;
            _localPedestalRing.Size = new Vector2(84, 84);
            _localMeBadge.Position = meBadgePos;
            _revealCardPanel.Scale = Vector2.One;
            return;
        }

        _revealTween = CreateTween();
        if (delaySeconds > 0f)
        {
            _revealTween.TweenInterval(delaySeconds);
        }

        _revealTween.SetEase(Tween.EaseType.Out).SetTrans(Tween.TransitionType.Back);
        _revealTween.TweenProperty(_avatarPivot, "position", sealPos, 0.28f);
        _revealTween.Parallel().TweenProperty(_avatarPivot, "scale", new Vector2(0.74f, 0.74f), 0.28f);
        _revealTween.Parallel().TweenProperty(_localPedestalRing, "position", pedestalPos, 0.28f);
        _revealTween.Parallel().TweenProperty(_localPedestalRing, "size", new Vector2(84f, 84f), 0.28f);
        _revealTween.Parallel().TweenProperty(_localMeBadge, "position", meBadgePos, 0.28f);
        _revealTween.Parallel().TweenProperty(_revealCardPanel, "scale:x", 1.0f, 0.34f);
    }

    private (Vector2 SealPos, Vector2 CardPos, Vector2 PedestalPos, Vector2 MeBadgePos) ComputeRevealCoexistenceRects()
    {
        // 우측 좌석(_faceLeft=true): 물범은 오른쪽(+X), 공개 카드는 안쪽(왼쪽)에 나란히 배치
        // 좌측/상단 좌석(_faceLeft=false): 물범은 왼쪽(-X), 공개 카드는 안쪽(오른쪽)에 나란히 배치
        // 카드 Y=-10..+110 -> 네임플레이트(Y=112..146) 위 & 상단 HUD 아래 충분한 여백 확보
        if (_faceLeft)
        {
            return (
                SealPos: new Vector2(64f, 18f),
                CardPos: new Vector2(-12f, -10f),
                PedestalPos: new Vector2(72f, 32f),
                MeBadgePos: new Vector2(102f, 6f)
            );
        }

        return (
            SealPos: new Vector2(-12f, 18f),
            CardPos: new Vector2(76f, -10f),
            PedestalPos: new Vector2(-4f, 32f),
            MeBadgePos: new Vector2(0f, 6f)
        );
    }

    private void PositionRevealCoexistenceImmediate()
    {
        var (sealPos, cardPos, pedestalPos, meBadgePos) = ComputeRevealCoexistenceRects();
        _avatarPivot.Position = sealPos;
        _avatarPivot.Scale = new Vector2(0.74f, 0.74f);
        _revealCardPanel.Position = cardPos;
        _localPedestalRing.Position = pedestalPos;
        _localPedestalRing.Size = new Vector2(84f, 84f);
        _localMeBadge.Position = meBadgePos;
    }

    public static void ApplyCreamBoxInk(Label titleLabel, Label bodyLabel, RoleId roleId)
    {
        var titleInk = roleId switch
        {
            RoleId.Insane => new Color(0.32f, 0.10f, 0.48f, 1.0f),
            _ when roleId.GetFaction() == Faction.Predator => new Color(0.50f, 0.08f, 0.12f, 1.0f),
            _ => new Color(0.07f, 0.24f, 0.42f, 1.0f)
        };

        titleLabel.AddThemeColorOverride("font_color", titleInk);
        titleLabel.AddThemeConstantOverride("outline_size", 0);
        titleLabel.AddThemeConstantOverride("shadow_offset_y", 0);

        bodyLabel.AddThemeColorOverride("font_color", new Color(0.14f, 0.18f, 0.24f, 1.0f));
        bodyLabel.AddThemeConstantOverride("outline_size", 0);
        bodyLabel.AddThemeConstantOverride("shadow_offset_y", 0);
    }

    public static void ApplyRoleCardFallbackColors(StyleBoxFlat style, RoleId roleId)
    {
        if (roleId == RoleId.Insane)
        {
            style.BgColor = new Color(0.20f, 0.10f, 0.34f, 0.97f);
            style.BorderColor = new Color(0.84f, 0.54f, 1.00f, 1.0f);
        }
        else if (roleId.GetFaction() == Faction.Predator)
        {
            style.BgColor = new Color(0.26f, 0.07f, 0.11f, 0.97f);
            style.BorderColor = new Color(1.00f, 0.38f, 0.42f, 1.0f);
        }
        else
        {
            style.BgColor = new Color(0.07f, 0.19f, 0.34f, 0.97f);
            style.BorderColor = new Color(0.48f, 0.90f, 1.00f, 1.0f);
        }
    }

    private void StartLocalPedestalPulse()
    {
        if (!IsInsideTree() || !_isLocal)
        {
            return;
        }

        if (_localPulseTween is not null && _localPulseTween.IsRunning())
        {
            return;
        }

        _localPulseTween?.Kill();
        _localPulseTween = CreateTween().SetLoops();
        _localPulseTween.SetTrans(Tween.TransitionType.Sine).SetEase(Tween.EaseType.InOut);
        _localPulseTween.TweenProperty(_localPedestalRing, "modulate:a", 0.66f, 0.85f);
        _localPulseTween.TweenProperty(_localPedestalRing, "modulate:a", 1.0f, 0.85f);
    }

    private void StartBreathingAnimation()
    {
        if (!IsInsideTree() || !IsAliveState || _isRevealLayoutActive)
        {
            return;
        }

        if (_idleTween is not null && _idleTween.IsRunning())
        {
            return;
        }

        _idleTween?.Kill();
        var phaseOffset = (_seatIndex % 5) * 0.18f;
        _idleTween = CreateTween().SetLoops();
        if (phaseOffset > 0f)
        {
            _idleTween.TweenInterval(phaseOffset);
        }

        _idleTween.SetTrans(Tween.TransitionType.Sine).SetEase(Tween.EaseType.InOut);
        _idleTween.TweenProperty(_avatarPivot, "scale", new Vector2(1.035f, 0.965f), 0.95f);
        _idleTween.Parallel().TweenProperty(_avatarPivot, "position:y", 13.0f, 0.95f);
        _idleTween.TweenProperty(_avatarPivot, "scale", Vector2.One, 0.95f);
        _idleTween.Parallel().TweenProperty(_avatarPivot, "position:y", 10.0f, 0.95f);
    }
}
