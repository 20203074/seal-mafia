using System;
using System.Collections.Generic;
using System.Linq;
using Game.Domain;
using Game.Network;
using Game.Theme;
using Godot;

namespace Game.UI;

/// <summary>
/// 2D 원형 테이블 탑 본 경기 수동 뷰(Passive View).
/// - 화면 전체 너비를 차지하는 정중앙 원형 유빙/플로트 테이블 + 타원 배치 물범 좌석
/// - 좌석 간 지목 화살표(TableArrowOverlayNode: 밤 본인 대상, 낮 본인 투표, '의심!' 붉은 지목선) + 실시간 득표 배지
/// - 중앙 페이즈 배너 1.2초 자동 페이드아웃(테이블 가림 해소) + 핵심 사건 토스트(피드 접힘 상태에서도 즉시 인지)
/// - 우측 오버레이 피드 토글 버튼 + 미읽음 배지 카운트
/// - 새 경기/로비 복귀 시 잔여 연출 완전 초기화
/// </summary>
[GlobalClass]
public partial class TableHudView : VBoxContainer
{
    public event Action? OnToggleFeedRequested;
    public event Action? OnToggleSettingsRequested;

    private SessionSecurityBridge? _securityBridge;
    private GameStateMachine? _stateMachine;
    private ThemeManager? _themeManager;
    private AudioManagerNode? _audioManager;
    private VoiceChatManagerNode? _voiceManager;
    private UserSettingsStore? _settings;

    // 상단 HUD
    private Label _phaseBadgeLabel = null!;
    private Label _roundLabel = null!;
    private ProgressBar _timerBar = null!;
    private Label _timerValueLabel = null!;
    private Button _hostSkipDiscussionButton = null!;
    private Button _hostReturnLobbyButton = null!;
    private Button _toggleFeedButton = null!;
    private Button _settingsButton = null!;

    // 중앙 원형 테이블 무대 + 화살표 + 말풍선/핑 상위 오버레이 + 연출 오버레이
    private Control _stageContainer = null!;
    private Control _shakeLayer = null!;
    private TableCenterNode _tableCenter = null!;
    private TableArrowOverlayNode _arrowOverlay = null!;
    private Control _seatsLayer = null!;
    private TablePopupOverlayNode _popupOverlay = null!;
    private PanelContainer _guidePillPanel = null!;
    private Label _guidePillLabel = null!;

    private PanelContainer _phaseBannerPanel = null!;
    private Label _phaseBannerTitle = null!;
    private Label _phaseBannerSubtitle = null!;

    private PanelContainer _eventToastPanel = null!;
    private Label _eventToastLabel = null!;
    private StyleBoxFlat _eventToastStyle = null!;

    private Control _roleFlipOverlay = null!;
    private Panel _roleFlipFallbackBg = null!;
    private StyleBoxFlat _roleFlipStyle = null!;
    private TextureRect _roleFlipFrameRect = null!;
    private CardFactionMedallionNode _roleFlipMedallion = null!;
    private TextureRect _roleFlipIcon = null!;
    private Label _roleFlipTitle = null!;
    private Label _roleFlipDesc = null!;

    // 하단 컨트롤 바
    private PanelContainer _myRoleCardPanel = null!;
    private StyleBoxFlat _myRoleCardStyle = null!;
    private Control _myRoleMiniCardBox = null!;
    private TextureRect _myRoleCardFrameRect = null!;
    private CardFactionMedallionNode _myRoleMiniMedallion = null!;
    private TextureRect _myRoleIconRect = null!;
    private Label _myRoleNameLabel = null!;
    private Label _myRoleDescLabel = null!;
    private LineEdit _chatInputEdit = null!;
    private Button _chatSendButton = null!;
    private PanelContainer _voiceChannelBadgePanel = null!;
    private StyleBoxFlat _voiceChannelBadgeStyle = null!;
    private Label _voiceChannelBadgeLabel = null!;
    private Button _micMuteButton = null!;
    private Label _voiceModeLabel = null!;
    private ProgressBar _voiceLevelBar = null!;
    private Button _earlyVoteSkipButton = null!;
    private Button _skipVoteButton = null!;
    private Label _actionStatusLabel = null!;
    private readonly Dictionary<QuickPingType, Button> _pingButtons = new();

    public string DisplayedTimerText => _timerValueLabel?.Text ?? string.Empty;
    public string EarlyVoteSkipButtonText => _earlyVoteSkipButton?.Text ?? string.Empty;
    public string DisplayedVoiceChannelText => _voiceChannelBadgeLabel?.Text ?? string.Empty;

    public bool IsSeatShowingSpeakingRing(long peerId, out VoiceChannelKind channel)
    {
        if (_seatNodes.TryGetValue(peerId, out var seat) && seat.IsSpeakingVisualActive)
        {
            channel = seat.ActiveSpeakingChannel;
            return true;
        }

        channel = VoiceChannelKind.Muted;
        return false;
    }

    public bool HasAnySpeakingRingActive()
    {
        foreach (var seat in _seatNodes.Values)
        {
            if (seat.IsSpeakingVisualActive)
            {
                return true;
            }
        }

        return false;
    }

    private readonly List<LobbyPlayerInfo> _players = new();
    private readonly Dictionary<long, TableSeatNode> _seatNodes = new();

    private PhaseSnapshot _currentPhase = new(GamePhase.Lobby, 0, 0f);
    private float _currentPhaseMaxSeconds = 1f;
    private ClientRoleAssignment? _localAssignment;
    private bool _roleFlipPlayedForMatch;
    private bool _hasSubmittedInPhase;
    private long? _selectedTargetInPhase;
    private long? _selectedPingTargetId;
    private bool _feedDrawerOpen;
    private int _unreadFeedCount;
    private bool _isUiBuilt;

    private Tween? _bannerTween;
    private Tween? _toastTween;
    private Tween? _roleFlipTween;
    private Tween? _shakeTween;

    public void Initialize(
        SessionSecurityBridge securityBridge,
        GameStateMachine stateMachine,
        ThemeManager themeManager,
        AudioManagerNode? audioManager = null,
        VoiceChatManagerNode? voiceManager = null,
        UserSettingsStore? settings = null)
    {
        EnsureUiBuilt();
        Unsubscribe();

        _securityBridge = securityBridge;
        _stateMachine = stateMachine;
        _themeManager = themeManager;
        _audioManager = audioManager;
        _voiceManager = voiceManager;
        _settings = settings;

        _securityBridge.OnPhaseChanged += HandlePhaseChanged;
        _securityBridge.OnTimerUpdated += HandleTimerUpdated;
        _securityBridge.OnMatchReset += HandleMatchReset;
        _securityBridge.OnLocalRoleAssigned += HandleLocalRoleAssigned;
        _securityBridge.OnLocalPrivateNightResultReceived += HandlePrivateNightResult;
        _securityBridge.OnPlayersUpdated += HandlePlayersUpdated;
        _securityBridge.OnPublicNightReportReceived += HandlePublicNightReport;
        _securityBridge.OnLiveDayVoteTallyUpdated += HandleLiveDayVoteTallyUpdated;
        _securityBridge.OnPublicDayVoteReportReceived += HandlePublicDayVoteReport;
        _securityBridge.OnEarlyVoteSkipUpdated += HandleEarlyVoteSkipUpdated;
        _securityBridge.OnVoiceSettingsUpdated += HandleVoiceSettingsUpdated;
        _securityBridge.OnHotMicCutoffStarted += HandleHotMicCutoffStarted;
        _securityBridge.OnGameResultReceived += HandleGameResult;
        _securityBridge.OnChatMessageReceived += HandleChatMessageReceived;
        _securityBridge.OnQuickPingReceived += HandleQuickPingReceived;
        _securityBridge.OnSessionDisconnected += HandleSessionDisconnected;
        _themeManager.OnThemeChanged += HandleThemeChanged;

        if (_voiceManager is not null)
        {
            _voiceManager.OnPeerSpeakingChanged += HandlePeerSpeakingChanged;
            _voiceManager.OnLocalMicStateUpdated += HandleLocalMicStateUpdated;
            _voiceManager.OnVoiceConfigOrMuteChanged += RefreshVoiceControls;
        }

        _currentPhase = _securityBridge.CurrentPhaseSnapshot;
        _localAssignment = _securityBridge.LocalRoleAssignment;
        _players.Clear();
        _players.AddRange(_securityBridge.PublicPlayers.Values.OrderBy(p => p.PeerId));

        if (_themeManager.CurrentTheme is not null)
        {
            _tableCenter.ApplyTheme(_themeManager.CurrentTheme);
        }

        RefreshAll();
    }

    public void UpdateFeedToggleBadge(bool feedVisible, int unreadCount)
    {
        _feedDrawerOpen = feedVisible;
        _unreadFeedCount = unreadCount;
        RefreshFeedToggleButton();
    }

    public override void _ExitTree()
    {
        _bannerTween?.Kill();
        _toastTween?.Kill();
        _roleFlipTween?.Kill();
        _shakeTween?.Kill();
        Unsubscribe();
    }

    private void Unsubscribe()
    {
        if (_securityBridge is not null)
        {
            _securityBridge.OnPhaseChanged -= HandlePhaseChanged;
            _securityBridge.OnTimerUpdated -= HandleTimerUpdated;
            _securityBridge.OnMatchReset -= HandleMatchReset;
            _securityBridge.OnLocalRoleAssigned -= HandleLocalRoleAssigned;
            _securityBridge.OnLocalPrivateNightResultReceived -= HandlePrivateNightResult;
            _securityBridge.OnPlayersUpdated -= HandlePlayersUpdated;
            _securityBridge.OnPublicNightReportReceived -= HandlePublicNightReport;
            _securityBridge.OnLiveDayVoteTallyUpdated -= HandleLiveDayVoteTallyUpdated;
            _securityBridge.OnPublicDayVoteReportReceived -= HandlePublicDayVoteReport;
            _securityBridge.OnEarlyVoteSkipUpdated -= HandleEarlyVoteSkipUpdated;
            _securityBridge.OnVoiceSettingsUpdated -= HandleVoiceSettingsUpdated;
            _securityBridge.OnHotMicCutoffStarted -= HandleHotMicCutoffStarted;
            _securityBridge.OnGameResultReceived -= HandleGameResult;
            _securityBridge.OnChatMessageReceived -= HandleChatMessageReceived;
            _securityBridge.OnQuickPingReceived -= HandleQuickPingReceived;
            _securityBridge.OnSessionDisconnected -= HandleSessionDisconnected;
        }

        if (_voiceManager is not null)
        {
            _voiceManager.OnPeerSpeakingChanged -= HandlePeerSpeakingChanged;
            _voiceManager.OnLocalMicStateUpdated -= HandleLocalMicStateUpdated;
            _voiceManager.OnVoiceConfigOrMuteChanged -= RefreshVoiceControls;
        }

        if (_themeManager is not null)
        {
            _themeManager.OnThemeChanged -= HandleThemeChanged;
        }
    }

