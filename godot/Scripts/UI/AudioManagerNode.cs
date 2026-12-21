using System;
using System.Collections.Generic;
using Game.Domain;
using Game.Network;
using Game.Theme;
using Godot;

namespace Game.UI;

/// <summary>
/// 게임 오디오 버스(Master / BGM / SFX / Voice) 초기화, 0.85초 BGM 크로스페이드,
/// 풀링 기반 SFX 재생 및 보안 격리 준수 이벤트 사운드 트리거를 담당하는 오디오 매니저 노드.
/// - Voice 버스를 Master 하위에 미리 확보해 Phase 7-2 음성 채팅이 즉시 연결되도록 설계한다.
/// - SessionSecurityBridge의 로컬 수신 이벤트만 구독하므로 타인의 비밀 밤 행동이나
///   권한 없는 [포식자 밀담]/[관전] 채널에서는 절대 SFX가 재생되지 않는다.
/// </summary>
[GlobalClass]
public partial class AudioManagerNode : Node
{
    public const string MasterBusName = "Master";
    public const string BgmBusName = "BGM";
    public const string SfxBusName = "SFX";
    public const string VoiceBusName = "Voice";

    private const float BgmCrossfadeSeconds = 0.85f;
    // Master=85% / BGM=65% / SFX=80% / Voice=100% 기본값에서 음성 대화가 선명히 들리도록 BGM/SFX 마스터링 헤드룸 확보
    private const float BgmNominalDb = -8.5f;
    private const float SfxNominalDb = -2.5f;
    private const float SilentDb = -48.0f;
    private const int SfxPoolSize = 8;

    private SessionSecurityBridge? _securityBridge;
    private ThemeManager? _themeManager;

    private AudioStreamPlayer _bgmPlayerA = null!;
    private AudioStreamPlayer _bgmPlayerB = null!;
    private bool _bgmUsingA = true;
    private Tween? _bgmCrossfadeTween;

    private readonly List<AudioStreamPlayer> _sfxPool = new(SfxPoolSize);
    private int _sfxNextIndex;

    private GamePhase _currentPhase = GamePhase.Lobby;
    private string _currentThemeId = SealThemeFactory.ArcticThemeId;
    private GameOutcome? _lastResultOutcome;
    private string? _activeBgmKey;
    private int _lastCountdownTickSecond = -1;
    private int _lastEarlySkipAgreedCount;
    private bool _hasInitializedTheme;
    private bool _isBuilt;

    public string? ActiveBgmKey => _activeBgmKey;
    public string? LastPlayedSfxKey { get; private set; }
    public int PlayedSfxCount { get; private set; }
    public bool AudioBusesReady { get; private set; }

    public override void _Ready()
    {
        EnsureBuilt();
    }

    public override void _ExitTree()
    {
        _bgmCrossfadeTween?.Kill();
        Unsubscribe();
    }

    public void Initialize(SessionSecurityBridge securityBridge, ThemeManager themeManager)
    {
        EnsureBuilt();
        Unsubscribe();

        _securityBridge = securityBridge;
        _themeManager = themeManager;

        _securityBridge.OnPhaseChanged += HandlePhaseChanged;
        _securityBridge.OnTimerUpdated += HandleTimerUpdated;
        _securityBridge.OnLocalRoleAssigned += HandleLocalRoleAssigned;
        _securityBridge.OnPublicNightReportReceived += HandlePublicNightReport;
        _securityBridge.OnPublicDayVoteReportReceived += HandlePublicDayVoteReport;
        _securityBridge.OnGameResultReceived += HandleGameResult;
        _securityBridge.OnChatMessageReceived += HandleChatMessageReceived;
        _securityBridge.OnQuickPingReceived += HandleQuickPingReceived;
        _securityBridge.OnEarlyVoteSkipUpdated += HandleEarlyVoteSkipUpdated;
        _securityBridge.OnMatchReset += HandleMatchReset;
        _themeManager.OnThemeChanged += HandleThemeChanged;

        _currentPhase = _securityBridge.CurrentPhaseSnapshot.Phase;
        _currentThemeId = _themeManager.CurrentTheme?.ThemeId ?? SealThemeFactory.ArcticThemeId;
        _hasInitializedTheme = true;

        UpdateBgmForCurrentState(crossfade: false);
    }

    public static void EnsureAudioBuses()
    {
        EnsureSubBus(BgmBusName);
        EnsureSubBus(SfxBusName);
        EnsureSubBus(VoiceBusName);
    }

