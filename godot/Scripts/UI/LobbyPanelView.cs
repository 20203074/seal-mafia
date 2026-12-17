using System;
using System.Collections.Generic;
using Game.Domain;
using Game.Network;
using Game.Theme;
using Godot;

namespace Game.UI;

/// <summary>
/// 3단 구성 파티 게임 로비 수동 뷰(Passive View).
/// - 상단: 닉네임, IP/포트, 방 만들기/참가/연결 끊기 바
/// - 좌측: 무대 테마 2종 미리보기 카드 + 7종 역할 수량 커스텀(-/+) + 기본 프리셋 + 유효성 상태
/// - 중앙: 선택한 물범 스킨 대형 미리보기(숨쉬기 Tween) + 8종 스킨 선택 그리드
/// - 우측: 접속 플레이어 아바타 카드 목록 + Host 전용 게임 시작 버튼
/// </summary>
[GlobalClass]
public partial class LobbyPanelView : VBoxContainer
{
    public event Action? OnToggleFeedRequested;
    public event Action? OnToggleSettingsRequested;

    private SessionSecurityBridge? _securityBridge;
    private GameStateMachine? _stateMachine;
    private ThemeManager? _themeManager;
    private AudioManagerNode? _audioManager;

    private PanelContainer _topPanel = null!;
    private PanelContainer _leftPanel = null!;
    private PanelContainer _centerPanel = null!;
    private PanelContainer _rightPanel = null!;

    private Label _titleLabel = null!;
    private Label _statusLabel = null!;
    private Button _toggleFeedButton = null!;
    private Button _settingsButton = null!;
    private Label _errorLabel = null!;
    private bool _feedDrawerOpen;
    private int _unreadFeedCount;
    private LineEdit _nicknameEdit = null!;
    private Button _applyNameButton = null!;
    private LineEdit _addressEdit = null!;
    private LineEdit _portEdit = null!;
    private Button _hostButton = null!;
    private Button _joinButton = null!;
    private Button _disconnectButton = null!;

    // 좌측: 테마 카드 + 경기 시간 설정 + 역할 커스텀
    private VBoxContainer _themeCardsContainer = null!;
    private readonly Dictionary<string, Button> _themeCardButtons = new(StringComparer.Ordinal);
    private Label _timerSummaryLabel = null!;
    private readonly Dictionary<MatchTimerPreset, Button> _timerPresetButtons = new();
    private Button _dayMinusButton = null!;
    private Label _dayValueLabel = null!;
    private Button _dayPlusButton = null!;
    private Button _nightMinusButton = null!;
    private Label _nightValueLabel = null!;
    private Button _nightPlusButton = null!;
    private Button _nightPredatorVoiceButton = null!;
    private Label _roleSetupStatusLabel = null!;
    private Button _resetPresetButton = null!;
    private readonly Dictionary<RoleId, (TextureRect Icon, Label NameLabel, Label CountLabel, Button MinusBtn, Button PlusBtn)> _roleSetupRows = new();

    public string DisplayedTimerSummaryText => _timerSummaryLabel?.Text ?? string.Empty;
    public string NightPredatorVoiceStatusText => _nightPredatorVoiceButton?.Text ?? string.Empty;

    // 중앙: 유빙/플로트 받침 위 물범 대형 미리보기 + 8종 선택 그리드
    private TextureRect _previewPedestalRect = null!;
    private TextureRect _skinPreviewRect = null!;
    private Label _skinPreviewTitle = null!;
    private Label _skinPreviewDesc = null!;
    private readonly Dictionary<int, Button> _skinButtons = new();
    private Tween? _previewBreathTween;
    private int _selectedSkinId = SealSkinCatalog.DefaultSkinId;

    // 우측: 플레이어 카드 목록 + 게임 시작
    private Label _playerCountLabel = null!;
    private VBoxContainer _playerListContainer = null!;
    private Button _startGameButton = null!;

    private bool _isUiBuilt;

    public void Initialize(
        SessionSecurityBridge securityBridge,
        GameStateMachine stateMachine,
        ThemeManager themeManager,
        AudioManagerNode? audioManager = null)
    {
        EnsureUiBuilt();
        Unsubscribe();

        _securityBridge = securityBridge;
        _stateMachine = stateMachine;
        _themeManager = themeManager;
        _audioManager = audioManager;

        _securityBridge.OnSessionStarted += HandleSessionStarted;
        _securityBridge.OnSessionDisconnected += HandleSessionDisconnected;
        _securityBridge.OnConnectionFailed += HandleConnectionFailed;
        _securityBridge.OnPlayersUpdated += HandlePlayersUpdated;
        _securityBridge.OnRoleSetupUpdated += HandleRoleSetupUpdated;
        _securityBridge.OnTimerConfigUpdated += HandleTimerConfigUpdated;
        _securityBridge.OnVoiceSettingsUpdated += HandleVoiceSettingsUpdated;
        _securityBridge.OnPhaseChanged += HandlePhaseChanged;
        _securityBridge.OnTimerUpdated += HandleTimerUpdated;
        _securityBridge.OnLocalRoleAssigned += HandleLocalRoleAssigned;

        _stateMachine.OnErrorMessage += HandleErrorMessage;
        _themeManager.OnThemeChanged += HandleThemeChanged;

        BuildThemeCards();
        RefreshSkinPreview(_selectedSkinId);
        RefreshConnectionButtons();
        RefreshPlayerList(_securityBridge.PublicPlayers.Values);
        RefreshRoleSetupRows(_securityBridge.CurrentRoleSetup);
        RefreshTimerConfigUi(_securityBridge.CurrentTimerConfig);
        RefreshVoiceSettingsUi(_securityBridge.CurrentVoiceSettings);
        RefreshFeedToggleButton();
        ApplyThemeColors(_themeManager.CurrentTheme);
        Visible = _securityBridge.CurrentPhaseSnapshot.Phase == GamePhase.Lobby;
        StartPreviewBreathing();
    }

    public void UpdateFeedToggleBadge(bool feedVisible, int unreadCount)
    {
        _feedDrawerOpen = feedVisible;
        _unreadFeedCount = unreadCount;
        RefreshFeedToggleButton();
    }

    public override void _ExitTree()
    {
        _previewBreathTween?.Kill();
        Unsubscribe();
    }