    private void EnsureUiBuilt()
    {
        if (_isUiBuilt)
        {
            return;
        }

        _isUiBuilt = true;
        SizeFlagsHorizontal = SizeFlags.ExpandFill;
        SizeFlagsVertical = SizeFlags.ExpandFill;
        AddThemeConstantOverride("separation", 8);

        // 1. 상단 컴팩트 HUD 바
        var topPanel = new PanelContainer
        {
            Name = "TopHudBar",
            CustomMinimumSize = new Vector2(0, 52)
        };
        AddChild(topPanel);

        var topRow = new HBoxContainer { Name = "TopHudRow" };
        topRow.AddThemeConstantOverride("separation", 10);
        topPanel.AddChild(topRow);

        _roundLabel = new Label
        {
            Name = "RoundLabel",
            Text = "R1"
        };
        _roundLabel.AddThemeFontSizeOverride("font_size", 18);
        topRow.AddChild(_roundLabel);

        _phaseBadgeLabel = new Label
        {
            Name = "PhaseBadgeLabel",
            Text = "대기 중"
        };
        _phaseBadgeLabel.AddThemeFontSizeOverride("font_size", 19);
        topRow.AddChild(_phaseBadgeLabel);

        _timerBar = new ProgressBar
        {
            Name = "PhaseTimerBar",
            MinValue = 0,
            MaxValue = 100,
            Value = 100,
            ShowPercentage = false,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            CustomMinimumSize = new Vector2(120, 18),
            SizeFlagsVertical = SizeFlags.ShrinkCenter
        };
        topRow.AddChild(_timerBar);

        _timerValueLabel = new Label
        {
            Name = "TimerValueLabel",
            Text = "00:00",
            CustomMinimumSize = new Vector2(68, 0),
            HorizontalAlignment = HorizontalAlignment.Right
        };
        _timerValueLabel.AddThemeFontSizeOverride("font_size", 18);
        topRow.AddChild(_timerValueLabel);

        _hostSkipDiscussionButton = new Button
        {
            Name = "HostSkipDiscussionButton",
            Text = "투표로",
            Visible = false
        };
        _hostSkipDiscussionButton.Pressed += () =>
        {
            _audioManager?.PlayUiClick();
            _stateMachine?.HostSkipDiscussion();
        };
        topRow.AddChild(_hostSkipDiscussionButton);

        _hostReturnLobbyButton = new Button
        {
            Name = "HostReturnLobbyButton",
            Text = "로비로",
            Visible = false
        };
        _hostReturnLobbyButton.Pressed += () =>
        {
            _audioManager?.PlayUiClick();
            _stateMachine?.HostReturnToLobby();
        };
        topRow.AddChild(_hostReturnLobbyButton);

        _toggleFeedButton = new Button
        {
            Name = "ToggleFeedButton",
            Text = "피드"
        };
        _toggleFeedButton.Pressed += () =>
        {
            _audioManager?.PlayUiClick();
            OnToggleFeedRequested?.Invoke();
        };
        topRow.AddChild(_toggleFeedButton);

        _settingsButton = new Button
        {
            Name = "HudSettingsButton",
            Text = "⚙ 설정"
        };
        _settingsButton.Pressed += () => OnToggleSettingsRequested?.Invoke();
        topRow.AddChild(_settingsButton);

        // 2. 중앙 원형 테이블 무대 (전체 폭 정중앙 주인공 배치)
        _stageContainer = new Control
        {
            Name = "CircularTableStage",
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
            ClipContents = false
        };
        _stageContainer.Resized += LayoutSeatsAroundTable;
        AddChild(_stageContainer);

        _shakeLayer = new Control
        {
            Name = "ScreenShakeLayer",
            MouseFilter = MouseFilterEnum.Pass
        };
        _shakeLayer.SetAnchorsPreset(LayoutPreset.FullRect);
        _stageContainer.AddChild(_shakeLayer);

        _tableCenter = new TableCenterNode { Name = "TableCenterNode" };
        _shakeLayer.AddChild(_tableCenter);

        _arrowOverlay = new TableArrowOverlayNode { Name = "TableArrowOverlay" };
        _arrowOverlay.BindSeatResolver(ResolveSeatAvatarCenter);
        _shakeLayer.AddChild(_arrowOverlay);

        _seatsLayer = new Control
        {
            Name = "SeatsLayer",
            MouseFilter = MouseFilterEnum.Pass
        };
        _seatsLayer.SetAnchorsPreset(LayoutPreset.FullRect);
        _shakeLayer.AddChild(_seatsLayer);

        // 좌석 레이어 위 전담 말풍선·퀵 핑 오버레이 (좌석+말풍선 상호 비충돌 + 중앙 텍스트 자동 페이드 양보)
        _popupOverlay = new TablePopupOverlayNode { Name = "TablePopupOverlay" };
        _popupOverlay.BindLayoutProvider(BuildPopupLayoutSnapshot);
        _popupOverlay.OnActivePopupsChanged += _tableCenter.SetCenterTextDimmed;
        _shakeLayer.AddChild(_popupOverlay);

        // 상단 안내 배지
        var guideStyle = new StyleBoxFlat
        {
            BgColor = new Color(0.05f, 0.13f, 0.24f, 0.86f),
            BorderColor = new Color(0.45f, 0.86f, 1.0f, 0.72f)
        };
        guideStyle.SetBorderWidthAll(2);
        guideStyle.SetCornerRadiusAll(16);
        guideStyle.SetContentMarginAll(5f);

        _guidePillPanel = new PanelContainer
        {
            Name = "GuidePill",
            AnchorLeft = 0.5f,
            AnchorRight = 0.5f,
            OffsetLeft = -270f,
            OffsetRight = 270f,
            OffsetTop = 2f,
            OffsetBottom = 36f,
            ZIndex = 15,
            MouseFilter = MouseFilterEnum.Ignore
        };
        _guidePillPanel.AddThemeStyleboxOverride("panel", guideStyle);
        _stageContainer.AddChild(_guidePillPanel);

        _guidePillLabel = new Label
        {
            Text = string.Empty,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            MouseFilter = MouseFilterEnum.Ignore
        };
        _guidePillLabel.AddThemeFontSizeOverride("font_size", 15);
        _guidePillPanel.AddChild(_guidePillLabel);

        // 핵심 이벤트 토스트(피드가 접혀 있어도 개인 밤 조사/방어/방해 및 사망자·투표 결과 즉시 표시)
        _eventToastStyle = new StyleBoxFlat
        {
            BgColor = new Color(0.06f, 0.16f, 0.29f, 0.94f),
            BorderColor = new Color(0.45f, 0.92f, 1.0f, 0.95f),
            ShadowColor = new Color(0f, 0f, 0f, 0.55f),
            ShadowSize = 8
        };
        _eventToastStyle.SetBorderWidthAll(2);
        _eventToastStyle.SetCornerRadiusAll(14);
        _eventToastStyle.SetContentMarginAll(7f);

        _eventToastPanel = new PanelContainer
        {
            Name = "EventToastOverlay",
            AnchorLeft = 0.5f,
            AnchorRight = 0.5f,
            AnchorTop = 1.0f,
            AnchorBottom = 1.0f,
            OffsetLeft = -320f,
            OffsetRight = 320f,
            OffsetTop = -44f,
            OffsetBottom = -4f,
            Visible = false,
            ZIndex = 32,
            MouseFilter = MouseFilterEnum.Ignore
        };
        _eventToastPanel.AddThemeStyleboxOverride("panel", _eventToastStyle);
        _stageContainer.AddChild(_eventToastPanel);

        _eventToastLabel = new Label
        {
            Text = string.Empty,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            MouseFilter = MouseFilterEnum.Ignore
        };
        _eventToastLabel.AddThemeFontSizeOverride("font_size", 15);
        _eventToastLabel.AddThemeColorOverride("font_color", Colors.White);
        _eventToastPanel.AddChild(_eventToastLabel);

        // 중앙 페이즈 전환 배너 (1.2초 후 자동 페이드아웃 → Visible=false)
        var bannerStyle = new StyleBoxFlat
        {
            BgColor = new Color(0.05f, 0.12f, 0.24f, 0.93f),
            BorderColor = new Color(1.0f, 0.85f, 0.35f, 0.95f),
            ShadowColor = new Color(0f, 0f, 0f, 0.65f),
            ShadowSize = 14
        };
        bannerStyle.SetBorderWidthAll(3);
        bannerStyle.SetCornerRadiusAll(16);
        bannerStyle.SetContentMarginAll(12f);

        _phaseBannerPanel = new PanelContainer
        {
            Name = "PhaseBannerOverlay",
            AnchorLeft = 0.5f,
            AnchorRight = 0.5f,
            AnchorTop = 0.5f,
            AnchorBottom = 0.5f,
            OffsetLeft = -250f,
            OffsetRight = 250f,
            OffsetTop = -48f,
            OffsetBottom = 48f,
            PivotOffset = new Vector2(250f, 48f),
            Visible = false,
            ZIndex = 34,
            MouseFilter = MouseFilterEnum.Ignore
        };
        _phaseBannerPanel.AddThemeStyleboxOverride("panel", bannerStyle);
        _stageContainer.AddChild(_phaseBannerPanel);

        var bannerBox = new VBoxContainer
        {
            Alignment = BoxContainer.AlignmentMode.Center,
            MouseFilter = MouseFilterEnum.Ignore
        };
        _phaseBannerPanel.AddChild(bannerBox);

        _phaseBannerTitle = new Label
        {
            Text = string.Empty,
            HorizontalAlignment = HorizontalAlignment.Center,
            MouseFilter = MouseFilterEnum.Ignore
        };
        _phaseBannerTitle.AddThemeFontSizeOverride("font_size", 30);
        _phaseBannerTitle.AddThemeColorOverride("font_color", new Color(1.0f, 0.92f, 0.52f, 1.0f));
        ThemeApplier.ApplyDisplayFontIfAvailable(_phaseBannerTitle);
        bannerBox.AddChild(_phaseBannerTitle);

        _phaseBannerSubtitle = new Label
        {
            Text = string.Empty,
            HorizontalAlignment = HorizontalAlignment.Center,
            MouseFilter = MouseFilterEnum.Ignore
        };
        _phaseBannerSubtitle.AddThemeFontSizeOverride("font_size", 15);
        bannerBox.AddChild(_phaseBannerSubtitle);

        // RoleAssign 중앙 대형 3:4 세로 보드게임 직업 카드 플립 오버레이
        // - PNG 카드 프레임(card_frame_*.png)의 상단 아치 창(0.19..0.81, 0.175..0.505)에 역할 배지,
        //   하단 크림색 박스(0.165..0.835, 0.655..0.870)에 짙은 잉크로 직업명·설명을 정확히 정렬
        _roleFlipStyle = new StyleBoxFlat
        {
            BgColor = new Color(0.07f, 0.16f, 0.28f, 0.97f),
            BorderColor = new Color(0.45f, 0.90f, 1.0f, 1.0f),
            ShadowColor = new Color(0f, 0f, 0f, 0.72f),
            ShadowSize = 18
        };
        _roleFlipStyle.SetBorderWidthAll(4);
        _roleFlipStyle.SetCornerRadiusAll(18);

        const float flipW = 248f;
        const float flipH = 342f;
        _roleFlipOverlay = new Control
        {
            Name = "RoleAssignFlipCard",
            AnchorLeft = 0.5f,
            AnchorRight = 0.5f,
            AnchorTop = 0.5f,
            AnchorBottom = 0.5f,
            OffsetLeft = -flipW * 0.5f,
            OffsetRight = flipW * 0.5f,
            OffsetTop = -flipH * 0.5f,
            OffsetBottom = flipH * 0.5f,
            PivotOffset = new Vector2(flipW * 0.5f, flipH * 0.5f),
            Visible = false,
            ZIndex = 42,
            MouseFilter = MouseFilterEnum.Ignore
        };
        _stageContainer.AddChild(_roleFlipOverlay);

        _roleFlipFallbackBg = new Panel
        {
            Name = "RoleFlipFallbackBg",
            MouseFilter = MouseFilterEnum.Ignore
        };
        _roleFlipFallbackBg.SetAnchorsPreset(LayoutPreset.FullRect);
        _roleFlipFallbackBg.AddThemeStyleboxOverride("panel", _roleFlipStyle);
        _roleFlipOverlay.AddChild(_roleFlipFallbackBg);

        _roleFlipFrameRect = new TextureRect
        {
            Name = "RoleFlipCardFramePng",
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
            TextureFilter = TextureFilterEnum.LinearWithMipmaps,
            Visible = false,
            MouseFilter = MouseFilterEnum.Ignore
        };
        _roleFlipOverlay.AddChild(_roleFlipFrameRect);
        _roleFlipFrameRect.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);