    public static void ApplyBusVolumeAndMute(string busName, float linear01, bool muted)
    {
        var idx = AudioServer.GetBusIndex(busName);
        if (idx < 0)
        {
            return;
        }

        var clamped = Mathf.Clamp(linear01, 0f, 1f);
        AudioServer.SetBusVolumeLinear(idx, clamped);
        AudioServer.SetBusMute(idx, muted || clamped <= 0.0001f);
    }

    public static bool HasRequiredAudioBuses() =>
        AudioServer.GetBusIndex(MasterBusName) >= 0 &&
        AudioServer.GetBusIndex(BgmBusName) >= 0 &&
        AudioServer.GetBusIndex(SfxBusName) >= 0 &&
        AudioServer.GetBusIndex(VoiceBusName) >= 0;

    #region Public UI SFX Triggers (Local Actions Only)

    public void PlayUiClick() =>
        PlaySfxKey(AudioAssetLoader.SfxUiClick, _themeManager?.CurrentTheme?.ButtonClickSfx);

    public void PlaySkinSelect() =>
        PlaySfxKey(AudioAssetLoader.SfxSkinSelect);

    public void PlayNightTargetSelect() =>
        PlaySfxKey(AudioAssetLoader.SfxNightTarget);

    public void PlayVoteSubmit() =>
        PlaySfxKey(AudioAssetLoader.SfxVoteSubmit);

    public void PlayTestSfx() =>
        PlaySfxKey(AudioAssetLoader.SfxPhaseDay);

    #endregion

    private void EnsureBuilt()
    {
        if (_isBuilt)
        {
            return;
        }

        _isBuilt = true;
        EnsureAudioBuses();
        AudioBusesReady = HasRequiredAudioBuses();

        _bgmPlayerA = new AudioStreamPlayer
        {
            Name = "BgmPlayerA",
            Bus = BgmBusName,
            VolumeDb = BgmNominalDb
        };
        AddChild(_bgmPlayerA);

        _bgmPlayerB = new AudioStreamPlayer
        {
            Name = "BgmPlayerB",
            Bus = BgmBusName,
            VolumeDb = SilentDb
        };
        AddChild(_bgmPlayerB);

        for (var i = 0; i < SfxPoolSize; i++)
        {
            var player = new AudioStreamPlayer
            {
                Name = $"SfxPlayer_{i}",
                Bus = SfxBusName,
                VolumeDb = SfxNominalDb
            };
            AddChild(player);
            _sfxPool.Add(player);
        }
    }

    private static void EnsureSubBus(string busName)
    {
        if (AudioServer.GetBusIndex(busName) >= 0)
        {
            return;
        }

        var index = AudioServer.BusCount;
        AudioServer.AddBus(index);
        AudioServer.SetBusName(index, busName);
        AudioServer.SetBusSend(index, MasterBusName);
    }

    private void Unsubscribe()
    {
        if (_securityBridge is not null)
        {
            _securityBridge.OnPhaseChanged -= HandlePhaseChanged;
            _securityBridge.OnTimerUpdated -= HandleTimerUpdated;
            _securityBridge.OnLocalRoleAssigned -= HandleLocalRoleAssigned;
            _securityBridge.OnPublicNightReportReceived -= HandlePublicNightReport;
            _securityBridge.OnPublicDayVoteReportReceived -= HandlePublicDayVoteReport;
            _securityBridge.OnGameResultReceived -= HandleGameResult;
            _securityBridge.OnChatMessageReceived -= HandleChatMessageReceived;
            _securityBridge.OnQuickPingReceived -= HandleQuickPingReceived;
            _securityBridge.OnEarlyVoteSkipUpdated -= HandleEarlyVoteSkipUpdated;
            _securityBridge.OnMatchReset -= HandleMatchReset;
        }

        if (_themeManager is not null)
        {
            _themeManager.OnThemeChanged -= HandleThemeChanged;
        }
    }

    #region Event Handlers (Strictly Scoped to Locally Visible Events)

    private void HandleThemeChanged(ThemeData theme)
    {
        var changed = !string.Equals(_currentThemeId, theme.ThemeId, StringComparison.Ordinal);
        _currentThemeId = theme.ThemeId;
        if (_hasInitializedTheme && changed)
        {
            PlaySfxKey(AudioAssetLoader.SfxThemeSwitch);
            UpdateBgmForCurrentState(crossfade: true);
        }
    }

    private void HandleMatchReset()
    {
        _lastResultOutcome = null;
        _lastCountdownTickSecond = -1;
        _lastEarlySkipAgreedCount = 0;
    }

