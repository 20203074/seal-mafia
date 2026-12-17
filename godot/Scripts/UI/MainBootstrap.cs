using Game.Network;
using Game.TestAutomation;
using Game.Theme;
using Godot;

namespace Game.UI;

/// <summary>
/// 에디터 수작업 없이 메인 씬의 핵심 노드(ThemeManager, SessionSecurityBridge, GameStateMachine)와
/// 2D 원형 테이블 탑 UI 뷰들을 모든 피어에서 동일한 고정 노드 이름으로 생성·연결하는 진입 부트스트랩 노드.
/// - NightLogView는 우측 반투명 오버레이 드로어(기본 접힘)로 배치해 원형 테이블이 항상 화면 정중앙을 차지하도록 한다.
/// </summary>
[GlobalClass]
public partial class MainBootstrap : Control
{
    public const string ThemeManagerNodeName = "ThemeManager";
    public const string SecurityBridgeNodeName = "SessionSecurityBridge";
    public const string StateMachineNodeName = "GameStateMachine";
    public const string StageBackdropNodeName = "StageBackdropNode";
    public const string AudioManagerNodeName = "AudioManagerNode";
    public const string VoiceChatManagerNodeName = "VoiceChatManagerNode";
    public const string ThemeApplierNodeName = "ThemeApplier";
    public const string LobbyPanelNodeName = "LobbyPanelView";
    public const string TableHudNodeName = "TableHudView";
    public const string NightLogNodeName = "NightLogView";
    public const string SettingsModalNodeName = "SettingsModalView";

    private SessionSecurityBridge? _securityBridge;
    private LobbyPanelView? _lobbyPanelView;
    private TableHudView? _tableHudView;
    private NightLogView? _nightLogView;
    private SettingsModalView? _settingsModalView;

    public override void _Ready()
    {
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);

        // 1. 무대 테마 2종 준비 (북극 유빙 마을 / 탈출! 아쿠아리움)
        var arcticTheme = SealThemeFactory.LoadOrCreateDefaultSealTheme();
        var aquariumTheme = SealThemeFactory.CreateAquariumTheme();

        // 2. 핵심 3계층 노드를 모든 피어에서 동일한 고정 노드 이름으로 생성 (RPC 경로 일치 보장)
        var themeManager = new ThemeManager
        {
            Name = ThemeManagerNodeName,
            DefaultTheme = arcticTheme,
            AvailableThemes = [arcticTheme, aquariumTheme],
            AvailableSkins = SealSkinCatalog.CreateDefaultSkinArray()
        };
        AddChild(themeManager);

        var securityBridge = new SessionSecurityBridge
        {
            Name = SecurityBridgeNodeName
        };
        AddChild(securityBridge);
        _securityBridge = securityBridge;

        // GameStateMachine._Ready()에서 이벤트 구독이 즉시 동작하도록 AddChild 이전에 참조 주입
        var stateMachine = new GameStateMachine
        {
            Name = StateMachineNodeName,
            SecurityBridge = securityBridge,
            ThemeManager = themeManager
        };
        AddChild(stateMachine);

        var isAutoPlay = AutoPlayScenarioRunner.IsAutoPlayRequested();
        var preserveWindow = HasCmdlineUserFlag("--preserve-window");