        // 상단 중앙 원형 메달 진영 엠블럼 (DisplayRole 기준)
        _roleFlipMedallion = new CardFactionMedallionNode
        {
            Name = "RoleFlipTopMedallion",
            AnchorLeft = 0.435f,
            AnchorRight = 0.565f,
            AnchorTop = 0.048f,
            AnchorBottom = 0.132f,
            Visible = false,
            MouseFilter = MouseFilterEnum.Ignore
        };
        _roleFlipOverlay.AddChild(_roleFlipMedallion);

        // 상단 아치 창 슬롯 (역할 배지 아이콘 정중앙)
        var flipArchSlot = new MarginContainer
        {
            Name = "RoleFlipArchSlot",
            AnchorLeft = 0.19f,
            AnchorRight = 0.81f,
            AnchorTop = 0.175f,
            AnchorBottom = 0.505f,
            MouseFilter = MouseFilterEnum.Ignore
        };
        flipArchSlot.AddThemeConstantOverride("margin_left", 6);
        flipArchSlot.AddThemeConstantOverride("margin_top", 6);
        flipArchSlot.AddThemeConstantOverride("margin_right", 6);
        flipArchSlot.AddThemeConstantOverride("margin_bottom", 6);
        _roleFlipOverlay.AddChild(flipArchSlot);

        _roleFlipIcon = new TextureRect
        {
            Name = "RoleFlipBadgeIcon",
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
            TextureFilter = TextureFilterEnum.LinearWithMipmaps,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
            MouseFilter = MouseFilterEnum.Ignore
        };
        flipArchSlot.AddChild(_roleFlipIcon);

        // 하단 크림색 박스 슬롯 (직업명 + 설명 — 7종 전 직업 설명이 잘리지 않고 여유롭게 수납되도록 정렬)
        var flipCreamSlot = new VBoxContainer
        {
            Name = "RoleFlipCreamBoxSlot",
            AnchorLeft = 0.155f,
            AnchorRight = 0.845f,
            AnchorTop = 0.650f,
            AnchorBottom = 0.875f,
            Alignment = BoxContainer.AlignmentMode.Center,
            MouseFilter = MouseFilterEnum.Ignore
        };
        flipCreamSlot.AddThemeConstantOverride("separation", 1);
        _roleFlipOverlay.AddChild(flipCreamSlot);

        _roleFlipTitle = new Label
        {
            Text = string.Empty,
            HorizontalAlignment = HorizontalAlignment.Center,
            ClipText = true,
            MouseFilter = MouseFilterEnum.Ignore
        };
        _roleFlipTitle.AddThemeFontSizeOverride("font_size", 19);
        ThemeApplier.ApplyDisplayFontIfAvailable(_roleFlipTitle);
        flipCreamSlot.AddChild(_roleFlipTitle);

        _roleFlipDesc = new Label
        {
            Text = string.Empty,
            HorizontalAlignment = HorizontalAlignment.Center,
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            ClipText = true,
            SizeFlagsVertical = SizeFlags.ExpandFill,
            MouseFilter = MouseFilterEnum.Ignore
        };
        _roleFlipDesc.AddThemeFontSizeOverride("font_size", 10);
        flipCreamSlot.AddChild(_roleFlipDesc);

        // 3. 하단 컨트롤 바 (직업 카드 + 퀵 핑/채팅/음성 컨트롤 + 행동 버튼)
        var bottomPanel = new PanelContainer
        {
            Name = "BottomControlBar",
            CustomMinimumSize = new Vector2(0, 108)
        };
        AddChild(bottomPanel);

        var bottomRow = new HBoxContainer { Name = "BottomControlRow" };
        bottomRow.AddThemeConstantOverride("separation", 12);
        bottomPanel.AddChild(bottomRow);

        _myRoleCardStyle = new StyleBoxFlat
        {
            BgColor = new Color(0.06f, 0.16f, 0.28f, 0.92f),
            BorderColor = new Color(0.45f, 0.90f, 1.0f, 0.82f)
        };
        _myRoleCardStyle.SetBorderWidthAll(2);
        _myRoleCardStyle.SetCornerRadiusAll(10);
        _myRoleCardStyle.SetContentMarginAll(5f);

        _myRoleCardPanel = new PanelContainer
        {
            Name = "MyRoleCardPanel",
            CustomMinimumSize = new Vector2(262, 0)
        };
        _myRoleCardPanel.AddThemeStyleboxOverride("panel", _myRoleCardStyle);
        bottomRow.AddChild(_myRoleCardPanel);

        var roleCardBox = new HBoxContainer
        {
            Name = "MyRoleCardBox"
        };
        roleCardBox.AddThemeConstantOverride("separation", 8);
        _myRoleCardPanel.AddChild(roleCardBox);

        // 하단 내 직업 카드 좌측: 3:4 비율을 유지하는 미니 보드게임 카드 썸네일 (아치 창 안에 배지 정렬)
        _myRoleMiniCardBox = new Control
        {
            Name = "MyRoleMiniCardBox",
            CustomMinimumSize = new Vector2(56, 76),
            SizeFlagsVertical = SizeFlags.ShrinkCenter,
            MouseFilter = MouseFilterEnum.Ignore
        };
        roleCardBox.AddChild(_myRoleMiniCardBox);