    private void Unsubscribe()
    {
        if (_securityBridge is not null)
        {
            _securityBridge.OnSessionStarted -= HandleSessionStarted;
            _securityBridge.OnSessionDisconnected -= HandleSessionDisconnected;
            _securityBridge.OnConnectionFailed -= HandleConnectionFailed;
            _securityBridge.OnPlayersUpdated -= HandlePlayersUpdated;
            _securityBridge.OnRoleSetupUpdated -= HandleRoleSetupUpdated;
            _securityBridge.OnTimerConfigUpdated -= HandleTimerConfigUpdated;
            _securityBridge.OnVoiceSettingsUpdated -= HandleVoiceSettingsUpdated;
            _securityBridge.OnPhaseChanged -= HandlePhaseChanged;
            _securityBridge.OnTimerUpdated -= HandleTimerUpdated;
            _securityBridge.OnLocalRoleAssigned -= HandleLocalRoleAssigned;
        }

        if (_stateMachine is not null)
        {
            _stateMachine.OnErrorMessage -= HandleErrorMessage;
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
        AddThemeConstantOverride("separation", 10);

        // 1. 상단 타이틀 + 연결 제어 바 (반투명 글래스 패널)
        _topPanel = new PanelContainer { Name = "LobbyTopPanel" };
        AddChild(_topPanel);

        var topVBox = new VBoxContainer { Name = "LobbyTopVBox" };
        topVBox.AddThemeConstantOverride("separation", 6);
        _topPanel.AddChild(topVBox);

        var titleRow = new HBoxContainer();
        titleRow.AddThemeConstantOverride("separation", 12);
        topVBox.AddChild(titleRow);

        _titleLabel = new Label
        {
            Name = "TitleLabel",
            Text = "물범마피아 (Seal Mafia) — 북극 유빙 마을",
            SizeFlagsHorizontal = SizeFlags.ExpandFill
        };
        _titleLabel.AddThemeFontSizeOverride("font_size", 24);
        ThemeApplier.ApplyDisplayFontIfAvailable(_titleLabel);
        titleRow.AddChild(_titleLabel);

        _statusLabel = new Label
        {
            Name = "StatusLabel",
            Text = "미연결",
            HorizontalAlignment = HorizontalAlignment.Right
        };
        _statusLabel.AddThemeFontSizeOverride("font_size", 15);
        titleRow.AddChild(_statusLabel);

        _toggleFeedButton = new Button
        {
            Name = "LobbyToggleFeedButton",
            Text = "피드",
            CustomMinimumSize = new Vector2(82, 30)
        };
        _toggleFeedButton.Pressed += () =>
        {
            _audioManager?.PlayUiClick();
            OnToggleFeedRequested?.Invoke();
        };
        titleRow.AddChild(_toggleFeedButton);

        _settingsButton = new Button
        {
            Name = "LobbySettingsButton",
            Text = "⚙ 설정",
            CustomMinimumSize = new Vector2(84, 30)
        };
        _settingsButton.Pressed += () => OnToggleSettingsRequested?.Invoke();
        titleRow.AddChild(_settingsButton);

        var connRow = new HBoxContainer { Name = "ConnectionRow" };
        connRow.AddThemeConstantOverride("separation", 6);
        topVBox.AddChild(connRow);

        _nicknameEdit = new LineEdit
        {
            Name = "NicknameEdit",
            PlaceholderText = "닉네임 입력",
            CustomMinimumSize = new Vector2(140, 0),
            SizeFlagsHorizontal = SizeFlags.ExpandFill
        };
        connRow.AddChild(_nicknameEdit);

        _applyNameButton = new Button
        {
            Name = "ApplyNameButton",
            Text = "이름 변경",
            Disabled = true
        };
        _applyNameButton.Pressed += OnApplyNamePressed;
        connRow.AddChild(_applyNameButton);

        _addressEdit = new LineEdit
        {
            Name = "AddressEdit",
            Text = "127.0.0.1",
            CustomMinimumSize = new Vector2(115, 0)
        };
        connRow.AddChild(_addressEdit);

        _portEdit = new LineEdit
        {
            Name = "PortEdit",
            Text = "7777",
            CustomMinimumSize = new Vector2(68, 0)
        };
        connRow.AddChild(_portEdit);

        _hostButton = new Button
        {
            Name = "HostButton",
            Text = "방 만들기"
        };
        _hostButton.Pressed += OnHostPressed;
        connRow.AddChild(_hostButton);

        _joinButton = new Button
        {
            Name = "JoinButton",
            Text = "방 참가"
        };
        _joinButton.Pressed += OnJoinPressed;
        connRow.AddChild(_joinButton);

        _disconnectButton = new Button
        {
            Name = "DisconnectButton",
            Text = "나가기",
            Disabled = true
        };
        _disconnectButton.Pressed += OnDisconnectPressed;
        connRow.AddChild(_disconnectButton);

        _errorLabel = new Label
        {
            Name = "ErrorLabel",
            Visible = false,
            AutowrapMode = TextServer.AutowrapMode.WordSmart
        };
        topVBox.AddChild(_errorLabel);

        // 2. 메인 3단 파티 로비 레이아웃 (컬럼 사이로 라이브 바다/수조 셰이더가 보이도록 여백 확보)
        var columnsRow = new HBoxContainer
        {
            Name = "LobbyThreeColumns",
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill
        };
        columnsRow.AddThemeConstantOverride("separation", 14);
        AddChild(columnsRow);

        // 2-A. 좌측 칼럼: 무대 테마 + 경기 시간 + 야간 포식자 음성 밀담 + 7종 역할 수량 커스텀 (7인 좁은 창 스크롤 대응)
        _leftPanel = new PanelContainer
        {
            Name = "RoomSettingsPanel",
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
            SizeFlagsStretchRatio = 1.15f
        };
        columnsRow.AddChild(_leftPanel);

        var leftScroll = new ScrollContainer
        {
            Name = "RoomSettingsScroll",
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill
        };
        _leftPanel.AddChild(leftScroll);

        var leftVBox = new VBoxContainer
        {
            Name = "RoomSettingsVBox",
            SizeFlagsHorizontal = SizeFlags.ExpandFill
        };
        leftVBox.AddThemeConstantOverride("separation", 4);
        leftScroll.AddChild(leftVBox);

        var themeHeader = new Label { Text = "무대 테마 선택" };
        themeHeader.AddThemeFontSizeOverride("font_size", 16);
        leftVBox.AddChild(themeHeader);

        _themeCardsContainer = new VBoxContainer { Name = "ThemeCardsBox" };
        _themeCardsContainer.AddThemeConstantOverride("separation", 4);
        leftVBox.AddChild(_themeCardsContainer);

        leftVBox.AddChild(new HSeparator());

        // 경기 시간 설정 (실전 기본값: 표준 낮 5분 / 밤 2분)
        var timerHeaderRow = new HBoxContainer { Name = "TimerHeaderRow" };
        timerHeaderRow.AddThemeConstantOverride("separation", 6);
        leftVBox.AddChild(timerHeaderRow);

        var timerHeader = new Label
        {
            Text = "경기 시간",
            SizeFlagsHorizontal = SizeFlags.ExpandFill
        };
        timerHeader.AddThemeFontSizeOverride("font_size", 16);
        timerHeaderRow.AddChild(timerHeader);

        _timerSummaryLabel = new Label
        {
            Name = "TimerSummaryLabel",
            Text = MatchTimerConfig.Standard.FormatPresetSummary(),
            HorizontalAlignment = HorizontalAlignment.Right
        };
        _timerSummaryLabel.AddThemeFontSizeOverride("font_size", 13);
        timerHeaderRow.AddChild(_timerSummaryLabel);

        var presetRow = new HBoxContainer { Name = "TimerPresetRow" };
        presetRow.AddThemeConstantOverride("separation", 5);
        leftVBox.AddChild(presetRow);

        var presets = new (MatchTimerPreset Preset, string Label)[]
        {
            (MatchTimerPreset.Standard, "표준 5분/2분"),
            (MatchTimerPreset.Fast, "빠름 90/45"),
            (MatchTimerPreset.Test, "테스트 30/20")
        };
        foreach (var (preset, label) in presets)
        {
            var captured = preset;
            var pBtn = new Button
            {
                Name = $"TimerPresetBtn_{captured}",
                Text = label,
                SizeFlagsHorizontal = SizeFlags.ExpandFill,
                CustomMinimumSize = new Vector2(0, 28),
                Disabled = true
            };
            pBtn.AddThemeFontSizeOverride("font_size", 12);
            pBtn.Pressed += () =>
            {
                _audioManager?.PlayUiClick();
                _stateMachine?.HostApplyTimerPreset(captured);
            };
            presetRow.AddChild(pBtn);
            _timerPresetButtons[captured] = pBtn;
        }

        var fineTuneRow = new HBoxContainer { Name = "TimerFineTuneRow" };
        fineTuneRow.AddThemeConstantOverride("separation", 4);
        leftVBox.AddChild(fineTuneRow);

        var dayLbl = new Label { Text = "낮" };
        dayLbl.AddThemeFontSizeOverride("font_size", 13);
        fineTuneRow.AddChild(dayLbl);

        _dayMinusButton = new Button { Text = "-", CustomMinimumSize = new Vector2(26, 26), Disabled = true };
        _dayMinusButton.Pressed += () =>
        {
            _audioManager?.PlayUiClick();
            _stateMachine?.HostAdjustDayDiscussionSeconds(-30);
        };
        fineTuneRow.AddChild(_dayMinusButton);

        _dayValueLabel = new Label
        {
            Name = "DayTimerValueLabel",
            Text = "05:00",
            HorizontalAlignment = HorizontalAlignment.Center,
            CustomMinimumSize = new Vector2(46, 0)
        };
        _dayValueLabel.AddThemeFontSizeOverride("font_size", 13);
        fineTuneRow.AddChild(_dayValueLabel);

        _dayPlusButton = new Button { Text = "+", CustomMinimumSize = new Vector2(26, 26), Disabled = true };
        _dayPlusButton.Pressed += () =>
        {
            _audioManager?.PlayUiClick();
            _stateMachine?.HostAdjustDayDiscussionSeconds(+30);
        };
        fineTuneRow.AddChild(_dayPlusButton);

        fineTuneRow.AddChild(new Control { SizeFlagsHorizontal = SizeFlags.ExpandFill });

        var nightLbl = new Label { Text = "밤" };
        nightLbl.AddThemeFontSizeOverride("font_size", 13);
        fineTuneRow.AddChild(nightLbl);

        _nightMinusButton = new Button { Text = "-", CustomMinimumSize = new Vector2(26, 26), Disabled = true };
        _nightMinusButton.Pressed += () =>
        {
            _audioManager?.PlayUiClick();
            _stateMachine?.HostAdjustNightSeconds(-15);
        };
        fineTuneRow.AddChild(_nightMinusButton);

        _nightValueLabel = new Label
        {
            Name = "NightTimerValueLabel",
            Text = "02:00",
            HorizontalAlignment = HorizontalAlignment.Center,
            CustomMinimumSize = new Vector2(46, 0)
        };
        _nightValueLabel.AddThemeFontSizeOverride("font_size", 13);
        fineTuneRow.AddChild(_nightValueLabel);

        _nightPlusButton = new Button { Text = "+", CustomMinimumSize = new Vector2(26, 26), Disabled = true };
        _nightPlusButton.Pressed += () =>
        {
            _audioManager?.PlayUiClick();
            _stateMachine?.HostAdjustNightSeconds(+15);
        };
        fineTuneRow.AddChild(_nightPlusButton);

        // 야간 포식자 음성 밀담 ON/OFF (기본 ON, Host 전환 -> 전체 클라이언트 동기화)
        var voiceRuleRow = new HBoxContainer { Name = "NightPredatorVoiceRow" };
        voiceRuleRow.AddThemeConstantOverride("separation", 6);
        leftVBox.AddChild(voiceRuleRow);

        var voiceRuleLabel = new Label
        {
            Text = "🎙️ 야간 포식자 음성 밀담",
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            ClipText = true
        };
        voiceRuleLabel.AddThemeFontSizeOverride("font_size", 13);
        voiceRuleRow.AddChild(voiceRuleLabel);

        _nightPredatorVoiceButton = new Button
        {
            Name = "NightPredatorVoiceToggleBtn",
            Text = "ON",
            CustomMinimumSize = new Vector2(64, 26),
            Disabled = true
        };
        _nightPredatorVoiceButton.AddThemeFontSizeOverride("font_size", 12);
        _nightPredatorVoiceButton.Pressed += () =>
        {
            if (_securityBridge is null || _stateMachine is null)
            {
                return;
            }

            _audioManager?.PlayUiClick();
            var nextAllow = !_securityBridge.CurrentVoiceSettings.AllowNightPredatorVoice;
            _stateMachine.HostSetAllowNightPredatorVoice(nextAllow);
        };
        voiceRuleRow.AddChild(_nightPredatorVoiceButton);

        leftVBox.AddChild(new HSeparator());

        var roleTopRow = new HBoxContainer();
        roleTopRow.AddThemeConstantOverride("separation", 6);
        leftVBox.AddChild(roleTopRow);

        var roleHeader = new Label
        {
            Text = "직업 구성 (Host)",
            SizeFlagsHorizontal = SizeFlags.ExpandFill
        };
        roleHeader.AddThemeFontSizeOverride("font_size", 16);
        roleTopRow.AddChild(roleHeader);

        _resetPresetButton = new Button
        {
            Name = "ResetPresetButton",
            Text = "기본 프리셋",
            CustomMinimumSize = new Vector2(0, 26),
            Disabled = true
        };
        _resetPresetButton.AddThemeFontSizeOverride("font_size", 13);
        _resetPresetButton.Pressed += () =>
        {
            _audioManager?.PlayUiClick();
            _stateMachine?.HostApplyDefaultPresetForCurrentPlayers();
        };
        roleTopRow.AddChild(_resetPresetButton);

        _roleSetupStatusLabel = new Label
        {
            Name = "RoleSetupStatusLabel",
            Text = "기본 프리셋 대기",
            AutowrapMode = TextServer.AutowrapMode.WordSmart
        };
        _roleSetupStatusLabel.AddThemeFontSizeOverride("font_size", 13);
        leftVBox.AddChild(_roleSetupStatusLabel);

        var roleRowsBox = new VBoxContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill
        };
        roleRowsBox.AddThemeConstantOverride("separation", 3);
        leftVBox.AddChild(roleRowsBox);

        foreach (var role in CustomRoleSetup.AllRoles)
        {
            var r = role;
            var row = new HBoxContainer { Name = $"RoleRow_{r}" };
            row.AddThemeConstantOverride("separation", 6);
            roleRowsBox.AddChild(row);

            var icon = new TextureRect
            {
                CustomMinimumSize = new Vector2(22, 22),
                ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
                StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
                TextureFilter = TextureFilterEnum.LinearWithMipmaps
            };
            row.AddChild(icon);

            var nameLabel = new Label
            {
                Text = r.ToString(),
                SizeFlagsHorizontal = SizeFlags.ExpandFill
            };
            nameLabel.AddThemeFontSizeOverride("font_size", 14);
            row.AddChild(nameLabel);

            var minusBtn = new Button
            {
                Text = "-",
                CustomMinimumSize = new Vector2(28, 24),
                Disabled = true
            };
            minusBtn.Pressed += () =>
            {
                _audioManager?.PlayUiClick();
                _stateMachine?.HostAdjustRoleCount(r, -1);
            };
            row.AddChild(minusBtn);

            var countLabel = new Label
            {
                Text = "0",
                HorizontalAlignment = HorizontalAlignment.Center,
                CustomMinimumSize = new Vector2(24, 0)
            };
            countLabel.AddThemeFontSizeOverride("font_size", 14);
            row.AddChild(countLabel);

            var plusBtn = new Button
            {
                Text = "+",
                CustomMinimumSize = new Vector2(28, 24),
                Disabled = true
            };
            plusBtn.Pressed += () =>
            {
                _audioManager?.PlayUiClick();
                _stateMachine?.HostAdjustRoleCount(r, +1);
            };
            row.AddChild(plusBtn);

            _roleSetupRows[r] = (icon, nameLabel, countLabel, minusBtn, plusBtn);
        }

        // 2-B. 중앙 칼럼: 테마 원형 받침(유빙/수조 플로트) 위 물범 스킨 대형 미리보기 + 4x2 정사각형 그리드
        _centerPanel = new PanelContainer
        {
            Name = "SkinSelectorPanel",
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
            SizeFlagsStretchRatio = 1.10f
        };
        columnsRow.AddChild(_centerPanel);

        var centerVBox = new VBoxContainer
        {
            Name = "SkinSelectorVBox",
            Alignment = BoxContainer.AlignmentMode.Center
        };
        centerVBox.AddThemeConstantOverride("separation", 8);
        _centerPanel.AddChild(centerVBox);

        var skinHeader = new Label
        {
            Text = "내 물범 스킨 선택 (8종)",
            HorizontalAlignment = HorizontalAlignment.Center
        };
        skinHeader.AddThemeFontSizeOverride("font_size", 19);
        ThemeApplier.ApplyDisplayFontIfAvailable(skinHeader);
        centerVBox.AddChild(skinHeader);

        var previewCenter = new CenterContainer
        {
            CustomMinimumSize = new Vector2(0, 182),
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ShrinkCenter
        };
        centerVBox.AddChild(previewCenter);

        // 물범이 미니 유빙/수조 플로트 받침 위에 앉아 있는 쇼케이스 무대
        var previewStage = new Control
        {
            Name = "SealPedestalStage",
            CustomMinimumSize = new Vector2(224, 182),
            MouseFilter = MouseFilterEnum.Ignore
        };
        previewCenter.AddChild(previewStage);

        _previewPedestalRect = new TextureRect
        {
            Name = "SealPedestalTableRect",
            Position = new Vector2(4, 70),
            Size = new Vector2(216, 114),
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
            TextureFilter = TextureFilterEnum.LinearWithMipmaps,
            Modulate = new Color(1f, 1f, 1f, 0.94f),
            MouseFilter = MouseFilterEnum.Ignore
        };
        previewStage.AddChild(_previewPedestalRect);

        _skinPreviewRect = new TextureRect
        {
            Name = "SkinPreviewTexture",
            Position = new Vector2(38, 2),
            Size = new Vector2(148, 148),
            PivotOffset = new Vector2(74, 128),
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
            TextureFilter = TextureFilterEnum.LinearWithMipmaps,
            MouseFilter = MouseFilterEnum.Ignore
        };
        previewStage.AddChild(_skinPreviewRect);

        var titleDescBox = new VBoxContainer
        {
            Alignment = BoxContainer.AlignmentMode.Center
        };
        titleDescBox.AddThemeConstantOverride("separation", 2);
        centerVBox.AddChild(titleDescBox);

        _skinPreviewTitle = new Label
        {
            Text = "기본 하프",
            HorizontalAlignment = HorizontalAlignment.Center
        };
        _skinPreviewTitle.AddThemeFontSizeOverride("font_size", 22);
        ThemeApplier.ApplyDisplayFontIfAvailable(_skinPreviewTitle);
        titleDescBox.AddChild(_skinPreviewTitle);

        _skinPreviewDesc = new Label
        {
            Text = string.Empty,
            HorizontalAlignment = HorizontalAlignment.Center,
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            CustomMinimumSize = new Vector2(0, 34)
        };
        _skinPreviewDesc.AddThemeFontSizeOverride("font_size", 14);
        titleDescBox.AddChild(_skinPreviewDesc);

        // 4x2 그리드를 2:1 비율 AspectRatioContainer(Fit)로 감싸
        // 와이드(16:9) 창에서 위쪽 설명 텍스트를 절대 침범하지 않으면서도
        // 5인/7인 좁은 세로형 창까지 모든 해상도에서 1:1 정사각형 스킨 타일을 유지한다.
        var skinGridAspect = new AspectRatioContainer
        {
            Name = "SkinGridAspectLock",
            Ratio = 2.0f,
            StretchMode = AspectRatioContainer.StretchModeEnum.Fit,
            AlignmentHorizontal = AspectRatioContainer.AlignmentMode.Center,
            AlignmentVertical = AspectRatioContainer.AlignmentMode.Center,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ShrinkCenter,
            CustomMinimumSize = new Vector2(0, 196)
        };
        centerVBox.AddChild(skinGridAspect);

        var skinGrid = new GridContainer
        {
            Name = "SkinButtonsGrid",
            Columns = 4,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill
        };
        skinGrid.AddThemeConstantOverride("h_separation", 8);
        skinGrid.AddThemeConstantOverride("v_separation", 8);
        skinGridAspect.AddChild(skinGrid);

        foreach (var skin in SealSkinCatalog.CreateDefaultSkins())
        {
            var skinId = skin.SkinId;
            var btn = new Button
            {
                Name = $"SkinBtn_{skinId}",
                Text = string.Empty,
                TooltipText = $"{skin.DisplayName} — {skin.Description}",
                SizeFlagsHorizontal = SizeFlags.ExpandFill,
                SizeFlagsVertical = SizeFlags.ExpandFill,
                CustomMinimumSize = new Vector2(60, 60)
            };

            var tileMargin = new MarginContainer
            {
                MouseFilter = MouseFilterEnum.Ignore
            };
            btn.AddChild(tileMargin);
            tileMargin.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
            tileMargin.AddThemeConstantOverride("margin_left", 6);
            tileMargin.AddThemeConstantOverride("margin_top", 6);
            tileMargin.AddThemeConstantOverride("margin_right", 6);
            tileMargin.AddThemeConstantOverride("margin_bottom", 6);

            var tileIcon = new TextureRect
            {
                Name = "SkinTileAvatar",
                Texture = skin.SpriteTexture ?? ArtTextureLoader.LoadSkinTexture(skinId),
                ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
                StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
                TextureFilter = TextureFilterEnum.LinearWithMipmaps,
                SizeFlagsHorizontal = SizeFlags.ExpandFill,
                SizeFlagsVertical = SizeFlags.ExpandFill,
                MouseFilter = MouseFilterEnum.Ignore
            };
            tileMargin.AddChild(tileIcon);

            btn.Pressed += () => OnSkinButtonPressed(skinId);
            skinGrid.AddChild(btn);
            _skinButtons[skinId] = btn;
        }

        // 2-C. 우측 칼럼: 접속 플레이어 카드 목록 + 파티 게임 메인 CTA '게임 시작'
        _rightPanel = new PanelContainer
        {
            Name = "PlayersLobbyPanel",
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
            SizeFlagsStretchRatio = 1.0f
        };
        columnsRow.AddChild(_rightPanel);

        var rightVBox = new VBoxContainer { Name = "PlayersLobbyVBox" };
        rightVBox.AddThemeConstantOverride("separation", 8);
        _rightPanel.AddChild(rightVBox);

        _playerCountLabel = new Label
        {
            Name = "PlayerCountLabel",
            Text = $"접속 물범 (0/{RolePresetTable.MaxPlayers})"
        };
        _playerCountLabel.AddThemeFontSizeOverride("font_size", 18);
        ThemeApplier.ApplyDisplayFontIfAvailable(_playerCountLabel);
        rightVBox.AddChild(_playerCountLabel);

        var playersScroll = new ScrollContainer
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill
        };
        rightVBox.AddChild(playersScroll);