    private void HandlePhaseChanged(PhaseSnapshot snapshot)
    {
        var phaseChanged = _currentPhase != snapshot.Phase;
        _currentPhase = snapshot.Phase;

        if (!phaseChanged)
        {
            return;
        }

        _lastCountdownTickSecond = -1;
        _lastEarlySkipAgreedCount = 0;

        if (snapshot.Phase == GamePhase.Lobby)
        {
            _lastResultOutcome = null;
        }

        switch (snapshot.Phase)
        {
            case GamePhase.Night:
                PlaySfxKey(AudioAssetLoader.SfxPhaseNight, _themeManager?.CurrentTheme?.PhaseTransitionSfx);
                break;
            case GamePhase.DayDiscussion:
                PlaySfxKey(AudioAssetLoader.SfxPhaseDay, _themeManager?.CurrentTheme?.PhaseTransitionSfx);
                break;
            case GamePhase.DayVote:
                PlaySfxKey(AudioAssetLoader.SfxPhaseVote, _themeManager?.CurrentTheme?.PhaseTransitionSfx);
                break;
        }

        UpdateBgmForCurrentState(crossfade: true);
    }

    private void HandleTimerUpdated(float remainingSeconds)
    {
        if (_currentPhase is not (GamePhase.Night or GamePhase.DayDiscussion or GamePhase.DayVote))
        {
            return;
        }

        if (remainingSeconds <= 0f || remainingSeconds > 10.0f)
        {
            return;
        }

        var tickSecond = (int)MathF.Ceiling(remainingSeconds);
        if (tickSecond is >= 1 and <= 10 && tickSecond != _lastCountdownTickSecond)
        {
            _lastCountdownTickSecond = tickSecond;
            PlaySfxKey(AudioAssetLoader.SfxCountdownTick, pitchScale: tickSecond <= 3 ? 1.12f : 1.0f);
        }
    }

    private void HandleLocalRoleAssigned(ClientRoleAssignment assignment)
    {
        PlaySfxKey(AudioAssetLoader.SfxCardFlip);
    }

    private void HandlePublicNightReport(PublicNightReport report)
    {
        if (report.DeadPlayerIds.Count > 0)
        {
            PlaySfxKey(AudioAssetLoader.SfxElimination, _themeManager?.CurrentTheme?.EliminationSfx);
        }
    }

    private void HandlePublicDayVoteReport(PublicDayVoteReport report)
    {
        if (report.EliminatedPlayerId.HasValue)
        {
            PlaySfxKey(AudioAssetLoader.SfxElimination, _themeManager?.CurrentTheme?.EliminationSfx);
        }
    }

    private void HandleGameResult(GameResultReport report)
    {
        _lastResultOutcome = report.Outcome;

        var localPeerId = _securityBridge?.LocalPeerId ?? 0L;
        var localWon = report.Outcome == GameOutcome.CitizenWin;
        foreach (var revealed in report.RevealedRoles)
        {
            if (revealed.PlayerId == localPeerId)
            {
                localWon = report.WinningFaction.HasValue && revealed.TrueRole.GetFaction() == report.WinningFaction.Value;
                break;
            }
        }

        PlaySfxKey(localWon ? AudioAssetLoader.SfxVictory : AudioAssetLoader.SfxDefeat);
        UpdateBgmForCurrentState(crossfade: true);
    }

    private void HandleChatMessageReceived(ChatMessagePacket packet)
    {
        // 보안 불변 조건: SessionSecurityBridge가 권한 검증 후 본 피어에게 실제 전달한 채팅에서만 재생
        PlaySfxKey(AudioAssetLoader.SfxPingChat, pitchScale: packet.Channel == ChatChannel.PredatorNight ? 0.86f : 1.0f);
    }

    private void HandleQuickPingReceived(QuickPingPacket packet)
    {
        if (packet.PingType == QuickPingType.Suspect)
        {
            PlaySfxKey(AudioAssetLoader.SfxPingSuspect);
        }
        else
        {
            PlaySfxKey(AudioAssetLoader.SfxPingChat, pitchScale: 1.08f);
        }
    }

    private void HandleEarlyVoteSkipUpdated(EarlyVoteSkipSnapshot snapshot)
    {
        if (_currentPhase == GamePhase.DayDiscussion && snapshot.AgreedCount > _lastEarlySkipAgreedCount)
        {
            PlaySfxKey(AudioAssetLoader.SfxEarlySkip);
        }

        _lastEarlySkipAgreedCount = snapshot.AgreedCount;
    }