        _myRoleCardFrameRect = new TextureRect
        {
            Name = "MyRoleCardFramePng",
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
            TextureFilter = TextureFilterEnum.LinearWithMipmaps,
            Visible = false,
            MouseFilter = MouseFilterEnum.Ignore
        };
        _myRoleMiniCardBox.AddChild(_myRoleCardFrameRect);
        _myRoleCardFrameRect.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);

        // 하단 미니 카드 상단 원형 메달 진영 엠블럼 (DisplayRole 기준)
        _myRoleMiniMedallion = new CardFactionMedallionNode
        {
            Name = "MyRoleMiniTopMedallion",
            AnchorLeft = 0.425f,
            AnchorRight = 0.575f,
            AnchorTop = 0.045f,
            AnchorBottom = 0.138f,
            Visible = false,
            MouseFilter = MouseFilterEnum.Ignore
        };
        _myRoleMiniCardBox.AddChild(_myRoleMiniMedallion);

        _myRoleIconRect = new TextureRect
        {
            Name = "MyRoleIcon",
            AnchorLeft = 0.18f,
            AnchorRight = 0.82f,
            AnchorTop = 0.17f,
            AnchorBottom = 0.52f,
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
            TextureFilter = TextureFilterEnum.LinearWithMipmaps,
            MouseFilter = MouseFilterEnum.Ignore
        };
        _myRoleMiniCardBox.AddChild(_myRoleIconRect);

        var roleInfoCol = new VBoxContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            Alignment = BoxContainer.AlignmentMode.Center
        };
        roleCardBox.AddChild(roleInfoCol);

        _myRoleNameLabel = new Label
        {
            Name = "MyRoleNameLabel",
            Text = "직업 배정 대기"
        };
        _myRoleNameLabel.AddThemeFontSizeOverride("font_size", 18);
        ThemeApplier.ApplyDisplayFontIfAvailable(_myRoleNameLabel);
        roleInfoCol.AddChild(_myRoleNameLabel);

        _myRoleDescLabel = new Label
        {
            Name = "MyRoleDescLabel",
            Text = string.Empty,
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            ClipText = true,
            CustomMinimumSize = new Vector2(170, 38)
        };
        _myRoleDescLabel.AddThemeFontSizeOverride("font_size", 12);
        roleInfoCol.AddChild(_myRoleDescLabel);

        var commCol = new VBoxContainer
        {
            Name = "CommunicationControlCol",
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            Alignment = BoxContainer.AlignmentMode.Center
        };
        commCol.AddThemeConstantOverride("separation", 4);
        bottomRow.AddChild(commCol);

        var pingRow = new HBoxContainer { Name = "QuickPingRow" };
        pingRow.AddThemeConstantOverride("separation", 5);
        commCol.AddChild(pingRow);

        var pingTypes = new[]
        {
            QuickPingType.Suspect,
            QuickPingType.Innocent,
            QuickPingType.Agree,
            QuickPingType.Question,
            QuickPingType.Laugh,
            QuickPingType.Clap
        };
        foreach (var pt in pingTypes)
        {
            var captured = pt;
            var btn = new Button
            {
                Name = $"BottomPingBtn_{captured}",
                Text = captured.GetDefaultLabel(),
                SizeFlagsHorizontal = SizeFlags.ExpandFill
            };
            btn.AddThemeFontSizeOverride("font_size", 13);
            btn.Pressed += () => OnQuickPingPressed(captured);
            pingRow.AddChild(btn);
            _pingButtons[captured] = btn;
        }

        var chatRow = new HBoxContainer { Name = "BottomChatRow" };
        chatRow.AddThemeConstantOverride("separation", 6);
        commCol.AddChild(chatRow);

        _chatInputEdit = new LineEdit
        {
            Name = "BottomChatInput",
            PlaceholderText = "채팅 입력...",
            SizeFlagsHorizontal = SizeFlags.ExpandFill
        };
        _chatInputEdit.TextSubmitted += _ => SubmitChat();
        chatRow.AddChild(_chatInputEdit);

        _chatSendButton = new Button
        {
            Name = "BottomChatSend",
            Text = "전송",
            CustomMinimumSize = new Vector2(68, 0)
        };
        _chatSendButton.Pressed += SubmitChat;
        chatRow.AddChild(_chatSendButton);

        // 하단 콤팩트 음성 채팅 컨트롤 바 (채널 배지 · 마이크 음소거 · PTT/VAD 모드 · 실시간 레벨 바)
        var voiceRow = new HBoxContainer { Name = "BottomVoiceStatusRow" };
        voiceRow.AddThemeConstantOverride("separation", 8);
        commCol.AddChild(voiceRow);

        _voiceChannelBadgeStyle = new StyleBoxFlat
        {
            BgColor = new Color(0.08f, 0.34f, 0.36f, 0.94f),
            BorderColor = new Color(0.24f, 0.95f, 0.80f, 0.95f)
        };
        _voiceChannelBadgeStyle.SetBorderWidthAll(2);
        _voiceChannelBadgeStyle.SetCornerRadiusAll(8);
        _voiceChannelBadgeStyle.SetContentMarginAll(2f);

        _voiceChannelBadgePanel = new PanelContainer
        {
            Name = "VoiceChannelBadge",
            CustomMinimumSize = new Vector2(124, 24)
        };
        _voiceChannelBadgePanel.AddThemeStyleboxOverride("panel", _voiceChannelBadgeStyle);
        voiceRow.AddChild(_voiceChannelBadgePanel);

        _voiceChannelBadgeLabel = new Label
        {
            Text = "🎙️ 전체 음성",
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        _voiceChannelBadgeLabel.AddThemeFontSizeOverride("font_size", 12);
        _voiceChannelBadgeLabel.AddThemeColorOverride("font_color", Colors.White);
        _voiceChannelBadgePanel.AddChild(_voiceChannelBadgeLabel);

        _micMuteButton = new Button
        {
            Name = "MicMuteToggleButton",
            Text = "🎙️ 마이크 ON",
            CustomMinimumSize = new Vector2(108, 24)
        };
        _micMuteButton.AddThemeFontSizeOverride("font_size", 12);
        _micMuteButton.Pressed += OnMicMuteTogglePressed;
        voiceRow.AddChild(_micMuteButton);

        _voiceModeLabel = new Label
        {
            Name = "VoiceInputModeLabel",
            Text = "PTT [V]",
            VerticalAlignment = VerticalAlignment.Center
        };
        _voiceModeLabel.AddThemeFontSizeOverride("font_size", 12);
        _voiceModeLabel.AddThemeColorOverride("font_color", new Color(0.84f, 0.94f, 1.0f, 0.92f));
        voiceRow.AddChild(_voiceModeLabel);

        _voiceLevelBar = new ProgressBar
        {
            Name = "VoiceInputLevelBar",
            MinValue = 0,
            MaxValue = 100,
            Value = 0,
            ShowPercentage = false,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            CustomMinimumSize = new Vector2(80, 12),
            SizeFlagsVertical = SizeFlags.ShrinkCenter
        };
        voiceRow.AddChild(_voiceLevelBar);

        var actionCol = new VBoxContainer
        {
            Name = "ActionRightCol",
            CustomMinimumSize = new Vector2(180, 0),
            Alignment = BoxContainer.AlignmentMode.Center
        };
        actionCol.AddThemeConstantOverride("separation", 5);
        bottomRow.AddChild(actionCol);

        _actionStatusLabel = new Label
        {
            Name = "ActionStatusLabel",
            Text = string.Empty,
            HorizontalAlignment = HorizontalAlignment.Center,
            AutowrapMode = TextServer.AutowrapMode.WordSmart
        };
        _actionStatusLabel.AddThemeFontSizeOverride("font_size", 13);
        actionCol.AddChild(_actionStatusLabel);

        _earlyVoteSkipButton = new Button
        {
            Name = "EarlyVoteSkipButton",
            Text = "투표 바로 시작 (0/3)",
            Visible = false,
            CustomMinimumSize = new Vector2(0, 38)
        };
        _earlyVoteSkipButton.AddThemeFontSizeOverride("font_size", 13);
        _earlyVoteSkipButton.Pressed += OnEarlyVoteSkipPressed;
        actionCol.AddChild(_earlyVoteSkipButton);

        _skipVoteButton = new Button
        {
            Name = "SkipVoteButton",
            Text = "기권 (Skip)",
            Visible = false,
            CustomMinimumSize = new Vector2(0, 38)
        };
        _skipVoteButton.Pressed += OnSkipVotePressed;
        actionCol.AddChild(_skipVoteButton);
    }

    private void HandleMatchReset()
    {
        _localAssignment = null;
        _roleFlipPlayedForMatch = false;
        _hasSubmittedInPhase = false;
        _selectedTargetInPhase = null;
        _selectedPingTargetId = null;

        _bannerTween?.Kill();
        _phaseBannerPanel.Visible = false;
        _toastTween?.Kill();
        _eventToastPanel.Visible = false;
        _roleFlipTween?.Kill();
        _roleFlipOverlay.Visible = false;
        _arrowOverlay.ClearAllArrows();
        _popupOverlay.ClearTransientPopups();

        foreach (var seat in _seatNodes.Values)
        {
            seat.ResetAllVisualEffects();
        }
    }

    private void HandlePhaseChanged(PhaseSnapshot snapshot)
    {
        var previousPhase = _currentPhase.Phase;
        var phaseChanged = previousPhase != snapshot.Phase || _currentPhase.RoundNumber != snapshot.RoundNumber;
        _currentPhase = snapshot;

        if (phaseChanged)
        {
            _currentPhaseMaxSeconds = MathF.Max(1f, snapshot.RemainingSeconds);
            _hasSubmittedInPhase = false;
            _selectedTargetInPhase = null;
            _selectedPingTargetId = null;
            _arrowOverlay.ClearLocalTargetArrow();

            // 페이즈 전환 즉시 직전 페이즈의 말풍선·퀵 핑 팝업을 모두 정리한다 (Night->Day, DayVote->Result 등 잔여 겹침 원천 차단)
            _popupOverlay.ClearTransientPopups();

            if (snapshot.Phase != GamePhase.RoleAssign)
            {
                // 지연된 클라이언트가 RoleAssign→Night를 한꺼번에 수신하더라도 구 역할 카드가 밤 배너 위를 덮지 않게 즉시 정리
                _roleFlipTween?.Kill();
                _roleFlipOverlay.Visible = false;
            }

            if (snapshot.Phase == GamePhase.Lobby ||
                (snapshot.Phase == GamePhase.RoleAssign && snapshot.RoundNumber == 1))
            {
                _roleFlipPlayedForMatch = false;
                _arrowOverlay.ClearAllArrows();
                _toastTween?.Kill();
                _eventToastPanel.Visible = false;
                foreach (var seat in _seatNodes.Values)
                {
                    seat.ResetAllVisualEffects();
                }
            }
            else if (snapshot.Phase == GamePhase.Result)
            {
                // Result 진입 즉시 모든 좌석의 투표 득표 배지와 지목 화살표를 숨겨 공개 카드 뒤 비침을 차단
                _arrowOverlay.ClearAllArrows();
                foreach (var seat in _seatNodes.Values)
                {
                    seat.ClearVoteBadge();
                }
            }
            else if (snapshot.Phase == GamePhase.Night || snapshot.Phase == GamePhase.DayVote)
            {
                foreach (var seat in _seatNodes.Values)
                {
                    seat.ClearRevealAndVotes();
                }
            }

            // RoleAssign은 중앙 대형 직업 카드 플립이 주인공이므로 배너 중복 출력을 피한다.
            if (snapshot.Phase is GamePhase.Night or GamePhase.DayDiscussion or GamePhase.DayVote)
            {
                ShowPhaseTransitionBanner(snapshot);
            }
        }

        RefreshAll();
        TryPlayRoleAssignCardFlipIfReady();
    }

    private void HandleTimerUpdated(float remainingSeconds)
    {
        _currentPhase = _currentPhase with { RemainingSeconds = remainingSeconds };
        // 방어 보강: 인게임 페이즈 스냅샷 상태에서 HUD가 숨겨져 있다면 즉시 복구
        if (_securityBridge is not null &&
            _securityBridge.CurrentPhaseSnapshot.Phase != GamePhase.Lobby &&
            !Visible)
        {
            _currentPhase = _securityBridge.CurrentPhaseSnapshot;
            RefreshAll();
            return;
        }

        RefreshTimer();
    }

    private void HandleEarlyVoteSkipUpdated(EarlyVoteSkipSnapshot snapshot)
    {
        RefreshEarlyVoteSkipButton();
    }

    private void HandleVoiceSettingsUpdated(VoiceRoomSettings settings)
    {
        RefreshVoiceControls();
    }

    private void HandleHotMicCutoffStarted()
    {
        ShowEventToast("🎙️ 전체 음성 채널로 전환됨 (1초 보호)", new Color(0.28f, 0.94f, 0.80f, 1.0f), holdSeconds: 2.2f);
        RefreshVoiceControls();
    }

    private void HandlePeerSpeakingChanged(long peerId, bool isSpeaking, VoiceChannelKind channel)
    {
        if (_seatNodes.TryGetValue(peerId, out var seat))
        {
            seat.SetSpeakingState(isSpeaking, channel);
        }
    }

    private void HandleLocalMicStateUpdated(float level01, bool isTransmitting)
    {
        if (!_isUiBuilt)
        {
            return;
        }

        _voiceLevelBar.Value = Mathf.Clamp(level01 * 100f, 0f, 100f);
        _voiceLevelBar.Modulate = isTransmitting
            ? new Color(0.32f, 1.0f, 0.76f, 1.0f)
            : new Color(0.76f, 0.88f, 0.98f, 0.82f);
    }

    private void HandleLocalRoleAssigned(ClientRoleAssignment assignment)
    {
        _localAssignment = assignment;
        if (_securityBridge is not null && _securityBridge.CurrentPhaseSnapshot.Phase != GamePhase.Lobby)
        {
            _currentPhase = _securityBridge.CurrentPhaseSnapshot;
            if (!Visible)
            {
                Visible = true;
            }
        }

        RefreshRoleCard();
        RefreshSeatsInteraction();
        RefreshBottomCommunicationBar();
        RefreshVoiceControls();
        TryPlayRoleAssignCardFlipIfReady();
    }

    private void TryPlayRoleAssignCardFlipIfReady()
    {
        if (_roleFlipPlayedForMatch ||
            _localAssignment is null ||
            _currentPhase.Phase != GamePhase.RoleAssign)
        {
            return;
        }

        _roleFlipPlayedForMatch = true;
        PlayRoleAssignCardFlip(_localAssignment.DisplayRole);
    }

    private void HandlePrivateNightResult(PrivateNightResult result)
    {
        var targetName = result.TargetPlayerId.HasValue
            ? ResolvePlayerName(result.TargetPlayerId.Value)
            : "알 수 없음";

        if (result.Outcome == NightActionOutcome.Blocked)
        {
            ShowEventToast("🚫 [개별 결과] 행동이 방해받았습니다!", new Color(0.95f, 0.72f, 0.25f, 1.0f));
            return;
        }

        switch (result.DisplayRole)
        {
            case RoleId.Police:
                var faction = result.InvestigatedFaction == Faction.Predator ? "포식자 진영" : "시민 진영";
                var col = result.InvestigatedFaction == Faction.Predator
                    ? new Color(0.96f, 0.36f, 0.42f, 1.0f)
                    : new Color(0.42f, 0.88f, 1.0f, 1.0f);
                ShowEventToast($"🔍 [개별 조사] {targetName} → {faction}", col);
                break;

            case RoleId.Investigator:
                var visitText = result.TrackedVisitedPlayerId.HasValue
                    ? $"{ResolvePlayerName(result.TrackedVisitedPlayerId.Value)} 방문"
                    : "방문 없음";
                ShowEventToast($"🐾 [개별 추적] {targetName} → {visitText}", new Color(0.36f, 0.90f, 0.80f, 1.0f));
                break;

            case RoleId.Doctor:
                ShowEventToast(
                    result.SavedFromAttack
                        ? $"🛡️ [개별 방어] {targetName} 습격 방어 성공!"
                        : $"🛡️ [개별 방어] {targetName} 보호 완료",
                    new Color(0.42f, 0.92f, 0.62f, 1.0f));
                break;

            case RoleId.Mafia:
                var mafiaMsg = result.Outcome switch
                {
                    NightActionOutcome.Succeeded => $"🦈 [습격 성공] {targetName} 탈락!",
                    NightActionOutcome.Prevented => $"🛡️ [습격 저지] {targetName}이(가) 보호받았습니다.",
                    NightActionOutcome.NotSelected => "🦈 다른 범고래의 지목 대상이 최종 확정되었습니다.",
                    _ => "습격 미처리"
                };
                ShowEventToast(mafiaMsg, new Color(0.96f, 0.36f, 0.42f, 1.0f));
                break;

            case RoleId.Blocker:
                ShowEventToast($"🔒 [방해 완료] {targetName}의 밤 행동을 막았습니다.", new Color(0.84f, 0.56f, 0.98f, 1.0f));
                break;
        }
    }

    private void HandlePlayersUpdated(IReadOnlyList<LobbyPlayerInfo> players)
    {
        _players.Clear();
        _players.AddRange(players.OrderBy(p => p.PeerId));
        RebuildOrUpdateSeats();
        RefreshSeatsInteraction();
        RefreshBottomCommunicationBar();
        RefreshVoiceControls();
    }

    private void HandlePublicNightReport(PublicNightReport report)
    {
        if (report.DeadPlayerIds.Count > 0)
        {
            PlayScreenShake(8.5f);
            var deadNames = string.Join(", ", report.DeadPlayerIds.Select(ResolvePlayerName));
            ShowEventToast($"☠️ 간밤에 {deadNames} 탈락!", new Color(0.96f, 0.32f, 0.38f, 1.0f));
        }
        else
        {
            ShowEventToast("✨ 간밤에 아무도 탈락하지 않았습니다!", new Color(0.45f, 0.92f, 0.68f, 1.0f));
        }
    }

    private void HandleLiveDayVoteTallyUpdated(IReadOnlyDictionary<long, int> liveCounts, int skipCount)
    {
        if (_currentPhase.Phase != GamePhase.DayVote)
        {
            return;
        }

        foreach (var (peerId, seat) in _seatNodes)
        {
            var votes = liveCounts.TryGetValue(peerId, out var c) ? c : 0;
            seat.SetVoteCount(votes);
        }

        if (skipCount > 0)
        {
            _skipVoteButton.Text = _hasSubmittedInPhase && !_selectedTargetInPhase.HasValue
                ? $"기권됨 ({skipCount}표)"
                : $"기권 ({skipCount}표)";
        }
    }

    private void HandlePublicDayVoteReport(PublicDayVoteReport report)
    {
        if (_currentPhase.Phase != GamePhase.Result)
        {
            foreach (var (peerId, seat) in _seatNodes)
            {
                var votes = report.VoteCounts.TryGetValue(peerId, out var count) ? count : 0;
                seat.SetVoteCount(votes);
            }
        }

        if (report.EliminatedPlayerId.HasValue)
        {
            PlayScreenShake(9.0f);
            ShowEventToast($"⚖️ {ResolvePlayerName(report.EliminatedPlayerId.Value)} 투표 처형!", new Color(0.96f, 0.34f, 0.36f, 1.0f));
        }
        else if (report.IsTie)
        {
            ShowEventToast("⚖️ 동률 부결! 아무도 탈락하지 않았습니다.", new Color(1.0f, 0.84f, 0.32f, 1.0f));
        }
        else if (report.IsSkipped)
        {
            ShowEventToast("⚖️ 기권 우세로 처형 없이 넘어갑니다.", new Color(0.75f, 0.90f, 1.0f, 1.0f));
        }
    }

    private void HandleGameResult(GameResultReport report)
    {
        _arrowOverlay.ClearAllArrows();
        _popupOverlay.ClearTransientPopups();
        foreach (var seat in _seatNodes.Values)
        {
            seat.ClearVoteBadge();
        }

        var title = report.Outcome switch
        {
            GameOutcome.CitizenWin => "🏆 시민 진영 승리!",
            GameOutcome.PredatorWin => "🦈 포식자 진영 승리!",
            _ => "⚖️ 무승부"
        };
        var sub = $"생존 시민 {report.AliveCitizenCount}명 · 생존 포식자 {report.AlivePredatorCount}명";
        ShowEventToast($"{title} ({sub})", new Color(1.0f, 0.84f, 0.30f, 1.0f), holdSeconds: 5.5f);
        ShowBannerText(title, sub, holdSeconds: 1.4f);
        PlayScreenShake(6.5f);

        // 테이블 위 모든 물범의 실제 직업(TrueRole) 카드를 순차 플립 공개
        var delayIndex = 0;
        foreach (var revealed in report.RevealedRoles)
        {
            if (!_seatNodes.TryGetValue(revealed.PlayerId, out var seat))
            {
                continue;
            }

            var trueCfg = _themeManager?.GetRoleConfig(revealed.TrueRole);
            var displayCfg = _themeManager?.GetRoleConfig(revealed.DisplayRole);
            var trueName = trueCfg is not null && !string.IsNullOrWhiteSpace(trueCfg.DisplayName)
                ? trueCfg.DisplayName
                : revealed.TrueRole.ToString();
            var displayName = displayCfg is not null && !string.IsNullOrWhiteSpace(displayCfg.DisplayName)
                ? displayCfg.DisplayName
                : revealed.DisplayRole.ToString();

            seat.PlayRoleRevealFlip(
                revealed,
                trueName,
                displayName,
                trueCfg?.IconTexture,
                delaySeconds: delayIndex * 0.20f);
            delayIndex++;
        }
    }

    private void HandleChatMessageReceived(ChatMessagePacket packet)
    {
        if (_seatNodes.ContainsKey(packet.SenderPeerId))
        {
            _popupOverlay.ShowSpeechBubble(packet.SenderPeerId, packet.Channel, packet.Message);
        }
    }

    private void HandleQuickPingReceived(QuickPingPacket packet)
    {
        if (_seatNodes.ContainsKey(packet.SenderPeerId))
        {
            var targetName = packet.TargetPlayerId.HasValue
                ? ResolvePlayerName(packet.TargetPlayerId.Value)
                : null;
            _popupOverlay.ShowQuickPingPopup(packet.SenderPeerId, packet.PingType, targetName, packet.IsFromSpectator);
        }

        if (packet.TargetPlayerId.HasValue && !packet.IsFromSpectator)
        {
            var arrowColor = packet.PingType switch
            {
                QuickPingType.Suspect => new Color(0.98f, 0.24f, 0.28f, 1.0f),
                QuickPingType.Innocent => new Color(0.32f, 0.92f, 0.68f, 1.0f),
                QuickPingType.Agree => new Color(0.42f, 0.85f, 1.0f, 1.0f),
                _ => new Color(1.0f, 0.84f, 0.30f, 1.0f)
            };
            var width = packet.PingType == QuickPingType.Suspect ? 6.0f : 4.2f;
            var duration = packet.PingType == QuickPingType.Suspect ? 1.8f : 1.4f;
            _arrowOverlay.AddTemporaryArrow(packet.SenderPeerId, packet.TargetPlayerId.Value, arrowColor, duration, width);
        }

        if (packet.PingType == QuickPingType.Suspect)
        {
            PlayScreenShake(8.5f);
        }
    }

    private void HandleSessionDisconnected()
    {
        HandleMatchReset();
        _players.Clear();
        _currentPhase = new PhaseSnapshot(GamePhase.Lobby, 0, 0f);
        RefreshAll();
    }

    private void HandleThemeChanged(ThemeData theme)
    {
        _tableCenter.ApplyTheme(theme);
        RebuildOrUpdateSeats();
        RefreshRoleCard();
        ApplyThemeAccents(theme);
    }

    private void RefreshAll()
    {
        Visible = _currentPhase.Phase != GamePhase.Lobby;
        RefreshHeader();
        RefreshTimer();
        _tableCenter.UpdateCenterText(_currentPhase.Phase, _currentPhase.RoundNumber);
        RefreshRoleCard();
        RebuildOrUpdateSeats();
        RefreshSeatsInteraction();
        RefreshBottomCommunicationBar();
        RefreshVoiceControls();
        RefreshFeedToggleButton();
        ApplyThemeAccents(_themeManager?.CurrentTheme);
    }

    private void RefreshHeader()
    {
        _roundLabel.Text = _currentPhase.RoundNumber > 0 ? $"ROUND {_currentPhase.RoundNumber}" : "MATCH";
        _phaseBadgeLabel.Text = _currentPhase.Phase switch
        {
            GamePhase.RoleAssign => "🎭 역할 배정",
            GamePhase.Night => "🌙 밤 — 능력 사용",
            GamePhase.DayDiscussion => "☀️ 낮 토론",
            GamePhase.DayVote => "⚖️ 낮 투표",
            GamePhase.Result => "🏁 게임 결과",
            _ => "로비"
        };

        var isHost = _securityBridge is not null && _securityBridge.IsHostAuthority;
        _hostSkipDiscussionButton.Visible = isHost && _currentPhase.Phase == GamePhase.DayDiscussion;
        _hostReturnLobbyButton.Visible = isHost && _currentPhase.Phase == GamePhase.Result;
    }

    private void RefreshFeedToggleButton()
    {
        if (!_isUiBuilt)
        {
            return;
        }

        if (_feedDrawerOpen)
        {
            _toggleFeedButton.Text = "피드 닫기";
            _toggleFeedButton.Modulate = Colors.White;
        }
        else if (_unreadFeedCount > 0)
        {
            _toggleFeedButton.Text = $"피드 ({_unreadFeedCount})";
            _toggleFeedButton.Modulate = new Color(1.0f, 0.90f, 0.45f, 1.0f);
        }
        else
        {
            _toggleFeedButton.Text = "피드";
            _toggleFeedButton.Modulate = Colors.White;
        }
    }

    private void RefreshTimer()
    {
        var remaining = MathF.Max(0f, _currentPhase.RemainingSeconds);
        _timerValueLabel.Text = MatchTimerConfig.FormatClock(remaining);

        var isUrgent = _currentPhase.Phase is GamePhase.Night or GamePhase.DayDiscussion or GamePhase.DayVote &&
                       remaining > 0f && remaining <= 10.0f;
        _timerValueLabel.AddThemeColorOverride(
            "font_color",
            isUrgent ? new Color(1.0f, 0.36f, 0.36f, 1.0f) : Colors.White);

        var ratio = _currentPhaseMaxSeconds > 0.01f
            ? Mathf.Clamp(remaining / _currentPhaseMaxSeconds, 0f, 1f) * 100f
            : 0f;
        _timerBar.Value = ratio;
    }

    private void RefreshRoleCard()
    {
        if (_localAssignment is null)
        {
            _myRoleNameLabel.Text = "직업 배정 대기";
            _myRoleDescLabel.Text = string.Empty;
            _myRoleIconRect.Texture = null;
            _myRoleCardFrameRect.Texture = null;
            _myRoleCardFrameRect.Visible = false;
            _myRoleMiniMedallion.Visible = false;
            return;
        }

        // 진행 중에는 반드시 DisplayRole만 참조한다 (TrueRole 은닉 불변 조건 준수)
        var displayRole = _localAssignment.DisplayRole;
        var cfg = _themeManager?.GetRoleConfig(displayRole);
        _myRoleIconRect.Texture = cfg?.IconTexture;
        _myRoleNameLabel.Text = cfg is not null && !string.IsNullOrWhiteSpace(cfg.DisplayName)
            ? cfg.DisplayName
            : displayRole.ToString();
        _myRoleDescLabel.Text = cfg?.Description ?? string.Empty;
        _myRoleDescLabel.TooltipText = _myRoleDescLabel.Text;

        var framePng = ArtTextureLoader.LoadCardFrameForRole(displayRole);
        TableSeatNode.ApplyRoleCardFallbackColors(_myRoleCardStyle, displayRole);
        if (framePng is not null)
        {
            _myRoleCardFrameRect.Texture = framePng;
            _myRoleCardFrameRect.Visible = true;
            _myRoleMiniMedallion.SetRole(displayRole);
            _myRoleMiniMedallion.Visible = true;
            _myRoleIconRect.AnchorLeft = 0.18f;
            _myRoleIconRect.AnchorRight = 0.82f;
            _myRoleIconRect.AnchorTop = 0.17f;
            _myRoleIconRect.AnchorBottom = 0.52f;
        }
        else
        {
            _myRoleCardFrameRect.Texture = null;
            _myRoleCardFrameRect.Visible = false;
            _myRoleMiniMedallion.Visible = false;
            _myRoleIconRect.AnchorLeft = 0.0f;
            _myRoleIconRect.AnchorRight = 1.0f;
            _myRoleIconRect.AnchorTop = 0.0f;
            _myRoleIconRect.AnchorBottom = 1.0f;
        }
    }

    private void RebuildOrUpdateSeats()
    {
        var activeIds = _players.Select(p => p.PeerId).ToHashSet();
        foreach (var existingId in _seatNodes.Keys.Where(id => !activeIds.Contains(id)).ToArray())
        {
            _seatNodes[existingId].QueueFree();
            _seatNodes.Remove(existingId);
        }

        _popupOverlay.RemoveUnusedPeers(activeIds);

        var localPeerId = _securityBridge?.LocalPeerId ?? 0L;
        var theme = _themeManager?.CurrentTheme;

        for (var i = 0; i < _players.Count; i++)
        {
            var info = _players[i];
            if (!_seatNodes.TryGetValue(info.PeerId, out var seat))
            {
                seat = new TableSeatNode { Name = $"Seat_{info.PeerId}" };
                seat.OnSeatClicked += HandleSeatClicked;
                _seatsLayer.AddChild(seat);
                _seatNodes[info.PeerId] = seat;
            }

            var skinTex = _themeManager?.GetSkinDefinition(info.SkinId)?.SpriteTexture
                ?? ArtTextureLoader.LoadSkinTexture(info.SkinId);
            seat.Configure(info, i, info.PeerId == localPeerId, skinTex, theme);
        }

        LayoutSeatsAroundTable();
    }

    private void LayoutSeatsAroundTable()
    {
        var stageSize = _seatsLayer.Size;
        if (stageSize.X < 100f || stageSize.Y < 100f || _players.Count == 0)
        {
            return;
        }

        var center = stageSize * 0.5f + new Vector2(0f, 4f);
        var radiusX = Mathf.Max(140f, stageSize.X * 0.44f - TableSeatNode.SeatWidth * 0.52f);
        var radiusY = Mathf.Max(100f, stageSize.Y * 0.46f - TableSeatNode.SeatHeight * 0.52f);

        for (var i = 0; i < _players.Count; i++)
        {
            if (!_seatNodes.TryGetValue(_players[i].PeerId, out var seat))
            {
                continue;
            }

            var angle = -Mathf.Pi * 0.5f + i * Mathf.Tau / _players.Count;
            var seatCenter = new Vector2(
                center.X + Mathf.Cos(angle) * radiusX,
                center.Y + Mathf.Sin(angle) * radiusY);

            seat.Position = new Vector2(
                seatCenter.X - TableSeatNode.SeatWidth * 0.5f,
                seatCenter.Y - TableSeatNode.SeatHeight * 0.5f);

            // 테이블 중심보다 우측에 배치된 좌석의 물범 스프라이트만 좌우 반전(FlipH)해 전원 테이블 중앙을 마주 보게 정렬
            seat.SetFacingDirection(seatCenter.X > center.X + 6f);
        }

        _popupOverlay.RelayoutVisiblePopups();
        _arrowOverlay.QueueRedraw();
    }

    private TablePopupOverlayNode.LayoutSnapshot BuildPopupLayoutSnapshot()
    {
        var (tableCenter, rx, ry) = _tableCenter.GetTableEllipseMetrics();
        var stageBounds = new Rect2(Vector2.Zero, _seatsLayer.Size);
        var centers = new Dictionary<long, Vector2>(_seatNodes.Count);
        var bounds = new Dictionary<long, Rect2>(_seatNodes.Count);

        foreach (var (peerId, seat) in _seatNodes)
        {
            centers[peerId] = seat.SeatCenterInParent;
            bounds[peerId] = seat.GetOccupiedBoundsInParent();
        }

        return new TablePopupOverlayNode.LayoutSnapshot(tableCenter, rx, ry, stageBounds, centers, bounds);
    }

    private Vector2? ResolveSeatAvatarCenter(long peerId)
    {
        return _seatNodes.TryGetValue(peerId, out var seat)
            ? seat.SeatAvatarCenterInParent
            : null;
    }

    private void RefreshSeatsInteraction()
    {
        var localPeerId = _securityBridge?.LocalPeerId ?? 0L;
        var localAlive = IsLocalPlayerAlive(localPeerId);
        var displayRole = _localAssignment?.DisplayRole;

        var canNightAct =
            _currentPhase.Phase == GamePhase.Night &&
            localAlive &&
            displayRole.HasValue &&
            displayRole.Value.HasNightAction();

        var canDayVote = _currentPhase.Phase == GamePhase.DayVote && localAlive;
        var canSelectPingTarget =
            (_currentPhase.Phase == GamePhase.DayDiscussion || _currentPhase.Phase == GamePhase.DayVote) && localAlive;

        foreach (var player in _players)
        {
            if (!_seatNodes.TryGetValue(player.PeerId, out var seat))
            {
                continue;
            }

            var canClick = false;
            if (canNightAct)
            {
                canClick = player.IsAlive &&
                           (player.PeerId != localPeerId || (displayRole.HasValue && displayRole.Value.CanTargetSelf()));
            }
            else if (canDayVote)
            {
                canClick = player.IsAlive && player.PeerId != localPeerId;
            }
            else if (canSelectPingTarget)
            {
                canClick = player.PeerId != localPeerId;
            }

            var isActionSelected = _hasSubmittedInPhase && _selectedTargetInPhase == player.PeerId;
            var isPingSelected = _currentPhase.Phase == GamePhase.DayDiscussion && _selectedPingTargetId == player.PeerId;
            seat.SetInteractionState(canClick, isActionSelected, isPingSelected);
        }

        // 로컬 플레이어 본인 지목 화살표(밝은 유빙 위에서도 시인성이 높은 채도 + TableArrowOverlayNode 어두운 외곽선)
        if (_hasSubmittedInPhase && _selectedTargetInPhase.HasValue && localPeerId > 0)
        {
            var arrowColor = _currentPhase.Phase == GamePhase.Night
                ? new Color(0.14f, 0.86f, 1.00f, 1.0f)
                : new Color(1.00f, 0.64f, 0.14f, 1.0f);
            _arrowOverlay.SetLocalTargetArrow(localPeerId, _selectedTargetInPhase.Value, arrowColor);
        }
        else
        {
            _arrowOverlay.ClearLocalTargetArrow();
        }

        // Result 페이즈에서는 상단 12시 좌석의 세로 보드게임 공개 카드 공간을 넓히기 위해 상단 가이드 필을 숨긴다.
        _guidePillPanel.Visible = _currentPhase.Phase != GamePhase.Result;
        _guidePillLabel.Text = BuildGuideText(localAlive, displayRole, canNightAct, canDayVote);

        _skipVoteButton.Visible = _currentPhase.Phase == GamePhase.DayVote;
        _skipVoteButton.Disabled = !canDayVote;
        _skipVoteButton.Text = _hasSubmittedInPhase && !_selectedTargetInPhase.HasValue && canDayVote
            ? "기권 (선택됨)"
            : "기권 (Skip)";

        RefreshEarlyVoteSkipButton();
        RefreshActionStatusText();
    }

    private void RefreshEarlyVoteSkipButton()
    {
        var isDiscussion = _currentPhase.Phase == GamePhase.DayDiscussion;
        _earlyVoteSkipButton.Visible = isDiscussion;
        if (!isDiscussion)
        {
            return;
        }

        var localPeerId = _securityBridge?.LocalPeerId ?? 0L;
        var localAlive = IsLocalPlayerAlive(localPeerId);
        var aliveCount = _players.Count(p => p.IsAlive);
        var skip = _securityBridge?.CurrentEarlyVoteSkip ?? EarlyVoteSkipSnapshot.Empty(aliveCount);
        var required = skip.AliveCount > 0 ? skip.RequiredCount : EarlyVoteSkipPolicy.GetRequiredMajorityCount(aliveCount);
        var isAgreed = localAlive && skip.AgreedPlayerIds.Contains(localPeerId);

        _earlyVoteSkipButton.Disabled = !localAlive;
        if (!localAlive)
        {
            _earlyVoteSkipButton.Text = $"투표 바로 시작 ({skip.AgreedCount}/{required})";
            _earlyVoteSkipButton.Modulate = new Color(0.75f, 0.78f, 0.84f, 0.72f);
        }
        else if (isAgreed)
        {
            _earlyVoteSkipButton.Text = $"✓ 투표 동의 ({skip.AgreedCount}/{required})";
            _earlyVoteSkipButton.Modulate = new Color(0.55f, 1.0f, 0.74f, 1.0f);
        }
        else
        {
            _earlyVoteSkipButton.Text = $"투표 바로 시작 ({skip.AgreedCount}/{required})";
            _earlyVoteSkipButton.Modulate = new Color(1.0f, 0.94f, 0.56f, 1.0f);
        }
    }

    private void RefreshBottomCommunicationBar()
    {
        var localPeerId = _securityBridge?.LocalPeerId ?? 0L;
        var connected = _securityBridge is not null && _securityBridge.HasActiveMultiplayerPeer;
        var localAlive = IsLocalPlayerAlive(localPeerId);
        var isPredatorDisplay = _localAssignment?.DisplayRole is RoleId.Mafia or RoleId.Blocker;

        bool canChat;
        string placeholder;

        if (!connected)
        {
            canChat = false;
            placeholder = "연결 대기 중...";
        }
        else if (_currentPhase.Phase is GamePhase.Lobby or GamePhase.Result)
        {
            canChat = true;
            placeholder = "전체 채팅 입력...";
        }
        else if (!localAlive)
        {
            canChat = true;
            placeholder = "👻 [관전] 탈락자 전용 채팅...";
        }
        else if (_currentPhase.Phase == GamePhase.Night)
        {
            canChat = isPredatorDisplay;
            placeholder = isPredatorDisplay
                ? "🔒 [포식자 밀담] 포식자 전용 채팅..."
                : "🌙 밤에는 전체 채팅 불가";
        }
        else if (_currentPhase.Phase is GamePhase.DayDiscussion or GamePhase.DayVote)
        {
            canChat = true;
            placeholder = "☀️ 전체 토론 채팅 입력...";
        }
        else
        {
            canChat = false;
            placeholder = "역할 확인 중...";
        }

        _chatInputEdit.Editable = canChat;
        _chatInputEdit.PlaceholderText = placeholder;
        _chatSendButton.Disabled = !canChat;

        foreach (var (pingType, btn) in _pingButtons)
        {
            var allowPing = connected && (
                _currentPhase.Phase is GamePhase.Lobby or GamePhase.Result ||
                (!localAlive && pingType.IsReactionOnly()) ||
                (localAlive && _currentPhase.Phase == GamePhase.Night && pingType.IsReactionOnly()) ||
                (localAlive && _currentPhase.Phase is GamePhase.DayDiscussion or GamePhase.DayVote)
            );
            btn.Disabled = !allowPing;
        }
    }

    private void HandleSeatClicked(long targetPeerId)
    {
        if (_securityBridge is null)
        {
            return;
        }

        if (_currentPhase.Phase == GamePhase.Night)
        {
            SelectLocalNightTarget(targetPeerId);
            _audioManager?.PlayNightTargetSelect();
            _securityBridge.RequestSubmitNightAction(targetPeerId);
        }
        else if (_currentPhase.Phase == GamePhase.DayVote)
        {
            SelectLocalDayVoteTarget(targetPeerId);
            _audioManager?.PlayVoteSubmit();
            _securityBridge.RequestSubmitDayVote(targetPeerId);
        }
        else if (_currentPhase.Phase == GamePhase.DayDiscussion)
        {
            _audioManager?.PlayUiClick();
            _selectedPingTargetId = _selectedPingTargetId == targetPeerId ? null : targetPeerId;
            RefreshSeatsInteraction();
        }
    }

    /// <summary>
    /// 자동 테스트 또는 키보드 단축 입력에서도 좌석 클릭과 동일한 로컬 선택 화살표·발광 링을 반영하기 위한 뷰 헬퍼.
    /// </summary>
    public void SelectLocalNightTarget(long targetPeerId)
    {
        _hasSubmittedInPhase = true;
        _selectedTargetInPhase = targetPeerId;
        RefreshSeatsInteraction();
    }

    public void SelectLocalDayVoteTarget(long? targetPeerId)
    {
        _hasSubmittedInPhase = true;
        _selectedTargetInPhase = targetPeerId;
        _selectedPingTargetId = targetPeerId;
        RefreshSeatsInteraction();
    }

    private void OnMicMuteTogglePressed()
    {
        if (_voiceManager is null || _settings is null)
        {
            return;
        }

        _audioManager?.PlayUiClick();
        _voiceManager.SetLocalMicMuted(!_settings.LocalMicMuted);
        RefreshVoiceControls();
    }

    private void RefreshVoiceControls()
    {
        if (!_isUiBuilt)
        {
            return;
        }

        var channel = _voiceManager?.GetLocalOutgoingChannel() ?? VoiceChannelKind.Public;
        switch (channel)
        {
            case VoiceChannelKind.PredatorNightWhisper:
                _voiceChannelBadgeLabel.Text = "🔴 포식자 밀담";
                _voiceChannelBadgeStyle.BgColor = new Color(0.48f, 0.10f, 0.14f, 0.95f);
                _voiceChannelBadgeStyle.BorderColor = new Color(1.00f, 0.30f, 0.36f, 1.0f);
                break;
            case VoiceChannelKind.SpectatorOnly:
                _voiceChannelBadgeLabel.Text = "👻 관전자 음성";
                _voiceChannelBadgeStyle.BgColor = new Color(0.28f, 0.20f, 0.44f, 0.95f);
                _voiceChannelBadgeStyle.BorderColor = new Color(0.76f, 0.62f, 1.00f, 1.0f);
                break;
            case VoiceChannelKind.Muted:
                _voiceChannelBadgeLabel.Text = "🔇 밤 침묵";
                _voiceChannelBadgeStyle.BgColor = new Color(0.14f, 0.18f, 0.26f, 0.92f);
                _voiceChannelBadgeStyle.BorderColor = new Color(0.55f, 0.64f, 0.76f, 0.75f);
                break;
            default:
                _voiceChannelBadgeLabel.Text = "🎙️ 전체 음성";
                _voiceChannelBadgeStyle.BgColor = new Color(0.08f, 0.34f, 0.36f, 0.95f);
                _voiceChannelBadgeStyle.BorderColor = new Color(0.22f, 0.95f, 0.78f, 1.0f);
                break;
        }

        var micMuted = _settings?.LocalMicMuted ?? false;
        _micMuteButton.Text = micMuted ? "🔇 음소거됨" : "🎙️ 마이크 ON";
        _micMuteButton.Modulate = micMuted
            ? new Color(1.0f, 0.54f, 0.56f, 1.0f)
            : new Color(0.78f, 1.0f, 0.88f, 1.0f);

        var usePtt = _settings?.VoiceUsePushToTalk ?? true;
        _voiceModeLabel.Text = usePtt ? "PTT [V]" : "자유발화(VAD)";
    }

    private void OnEarlyVoteSkipPressed()
    {
        if (_securityBridge is null || _currentPhase.Phase != GamePhase.DayDiscussion)
        {
            return;
        }

        var localPeerId = _securityBridge.LocalPeerId;
        if (!IsLocalPlayerAlive(localPeerId))
        {
            return;
        }

        var alreadyAgreed = _securityBridge.CurrentEarlyVoteSkip.AgreedPlayerIds.Contains(localPeerId);
        _audioManager?.PlayUiClick();
        _securityBridge.RequestSetEarlyVoteSkip(!alreadyAgreed);
    }

    private void OnSkipVotePressed()
    {
        if (_securityBridge is null)
        {
            return;
        }

        SelectLocalDayVoteTarget(null);
        _audioManager?.PlayVoteSubmit();
        _securityBridge.RequestSubmitDayVote(null);
    }

    private void OnQuickPingPressed(QuickPingType pingType)
    {
        if (_securityBridge is null)
        {
            return;
        }

        long? target = pingType.IsReactionOnly() ? null : _selectedPingTargetId;
        _securityBridge.RequestSendQuickPing(pingType, target);
    }

    private void SubmitChat()
    {
        if (_securityBridge is null || string.IsNullOrWhiteSpace(_chatInputEdit.Text))
        {
            return;
        }

        _securityBridge.RequestSendChatMessage(_chatInputEdit.Text);
        _chatInputEdit.Clear();
    }

    private void ShowPhaseTransitionBanner(PhaseSnapshot snapshot)
    {
        var (title, subtitle) = snapshot.Phase switch
        {
            GamePhase.RoleAssign => ($"ROUND {snapshot.RoundNumber} 시작", "당신의 물범 직업을 확인하세요"),
            GamePhase.Night => ($"🌙 ROUND {snapshot.RoundNumber} — 밤", "어둠 속에서 능력을 사용하세요"),
            GamePhase.DayDiscussion => ($"☀️ ROUND {snapshot.RoundNumber} — 낮 토론", "말풍선과 핑으로 포식자를 추리하세요"),
            GamePhase.DayVote => ($"⚖️ ROUND {snapshot.RoundNumber} — 처형 투표", "의심되는 물범을 클릭해 투표하세요"),
            _ => (string.Empty, string.Empty)
        };

        if (!string.IsNullOrEmpty(title))
        {
            // 1.2초만 표시 후 부드럽게 사라져 테이블 중앙을 항상 열어둔다.
            ShowBannerText(title, subtitle, holdSeconds: 1.15f);
        }
    }

    private void ShowBannerText(string title, string subtitle, float holdSeconds)
    {
        _phaseBannerTitle.Text = title;
        _phaseBannerSubtitle.Text = subtitle;
        _phaseBannerPanel.Visible = true;
        _phaseBannerPanel.MouseFilter = MouseFilterEnum.Ignore;
        _phaseBannerPanel.Modulate = new Color(1f, 1f, 1f, 0f);
        _phaseBannerPanel.Scale = new Vector2(0.86f, 0.86f);

        _bannerTween?.Kill();
        if (!IsInsideTree())
        {
            _phaseBannerPanel.Visible = false;
            return;
        }

        _bannerTween = CreateTween();
        _bannerTween.SetEase(Tween.EaseType.Out).SetTrans(Tween.TransitionType.Back);
        _bannerTween.TweenProperty(_phaseBannerPanel, "scale", Vector2.One, 0.20f);
        _bannerTween.Parallel().TweenProperty(_phaseBannerPanel, "modulate:a", 1.0f, 0.16f);
        _bannerTween.TweenInterval(holdSeconds);
        _bannerTween.TweenProperty(_phaseBannerPanel, "modulate:a", 0.0f, 0.24f);
        _bannerTween.TweenCallback(Callable.From(() => _phaseBannerPanel.Visible = false));
    }

    private void ShowEventToast(string text, Color borderColor, float holdSeconds = 4.2f)
    {
        _eventToastLabel.Text = text;
        _eventToastStyle.BorderColor = borderColor;
        _eventToastPanel.Visible = true;
        _eventToastPanel.Modulate = new Color(1f, 1f, 1f, 0f);

        _toastTween?.Kill();
        if (!IsInsideTree())
        {
            return;
        }

        _toastTween = CreateTween();
        _toastTween.TweenProperty(_eventToastPanel, "modulate:a", 1.0f, 0.18f);
        _toastTween.TweenInterval(holdSeconds);
        _toastTween.TweenProperty(_eventToastPanel, "modulate:a", 0.0f, 0.35f);
        _toastTween.TweenCallback(Callable.From(() => _eventToastPanel.Visible = false));
    }

    private void PlayRoleAssignCardFlip(RoleId displayRole)
    {
        var cfg = _themeManager?.GetRoleConfig(displayRole);
        _roleFlipIcon.Texture = cfg?.IconTexture;
        _roleFlipTitle.Text = cfg is not null && !string.IsNullOrWhiteSpace(cfg.DisplayName)
            ? cfg.DisplayName
            : displayRole.ToString();
        _roleFlipDesc.Text = cfg?.Description ?? string.Empty;

        var framePng = ArtTextureLoader.LoadCardFrameForRole(displayRole);
        if (framePng is not null)
        {
            _roleFlipFrameRect.Texture = framePng;
            _roleFlipFrameRect.Visible = true;
            _roleFlipMedallion.SetRole(displayRole);
            _roleFlipMedallion.Visible = true;
            _roleFlipFallbackBg.Visible = false;
            TableSeatNode.ApplyCreamBoxInk(_roleFlipTitle, _roleFlipDesc, displayRole);
        }
        else
        {
            _roleFlipFrameRect.Texture = null;
            _roleFlipFrameRect.Visible = false;
            _roleFlipMedallion.Visible = false;
            _roleFlipFallbackBg.Visible = true;
            TableSeatNode.ApplyRoleCardFallbackColors(_roleFlipStyle, displayRole);
            _roleFlipTitle.AddThemeColorOverride("font_color", new Color(1.0f, 0.92f, 0.48f, 1.0f));
            _roleFlipTitle.AddThemeConstantOverride("outline_size", 2);
            _roleFlipDesc.AddThemeColorOverride("font_color", Colors.White);
            _roleFlipDesc.AddThemeConstantOverride("outline_size", 1);
        }

        const float halfH = 171f;
        _roleFlipOverlay.Visible = true;
        _roleFlipOverlay.Modulate = Colors.White;
        _roleFlipOverlay.Scale = new Vector2(0.0f, 1.0f);
        _roleFlipOverlay.OffsetTop = -halfH;
        _roleFlipOverlay.OffsetBottom = halfH;

        _roleFlipTween?.Kill();
        if (!IsInsideTree())
        {
            return;
        }

        // 카드 플립(0.32s) -> 확인(1.38s) -> 하단 직업 카드로 안착(0.38s) = 총 2.08초, 직후 공백 없이 Night 진입
        _roleFlipTween = CreateTween();
        _roleFlipTween.SetEase(Tween.EaseType.Out).SetTrans(Tween.TransitionType.Back);
        _roleFlipTween.TweenProperty(_roleFlipOverlay, "scale:x", 1.0f, 0.32f);
        _roleFlipTween.TweenInterval(1.38f);
        _roleFlipTween.SetEase(Tween.EaseType.In).SetTrans(Tween.TransitionType.Cubic);
        _roleFlipTween.TweenProperty(_roleFlipOverlay, "scale", new Vector2(0.28f, 0.28f), 0.38f);
        _roleFlipTween.Parallel().TweenProperty(_roleFlipOverlay, "offset_top", 120f, 0.38f);
        _roleFlipTween.Parallel().TweenProperty(_roleFlipOverlay, "offset_bottom", 120f + halfH * 2f, 0.38f);
        _roleFlipTween.Parallel().TweenProperty(_roleFlipOverlay, "modulate:a", 0.0f, 0.34f);
        _roleFlipTween.TweenCallback(Callable.From(() => _roleFlipOverlay.Visible = false));
    }

    private void PlayScreenShake(float intensity)
    {
        if (!IsInsideTree())
        {
            return;
        }

        _shakeTween?.Kill();
        _shakeLayer.Position = Vector2.Zero;
        _shakeTween = CreateTween();
        _shakeTween.TweenProperty(_shakeLayer, "position", new Vector2(intensity, -intensity * 0.55f), 0.045f);
        _shakeTween.TweenProperty(_shakeLayer, "position", new Vector2(-intensity * 0.9f, intensity * 0.5f), 0.045f);
        _shakeTween.TweenProperty(_shakeLayer, "position", new Vector2(intensity * 0.55f, intensity * 0.25f), 0.045f);
        _shakeTween.TweenProperty(_shakeLayer, "position", new Vector2(-intensity * 0.3f, -intensity * 0.15f), 0.045f);
        _shakeTween.TweenProperty(_shakeLayer, "position", Vector2.Zero, 0.05f);
    }

    private string BuildGuideText(bool localAlive, RoleId? displayRole, bool canNightAct, bool canDayVote)
    {
        if (!localAlive && _currentPhase.Phase != GamePhase.Result)
        {
            return "👻 탈락 상태입니다 · [관전] 채팅 및 리액션 이모티콘만 가능";
        }

        var isPredator = displayRole is RoleId.Mafia or RoleId.Blocker;
        return _currentPhase.Phase switch
        {
            GamePhase.RoleAssign => "배정된 직업 카드를 확인하세요.",
            GamePhase.Night when canNightAct && isPredator => "🌙 밤 대상을 테이블에서 클릭하세요 · [포식자 밀담] 가능",
            GamePhase.Night when canNightAct && displayRole == RoleId.Doctor => "🌙 보호할 물범을 클릭하세요 (본인 보호 가능)",
            GamePhase.Night when canNightAct => "🌙 밤 능력을 사용할 물범을 테이블에서 클릭하세요",
            GamePhase.Night => "🌙 밤 행동이 없습니다. 날이 밝기를 기다리세요.",
            GamePhase.DayDiscussion => "☀️ 토론 중 · 좌석 클릭으로 핑 대상 지정 가능",
            GamePhase.DayVote when canDayVote => "⚖️ 처형할 물범을 테이블에서 클릭하거나 기권하세요",
            GamePhase.Result => "🏁 게임 종료! 테이블 위 실제 직업 공개를 확인하세요",
            _ => string.Empty
        };
    }

    private void RefreshActionStatusText()
    {
        if (_hasSubmittedInPhase)
        {
            _actionStatusLabel.Text = _selectedTargetInPhase.HasValue
                ? $"✓ 지목 확정:\n{ResolvePlayerName(_selectedTargetInPhase.Value)}"
                : "✓ 기권 확정";
        }
        else if (_currentPhase.Phase == GamePhase.DayDiscussion && _selectedPingTargetId.HasValue)
        {
            _actionStatusLabel.Text = $"핑 대상:\n{ResolvePlayerName(_selectedPingTargetId.Value)}";
        }
        else
        {
            _actionStatusLabel.Text = _currentPhase.Phase switch
            {
                GamePhase.Night => "좌석 클릭으로\n대상 지목",
                GamePhase.DayVote => "좌석 클릭 또는\n기권 선택",
                _ => string.Empty
            };
        }
    }

    private bool IsLocalPlayerAlive(long localPeerId)
    {
        foreach (var p in _players)
        {
            if (p.PeerId == localPeerId)
            {
                return p.IsAlive;
            }
        }

        return false;
    }

    private string ResolvePlayerName(long peerId)
    {
        foreach (var p in _players)
        {
            if (p.PeerId == peerId)
            {
                return p.DisplayName;
            }
        }

        return $"Player {peerId}";
    }

    private void ApplyThemeAccents(ThemeData? theme)
    {
        if (theme is null)
        {
            return;
        }

        _phaseBadgeLabel.AddThemeColorOverride("font_color", theme.AccentColor);
        _myRoleNameLabel.AddThemeColorOverride("font_color", theme.AccentColor);
        _actionStatusLabel.AddThemeColorOverride("font_color", theme.AccentColor);
        _popupOverlay.SetAccentColor(theme.AccentColor);
    }
}