        _playerListContainer = new VBoxContainer
        {
            Name = "PlayerListContainer",
            SizeFlagsHorizontal = SizeFlags.ExpandFill
        };
        _playerListContainer.AddThemeConstantOverride("separation", 6);
        playersScroll.AddChild(_playerListContainer);

        _startGameButton = new Button
        {
            Name = "StartGameButton",
            Text = "🎮 게임 시작 (Host 전용)",
            Visible = false,
            CustomMinimumSize = new Vector2(0, 56)
        };
        _startGameButton.AddThemeFontSizeOverride("font_size", 20);
        ThemeApplier.ApplyDisplayFontIfAvailable(_startGameButton);
        _startGameButton.Pressed += OnStartGamePressed;
        rightVBox.AddChild(_startGameButton);
    }

    private void BuildThemeCards()
    {
        if (_themeManager is null)
        {
            return;
        }

        foreach (var child in _themeCardsContainer.GetChildren())
        {
            child.QueueFree();
        }

        _themeCardButtons.Clear();

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var themes = new List<ThemeData>();
        if (_themeManager.DefaultTheme is not null && seen.Add(_themeManager.DefaultTheme.ThemeId))
        {
            themes.Add(_themeManager.DefaultTheme);
        }

        foreach (var t in _themeManager.AvailableThemes)
        {
            if (t is not null && seen.Add(t.ThemeId))
            {
                themes.Add(t);
            }
        }

        foreach (var theme in themes)
        {
            var id = theme.ThemeId;
            var btn = new Button
            {
                Name = $"ThemeCard_{id}",
                Text = $"[{theme.ThemeName}]  {theme.Subtitle}",
                Alignment = HorizontalAlignment.Left,
                ClipText = true,
                CustomMinimumSize = new Vector2(0, 32)
            };
            btn.AddThemeFontSizeOverride("font_size", 13);
            btn.Pressed += () => _themeManager?.SetThemeById(id);
            _themeCardsContainer.AddChild(btn);
            _themeCardButtons[id] = btn;
        }

        HighlightActiveThemeCard(_themeManager.CurrentTheme);
    }

    private void HighlightActiveThemeCard(ThemeData? current)
    {
        foreach (var (id, btn) in _themeCardButtons)
        {
            var isActive = current is not null && string.Equals(id, current.ThemeId, StringComparison.Ordinal);
            btn.Modulate = isActive ? Colors.White : new Color(0.80f, 0.86f, 0.92f, 0.85f);
        }
    }

    private void OnSkinButtonPressed(int skinId)
    {
        _selectedSkinId = skinId;
        RefreshSkinPreview(skinId);
        _audioManager?.PlaySkinSelect();

        if (_securityBridge is not null && _securityBridge.HasActiveMultiplayerPeer)
        {
            _securityBridge.RequestSetSkin(skinId);
        }
    }

    private void RefreshSkinPreview(int skinId)
    {
        var skin = _themeManager?.GetSkinDefinition(skinId);
        var texture = skin?.SpriteTexture ?? ArtTextureLoader.LoadSkinTexture(skinId);
        _skinPreviewRect.Texture = texture;
        _skinPreviewTitle.Text = skin?.DisplayName ?? SealSkinCatalog.GetDefaultSkinName(skinId);
        _skinPreviewDesc.Text = skin?.Description ?? string.Empty;

        foreach (var (id, btn) in _skinButtons)
        {
            var isSelected = id == skinId;
            var tileStyle = new StyleBoxFlat
            {
                BgColor = isSelected
                    ? new Color(0.16f, 0.36f, 0.54f, 0.88f)
                    : new Color(0.05f, 0.16f, 0.28f, 0.64f),
                BorderColor = isSelected
                    ? new Color(1.0f, 0.88f, 0.30f, 1.0f)
                    : new Color(0.65f, 0.90f, 1.00f, 0.52f),
                ShadowColor = isSelected ? new Color(1.0f, 0.86f, 0.30f, 0.42f) : new Color(0f, 0f, 0f, 0.25f),
                ShadowSize = isSelected ? 7 : 2
            };
            tileStyle.SetBorderWidthAll(isSelected ? 3 : 2);
            tileStyle.SetCornerRadiusAll(12);
            btn.AddThemeStyleboxOverride("normal", tileStyle);

            var hoverStyle = (StyleBoxFlat)tileStyle.Duplicate();
            hoverStyle.BgColor = isSelected
                ? new Color(0.20f, 0.40f, 0.58f, 1.0f)
                : new Color(0.11f, 0.26f, 0.42f, 0.94f);
            hoverStyle.BorderColor = isSelected
                ? new Color(1.0f, 0.92f, 0.48f, 1.0f)
                : new Color(0.62f, 0.90f, 1.0f, 0.85f);
            btn.AddThemeStyleboxOverride("hover", hoverStyle);
            btn.AddThemeStyleboxOverride("pressed", hoverStyle);
            btn.Modulate = Colors.White;
        }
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

    private void StartPreviewBreathing()
    {
        if (!IsInsideTree())
        {
            return;
        }

        _previewBreathTween?.Kill();
        _previewBreathTween = CreateTween().SetLoops();
        _previewBreathTween.SetTrans(Tween.TransitionType.Sine).SetEase(Tween.EaseType.InOut);
        _previewBreathTween.TweenProperty(_skinPreviewRect, "scale", new Vector2(1.04f, 0.96f), 1.0f);
        _previewBreathTween.TweenProperty(_skinPreviewRect, "scale", Vector2.One, 1.0f);
    }

    private void OnHostPressed()
    {
        if (_securityBridge is null)
        {
            return;
        }

        _audioManager?.PlayUiClick();
        ClearError();
        if (!TryValidateNickname(allowEmpty: true, out var nickname, out var nickErr))
        {
            ShowError(nickErr);
            return;
        }

        if (!TryParsePort(out var port))
        {
            ShowError("포트 번호는 1~65535 사이의 정수여야 합니다.");
            return;
        }

        var error = _securityBridge.CreateLocalHost(port, RolePresetTable.MaxPlayers, nickname, _selectedSkinId);
        if (error != Error.Ok)
        {
            ShowError($"방 생성 실패 (Port {port}): {error}");
            return;
        }

        _statusLabel.Text = $"HOST (Port {port})";
        RefreshConnectionButtons();
    }

    private void OnJoinPressed()
    {
        if (_securityBridge is null)
        {
            return;
        }

        _audioManager?.PlayUiClick();
        ClearError();
        if (!TryValidateNickname(allowEmpty: true, out _, out var nickErr))
        {
            ShowError(nickErr);
            return;
        }

        if (!TryValidateAddress(out var address, out var addrErr))
        {
            ShowError(addrErr);
            return;
        }

        if (!TryParsePort(out var port))
        {
            ShowError("포트 번호는 1~65535 사이의 정수여야 합니다.");
            return;
        }

        var error = _securityBridge.JoinLocalHost(address, port);
        if (error != Error.Ok)
        {
            ShowError($"참가 실패 ({address}:{port}): {error}");
            return;
        }

        _statusLabel.Text = $"{address}:{port} 접속 중...";
        RefreshConnectionButtons();
    }

    private void OnDisconnectPressed()
    {
        _audioManager?.PlayUiClick();
        ClearError();
        _securityBridge?.DisconnectSession();
    }

    private void OnApplyNamePressed()
    {
        if (_securityBridge is null)
        {
            return;
        }

        _audioManager?.PlayUiClick();
        ClearError();
        if (!TryValidateNickname(allowEmpty: false, out var nickname, out var nickErr) || nickname is null)
        {
            ShowError(nickErr);
            return;
        }

        _securityBridge.RequestSetDisplayName(nickname);
    }

    private void OnStartGamePressed()
    {
        _audioManager?.PlayUiClick();
        ClearError();
        _stateMachine?.HostStartGame();
    }

    private void HandleSessionStarted(long peerId, bool isHost)
    {
        ClearError();
        _statusLabel.Text = isHost ? $"HOST (Peer {peerId})" : $"CLIENT (Peer {peerId})";

        if (!isHost && !string.IsNullOrWhiteSpace(_nicknameEdit.Text))
        {
            _securityBridge?.RequestSetDisplayName(_nicknameEdit.Text.Trim());
        }

        if (!isHost)
        {
            _securityBridge?.RequestSetSkin(_selectedSkinId);
        }

        RefreshConnectionButtons();
    }

    private void HandleSessionDisconnected()
    {
        _statusLabel.Text = "연결 해제";
        RefreshConnectionButtons();
    }

    private void HandleConnectionFailed()
    {
        ShowError("호스트 서버에 연결하지 못했습니다.");
        _statusLabel.Text = "연결 실패";
        RefreshConnectionButtons();
    }

    private void HandlePlayersUpdated(IReadOnlyList<LobbyPlayerInfo> players)
    {
        var localPeerId = _securityBridge?.LocalPeerId ?? 0L;
        foreach (var p in players)
        {
            if (p.PeerId == localPeerId && p.SkinId != _selectedSkinId)
            {
                _selectedSkinId = p.SkinId;
                RefreshSkinPreview(_selectedSkinId);
            }
        }

        RefreshPlayerList(players);
        RefreshConnectionButtons();
        if (_securityBridge is not null)
        {
            RefreshRoleSetupRows(_securityBridge.CurrentRoleSetup);
        }
    }

    private void HandleRoleSetupUpdated(CustomRoleSetup setup)
    {
        RefreshRoleSetupRows(setup);
    }

    private void HandleTimerConfigUpdated(MatchTimerConfig config)
    {
        RefreshTimerConfigUi(config);
    }

    private void HandleVoiceSettingsUpdated(VoiceRoomSettings settings)
    {
        RefreshVoiceSettingsUi(settings);
    }

    private void HandlePhaseChanged(PhaseSnapshot snapshot)
    {
        Visible = snapshot.Phase == GamePhase.Lobby;
        if (Visible)
        {
            ClearError();
            RefreshConnectionButtons();
        }
    }

    private void HandleTimerUpdated(float remainingSeconds)
    {
        if (Visible && _securityBridge is not null && _securityBridge.CurrentPhaseSnapshot.Phase != GamePhase.Lobby)
        {
            Visible = false;
        }
    }

    private void HandleLocalRoleAssigned(ClientRoleAssignment assignment)
    {
        if (Visible && _securityBridge is not null && _securityBridge.CurrentPhaseSnapshot.Phase != GamePhase.Lobby)
        {
            Visible = false;
        }
    }

    private void HandleErrorMessage(string message) => ShowError(message);

    private void HandleThemeChanged(ThemeData theme)
    {
        _titleLabel.Text = $"물범마피아 (Seal Mafia) — {theme.ThemeName}";
        HighlightActiveThemeCard(theme);
        ApplyThemeColors(theme);
        if (_securityBridge is not null)
        {
            RefreshRoleSetupRows(_securityBridge.CurrentRoleSetup);
        }
    }

    private void ApplyThemeColors(ThemeData? theme)
    {
        if (theme is null)
        {
            return;
        }

        _titleLabel.AddThemeColorOverride("font_color", theme.AccentColor);
        _timerSummaryLabel.AddThemeColorOverride("font_color", new Color(1.0f, 0.92f, 0.48f, 1.0f));
        _skinPreviewTitle.AddThemeColorOverride("font_color", new Color(1.0f, 0.94f, 0.54f, 1.0f));
        _errorLabel.AddThemeColorOverride("font_color", theme.DangerColor);

        // 중앙 쇼케이스 물범의 받침을 현재 테마의 원형 테이블 PNG(유빙 / 아쿠아리움 플로트)로 동기화
        _previewPedestalRect.Texture = theme.TableTexture ?? ArtTextureLoader.LoadTableTexture(theme.ThemeId);

        // 반투명 프로스트 글래스 로비 패널: 뒤쪽 북극 물결·눈송이 / 아쿠아리움 광선·기포 셰이더가 선명히 살아 보이게 구성
        StyleBoxFlat CreateGlassPanel(float bgAlpha, int cornerRadius)
        {
            var box = new StyleBoxFlat
            {
                BgColor = theme.PrimaryColor with { A = bgAlpha },
                BorderColor = theme.AccentColor with { A = 0.92f },
                ShadowColor = theme.PanelShadowColor with { A = 0.48f },
                ShadowSize = 10,
                ShadowOffset = new Vector2(0f, 4f)
            };
            box.SetBorderWidthAll(3);
            box.SetCornerRadiusAll(cornerRadius);
            box.SetContentMarginAll(12f);
            return box;
        }

        _topPanel.AddThemeStyleboxOverride("panel", CreateGlassPanel(0.68f, 14));
        _leftPanel.AddThemeStyleboxOverride("panel", CreateGlassPanel(0.64f, 16));
        _rightPanel.AddThemeStyleboxOverride("panel", CreateGlassPanel(0.64f, 16));
        // 중앙 물범 쇼케이스 창은 배경 셰이더를 더 풍성하게 투과하도록 0.44 반투명 글래스 적용
        _centerPanel.AddThemeStyleboxOverride("panel", CreateGlassPanel(0.44f, 18));

        // 파티 게임 메인 CTA '게임 시작' 버튼 (높은 대비의 선명한 골드/코랄 강조 스타일)
        var isAquarium = theme.BackdropStyle == StageBackdropStyle.AquariumTank;
        var ctaBase = isAquarium
            ? new Color(1.00f, 0.44f, 0.24f, 0.98f)
            : new Color(0.95f, 0.66f, 0.14f, 0.98f);

        var ctaNormal = new StyleBoxFlat
        {
            BgColor = ctaBase,
            BorderColor = new Color(1.0f, 0.96f, 0.78f, 1.0f),
            ShadowColor = new Color(0f, 0f, 0f, 0.50f),
            ShadowSize = 8,
            ShadowOffset = new Vector2(0f, 3f)
        };
        ctaNormal.SetBorderWidthAll(3);
        ctaNormal.SetCornerRadiusAll(14);
        ctaNormal.SetContentMarginAll(8f);

        var ctaHover = (StyleBoxFlat)ctaNormal.Duplicate();
        ctaHover.BgColor = ctaBase.Lightened(0.14f);
        ctaHover.BorderColor = Colors.White;

        var ctaPressed = (StyleBoxFlat)ctaNormal.Duplicate();
        ctaPressed.BgColor = ctaBase.Darkened(0.16f);

        _startGameButton.AddThemeStyleboxOverride("normal", ctaNormal);
        _startGameButton.AddThemeStyleboxOverride("hover", ctaHover);
        _startGameButton.AddThemeStyleboxOverride("pressed", ctaPressed);
        _startGameButton.AddThemeColorOverride("font_color", Colors.White);
        _startGameButton.AddThemeColorOverride("font_outline_color", new Color(0.16f, 0.08f, 0.02f, 0.95f));
        _startGameButton.AddThemeConstantOverride("outline_size", 3);
    }

    private void RefreshConnectionButtons()
    {
        var connected = _securityBridge is not null && _securityBridge.HasActiveMultiplayerPeer;
        var isHost = _securityBridge is not null && _securityBridge.IsHostAuthority;

        _hostButton.Disabled = connected;
        _joinButton.Disabled = connected;
        _addressEdit.Editable = !connected;
        _portEdit.Editable = !connected;
        _disconnectButton.Disabled = !connected;
        _applyNameButton.Disabled = !connected;

        foreach (var btn in _themeCardButtons.Values)
        {
            btn.Disabled = connected && !isHost;
        }

        var canEditRoles = isHost && _securityBridge?.CurrentPhaseSnapshot.Phase == GamePhase.Lobby;
        _resetPresetButton.Disabled = !canEditRoles;
        foreach (var row in _roleSetupRows.Values)
        {
            row.MinusBtn.Disabled = !canEditRoles;
            row.PlusBtn.Disabled = !canEditRoles;
        }

        foreach (var pBtn in _timerPresetButtons.Values)
        {
            pBtn.Disabled = !canEditRoles;
        }

        _dayMinusButton.Disabled = !canEditRoles;
        _dayPlusButton.Disabled = !canEditRoles;
        _nightMinusButton.Disabled = !canEditRoles;
        _nightPlusButton.Disabled = !canEditRoles;
        _nightPredatorVoiceButton.Disabled = !canEditRoles;

        if (_securityBridge is not null)
        {
            RefreshTimerConfigUi(_securityBridge.CurrentTimerConfig);
            RefreshVoiceSettingsUi(_securityBridge.CurrentVoiceSettings);
        }

        _startGameButton.Visible = isHost;
        if (isHost && _securityBridge is not null)
        {
            var count = _securityBridge.PublicPlayers.Count;
            _startGameButton.Text = RolePresetTable.IsSupportedPlayerCount(count)
                ? $"게임 시작 ({count}명)"
                : $"게임 시작 ({count}/{RolePresetTable.MinPlayers}명)";
        }
    }

    private void RefreshPlayerList(IEnumerable<LobbyPlayerInfo> players)
    {
        foreach (var child in _playerListContainer.GetChildren())
        {
            child.QueueFree();
        }

        var localPeerId = _securityBridge?.LocalPeerId ?? 0L;
        var count = 0;

        foreach (var player in players)
        {
            count++;
            var card = new PanelContainer { Name = $"PlayerCard_{player.PeerId}" };
            var cardStyle = new StyleBoxFlat
            {
                BgColor = new Color(0.05f, 0.14f, 0.24f, 0.60f),
                BorderColor = player.PeerId == localPeerId
                    ? new Color(1.0f, 0.88f, 0.30f, 1.0f)
                    : new Color(0.58f, 0.88f, 1.00f, 0.55f)
            };
            cardStyle.SetBorderWidthAll(2);
            cardStyle.SetCornerRadiusAll(10);
            cardStyle.SetContentMarginAll(6f);
            card.AddThemeStyleboxOverride("panel", cardStyle);

            var row = new HBoxContainer();
            row.AddThemeConstantOverride("separation", 8);
            card.AddChild(row);

            var skinDef = _themeManager?.GetSkinDefinition(player.SkinId);
            var avatar = new TextureRect
            {
                Texture = skinDef?.SpriteTexture ?? ArtTextureLoader.LoadSkinTexture(player.SkinId),
                CustomMinimumSize = new Vector2(44, 44),
                ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
                StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
                TextureFilter = TextureFilterEnum.LinearWithMipmaps
            };
            row.AddChild(avatar);

            var textCol = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
            row.AddChild(textCol);

            var tags = new List<string>();
            if (player.PeerId == SessionSecurityBridge.HostPeerId) tags.Add("HOST");
            if (player.PeerId == localPeerId) tags.Add("나");
            var suffix = tags.Count > 0 ? $" [{string.Join(",", tags)}]" : string.Empty;

            var nameLbl = new Label { Text = $"{player.DisplayName}{suffix}", ClipText = true };
            nameLbl.AddThemeFontSizeOverride("font_size", 15);
            textCol.AddChild(nameLbl);

            var skinLbl = new Label
            {
                Text = skinDef?.DisplayName ?? SealSkinCatalog.GetDefaultSkinName(player.SkinId)
            };
            skinLbl.AddThemeFontSizeOverride("font_size", 13);
            skinLbl.AddThemeColorOverride("font_color", new Color(0.75f, 0.90f, 1.0f, 0.85f));
            textCol.AddChild(skinLbl);

            _playerListContainer.AddChild(card);
        }

        if (count == 0)
        {
            _playerListContainer.AddChild(new Label { Text = "방 만들기 또는 참가를 눌러주세요." });
        }

        _playerCountLabel.Text = $"접속 물범 ({count}/{RolePresetTable.MaxPlayers})";
    }

    private void RefreshRoleSetupRows(CustomRoleSetup setup)
    {
        foreach (var (role, widgets) in _roleSetupRows)
        {
            var cfg = _themeManager?.GetRoleConfig(role);
            widgets.Icon.Texture = cfg?.IconTexture;
            widgets.NameLabel.Text = cfg is not null && !string.IsNullOrWhiteSpace(cfg.DisplayName)
                ? cfg.DisplayName
                : role.ToString();
            widgets.CountLabel.Text = setup.GetCount(role).ToString();
        }

        var connectedCount = _securityBridge?.PublicPlayers.Count ?? 0;
        var validation = _stateMachine?.ValidateCurrentRoleSetup();
        if (validation is null)
        {
            _roleSetupStatusLabel.Text = $"총합 {setup.TotalCount}명";
            return;
        }

        _roleSetupStatusLabel.Text = validation.IsValid
            ? $"✓ 조합 유효 ({setup.TotalCount}/{connectedCount}명 | 포식자 {setup.PredatorFactionCount} : 시민 {setup.CitizenFactionCount})"
            : $"⚠ {validation.Messages[0]}";

        if (_themeManager?.CurrentTheme is not null)
        {
            _roleSetupStatusLabel.AddThemeColorOverride(
                "font_color",
                validation.IsValid ? _themeManager.CurrentTheme.AccentColor : _themeManager.CurrentTheme.DangerColor);
        }
    }

    private void RefreshTimerConfigUi(MatchTimerConfig config)
    {
        _timerSummaryLabel.Text = config.FormatPresetSummary();
        _dayValueLabel.Text = MatchTimerConfig.FormatClockSeconds(config.DayDiscussionSeconds);
        _nightValueLabel.Text = MatchTimerConfig.FormatClockSeconds(config.NightSeconds);

        var activePreset = config.DetectPreset();
        foreach (var (preset, btn) in _timerPresetButtons)
        {
            var isSelected = preset == activePreset;
            btn.Modulate = isSelected
                ? new Color(1.0f, 0.94f, 0.50f, 1.0f)
                : new Color(0.82f, 0.88f, 0.96f, 0.88f);
        }
    }

    private void RefreshVoiceSettingsUi(VoiceRoomSettings settings)
    {
        var enabled = settings.AllowNightPredatorVoice;
        _nightPredatorVoiceButton.Text = enabled ? "ON" : "OFF";
        _nightPredatorVoiceButton.Modulate = enabled
            ? new Color(0.42f, 1.0f, 0.72f, 1.0f)
            : new Color(0.95f, 0.56f, 0.58f, 0.90f);
    }

    private bool TryValidateNickname(bool allowEmpty, out string? nickname, out string errorMessage)
    {
        var raw = _nicknameEdit.Text.Trim();
        if (string.IsNullOrEmpty(raw))
        {
            nickname = null;
            if (allowEmpty)
            {
                errorMessage = string.Empty;
                return true;
            }

            errorMessage = "변경할 닉네임을 입력해 주세요.";
            return false;
        }

        if (raw.Length > 16)
        {
            nickname = null;
            errorMessage = "닉네임은 16자 이내로 입력해 주세요.";
            return false;
        }

        nickname = raw;
        errorMessage = string.Empty;
        return true;
    }

    private bool TryValidateAddress(out string address, out string errorMessage)
    {
        var raw = _addressEdit.Text.Trim();
        if (string.IsNullOrEmpty(raw))
        {
            address = "127.0.0.1";
            errorMessage = string.Empty;
            return true;
        }

        if (raw.Contains(' ') || raw.Contains('\t') || raw.Length > 64)
        {
            address = string.Empty;
            errorMessage = "올바른 IP 주소 또는 호스트명을 입력해 주세요 (예: 127.0.0.1).";
            return false;
        }

        address = raw;
        errorMessage = string.Empty;
        return true;
    }

    private bool TryParsePort(out int port) =>
        int.TryParse(_portEdit.Text.Trim(), out port) && port is >= 1 and <= 65535;

    private void ShowError(string message)
    {
        _errorLabel.Text = $"[안내] {message}";
        _errorLabel.Visible = true;
    }

    private void ClearError()
    {
        _errorLabel.Text = string.Empty;
        _errorLabel.Visible = false;
    }
}