    #endregion

    #region BGM Crossfade & SFX Pool Playback

    private void UpdateBgmForCurrentState(bool crossfade)
    {
        var isAquarium = string.Equals(_currentThemeId, SealThemeFactory.AquariumThemeId, StringComparison.OrdinalIgnoreCase);
        var theme = _themeManager?.CurrentTheme;

        string bgmKey;
        AudioStream? themeOverride = null;

        switch (_currentPhase)
        {
            case GamePhase.Night:
                bgmKey = AudioAssetLoader.BgmNight;
                themeOverride = theme?.NightBgm;
                break;
            case GamePhase.DayDiscussion:
                bgmKey = isAquarium ? AudioAssetLoader.BgmDayAquarium : AudioAssetLoader.BgmDayArctic;
                themeOverride = theme?.DayBgm;
                break;
            case GamePhase.DayVote:
                bgmKey = AudioAssetLoader.BgmVote;
                break;
            case GamePhase.Result:
                bgmKey = _lastResultOutcome == GameOutcome.PredatorWin
                    ? AudioAssetLoader.BgmResultPredator
                    : AudioAssetLoader.BgmResultCitizen;
                break;
            default:
                bgmKey = isAquarium ? AudioAssetLoader.BgmLobbyAquarium : AudioAssetLoader.BgmLobbyArctic;
                themeOverride = theme?.LobbyBgm;
                break;
        }

        if (string.Equals(_activeBgmKey, bgmKey, StringComparison.Ordinal) && GetActiveBgmPlayer().Playing)
        {
            return;
        }

        _activeBgmKey = bgmKey;
        var nextStream = themeOverride ?? AudioAssetLoader.LoadOrCreateBgm(bgmKey);
        CrossfadeBgmTo(nextStream, crossfade);
    }

    private void CrossfadeBgmTo(AudioStream nextStream, bool crossfade)
    {
        var oldPlayer = GetActiveBgmPlayer();
        var newPlayer = _bgmUsingA ? _bgmPlayerB : _bgmPlayerA;
        _bgmUsingA = !_bgmUsingA;

        _bgmCrossfadeTween?.Kill();

        if (!crossfade || !IsInsideTree() || !oldPlayer.Playing)
        {
            oldPlayer.Stop();
            oldPlayer.VolumeDb = SilentDb;
            newPlayer.Stream = nextStream;
            newPlayer.VolumeDb = BgmNominalDb;
            newPlayer.Play();
            return;
        }

        newPlayer.Stream = nextStream;
        newPlayer.VolumeDb = SilentDb;
        newPlayer.Play();

        _bgmCrossfadeTween = CreateTween();
        _bgmCrossfadeTween.SetParallel(true);
        _bgmCrossfadeTween.TweenProperty(newPlayer, "volume_db", BgmNominalDb, BgmCrossfadeSeconds)
            .SetTrans(Tween.TransitionType.Sine)
            .SetEase(Tween.EaseType.Out);
        _bgmCrossfadeTween.TweenProperty(oldPlayer, "volume_db", SilentDb, BgmCrossfadeSeconds)
            .SetTrans(Tween.TransitionType.Sine)
            .SetEase(Tween.EaseType.In);
        _bgmCrossfadeTween.Chain().TweenCallback(Callable.From(() =>
        {
            oldPlayer.Stop();
            oldPlayer.VolumeDb = SilentDb;
        }));
    }

    private AudioStreamPlayer GetActiveBgmPlayer() =>
        _bgmUsingA ? _bgmPlayerA : _bgmPlayerB;

    private void PlaySfxKey(string sfxKey, AudioStream? themeOverride = null, float pitchScale = 1.0f)
    {
        if (!_isBuilt || _sfxPool.Count == 0)
        {
            return;
        }

        var stream = themeOverride ?? AudioAssetLoader.LoadOrCreateSfx(sfxKey);
        var player = AcquireSfxPlayer();
        player.Stream = stream;
        player.PitchScale = Mathf.Clamp(pitchScale, 0.6f, 1.5f);
        player.Play();

        LastPlayedSfxKey = sfxKey;
        PlayedSfxCount++;
    }

    private AudioStreamPlayer AcquireSfxPlayer()
    {
        foreach (var player in _sfxPool)
        {
            if (!player.Playing)
            {
                return player;
            }
        }

        var selected = _sfxPool[_sfxNextIndex % _sfxPool.Count];
        _sfxNextIndex = (_sfxNextIndex + 1) % _sfxPool.Count;
        return selected;
    }

    #endregion
}