        // 3. 2D 셰이더 무대 배경 + 오디오 매니저(Master/BGM/SFX/Voice) + 사용자 설정 로드
        var stageBackdrop = new StageBackdropNode
        {
            Name = StageBackdropNodeName
        };
        AddChild(stageBackdrop);
        stageBackdrop.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);

        var settingsStore = new UserSettingsStore(isAutoPlayMode: isAutoPlay, preserveStartupWindow: preserveWindow);
        settingsStore.Load();
        settingsStore.ApplyAudioSettings();
        settingsStore.ApplyDisplaySettings(isStartup: true);

        var audioManager = new AudioManagerNode
        {
            Name = AudioManagerNodeName
        };
        AddChild(audioManager);

        var voiceChatManager = new VoiceChatManagerNode
        {
            Name = VoiceChatManagerNodeName
        };
        AddChild(voiceChatManager);

        // 4. 전체 폭 메인 스테이지 (로비/원형 테이블이 항상 화면 정중앙 100% 점유)
        var rootMargin = new MarginContainer
        {
            Name = "RootMargin"
        };
        rootMargin.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        rootMargin.AddThemeConstantOverride("margin_left", 10);
        rootMargin.AddThemeConstantOverride("margin_top", 10);
        rootMargin.AddThemeConstantOverride("margin_right", 10);
        rootMargin.AddThemeConstantOverride("margin_bottom", 10);
        AddChild(rootMargin);

        var mainStageContainer = new VBoxContainer
        {
            Name = "MainStageContainer",
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill
        };
        rootMargin.AddChild(mainStageContainer);

        var lobbyPanelView = new LobbyPanelView
        {
            Name = LobbyPanelNodeName
        };
        mainStageContainer.AddChild(lobbyPanelView);
        _lobbyPanelView = lobbyPanelView;

        var tableHudView = new TableHudView
        {
            Name = TableHudNodeName
        };
        mainStageContainer.AddChild(tableHudView);
        _tableHudView = tableHudView;

        // 5. 우측 반투명 오버레이 드로어형 사건·채팅 피드 (기본 접힘, 테이블을 밀어내지 않음)
        var nightLogView = new NightLogView
        {
            Name = NightLogNodeName,
            AnchorLeft = 1.0f,
            AnchorRight = 1.0f,
            AnchorTop = 0.0f,
            AnchorBottom = 1.0f,
            OffsetLeft = -325f,
            OffsetRight = -12f,
            OffsetTop = 68f,
            OffsetBottom = -112f,
            Visible = false
        };
        AddChild(nightLogView);
        _nightLogView = nightLogView;

        lobbyPanelView.OnToggleFeedRequested += ToggleFeedVisibility;
        lobbyPanelView.OnToggleSettingsRequested += ToggleSettingsVisibility;
        tableHudView.OnToggleFeedRequested += ToggleFeedVisibility;
        tableHudView.OnToggleSettingsRequested += ToggleSettingsVisibility;
        nightLogView.OnCollapseRequested += ToggleFeedVisibility;
        nightLogView.OnUnreadCountChanged += HandleFeedUnreadCountChanged;

        // 5-B. 인게임 설정 모달 오버레이 (우측 상단 ⚙ 설정 버튼 또는 ESC 키로 토글)
        var settingsModalView = new SettingsModalView
        {
            Name = SettingsModalNodeName
        };
        AddChild(settingsModalView);
        _settingsModalView = settingsModalView;

        // 6. ThemeApplier·AudioManager·전체 뷰 바인딩
        var themeApplier = new ThemeApplier
        {
            Name = ThemeApplierNodeName
        };
        AddChild(themeApplier);

        themeApplier.Initialize(
            themeManager,
            securityBridge,
            themeRoot: this,
            stageBackdrop);

        audioManager.Initialize(securityBridge, themeManager);
        voiceChatManager.Initialize(securityBridge, settingsStore, isAutoPlayMode: isAutoPlay);
        settingsModalView.Initialize(securityBridge, themeManager, audioManager, settingsStore, voiceChatManager);
        lobbyPanelView.Initialize(securityBridge, stateMachine, themeManager, audioManager);
        tableHudView.Initialize(securityBridge, stateMachine, themeManager, audioManager, voiceChatManager, settingsStore);
        nightLogView.Initialize(securityBridge, themeManager);
        SyncFeedBadges();

        // 7. 로컬 멀티 인스턴스 식별용 창 제목 갱신 및 로비↔테이블 화면 배타적 가시성 방어 동기화
        securityBridge.OnSessionStarted += HandleSessionStarted;
        securityBridge.OnSessionDisconnected += HandleSessionDisconnected;
        securityBridge.OnPhaseChanged += HandleAuthoritativePhaseVisibility;
        UpdateWindowTitle("물범마피아 (Seal Mafia)");

        // 8. E2E 자동 테스트 모드(--autoplay 사용자 인자 존재 시에만 활성화, 일반 F5 실행 시 동작 0)
        if (isAutoPlay)
        {
            var autoPlayRunner = new AutoPlayScenarioRunner
            {
                Name = "AutoPlayScenarioRunner"
            };
            AddChild(autoPlayRunner);
            autoPlayRunner.Initialize(
                securityBridge,
                stateMachine,
                themeManager,
                lobbyPanelView,
                tableHudView,
                nightLogView,
                settingsModalView,
                audioManager,
                voiceChatManager);
        }
    }

    public override void _ExitTree()
    {
        if (_lobbyPanelView is not null)
        {
            _lobbyPanelView.OnToggleFeedRequested -= ToggleFeedVisibility;
            _lobbyPanelView.OnToggleSettingsRequested -= ToggleSettingsVisibility;
        }

        if (_tableHudView is not null)
        {
            _tableHudView.OnToggleFeedRequested -= ToggleFeedVisibility;
            _tableHudView.OnToggleSettingsRequested -= ToggleSettingsVisibility;
        }

        if (_nightLogView is not null)
        {
            _nightLogView.OnCollapseRequested -= ToggleFeedVisibility;
            _nightLogView.OnUnreadCountChanged -= HandleFeedUnreadCountChanged;
        }

        if (_securityBridge is not null)
        {
            _securityBridge.OnSessionStarted -= HandleSessionStarted;
            _securityBridge.OnSessionDisconnected -= HandleSessionDisconnected;
            _securityBridge.OnPhaseChanged -= HandleAuthoritativePhaseVisibility;
        }
    }

    private void ToggleSettingsVisibility()
    {
        _settingsModalView?.Toggle();
    }

    private void ToggleFeedVisibility()
    {
        if (_nightLogView is null)
        {
            return;
        }

        _nightLogView.SetDrawerVisible(!_nightLogView.Visible);
        SyncFeedBadges();
    }

    private void HandleFeedUnreadCountChanged(int unreadCount)
    {
        SyncFeedBadges();
    }

    private void SyncFeedBadges()
    {
        if (_nightLogView is null)
        {
            return;
        }

        _lobbyPanelView?.UpdateFeedToggleBadge(_nightLogView.Visible, _nightLogView.UnreadCount);
        _tableHudView?.UpdateFeedToggleBadge(_nightLogView.Visible, _nightLogView.UnreadCount);
    }

    private void HandleAuthoritativePhaseVisibility(PhaseSnapshot snapshot)
    {
        var isLobby = snapshot.Phase == GamePhase.Lobby;
        if (_lobbyPanelView is not null && _lobbyPanelView.Visible != isLobby)
        {
            _lobbyPanelView.Visible = isLobby;
        }

        if (_tableHudView is not null && _tableHudView.Visible == isLobby)
        {
            _tableHudView.Visible = !isLobby;
        }
    }

    private void HandleSessionStarted(long peerId, bool isHost)
    {
        var roleLabel = isHost ? "HOST" : "CLIENT";
        UpdateWindowTitle($"Seal Mafia — {roleLabel} (Peer {peerId})");
    }

    private void HandleSessionDisconnected()
    {
        UpdateWindowTitle("물범마피아 (Seal Mafia)");
    }

    private static bool HasCmdlineUserFlag(string flag)
    {
        foreach (var arg in OS.GetCmdlineUserArgs())
        {
            if (string.Equals(arg, flag, System.StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private void UpdateWindowTitle(string title)
    {
        var window = GetWindow();
        if (window is not null)
        {
            window.Title = title;
        }
    }
}
