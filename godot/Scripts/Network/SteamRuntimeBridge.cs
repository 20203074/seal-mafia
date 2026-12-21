using System;
using Game.Domain;
using Godot;

namespace Game.Network;

/// <summary>
/// GodotSteam GDExtension을 정적 참조 없이 런타임 안전 감지·동적 호출하는 브리지.
/// - GodotSteam 미설치, Steam 클라이언트 미실행, 또는 --autoplay 환경에서도 절대 크래시하지 않고
///   IsAvailable = false와 명확한 한국어 사유를 반환한다.
/// - 개발 테스트 기본 AppID는 480(Spacewar)이며, 정식 출시 전 반드시 환경변수(SEAL_MAFIA_STEAM_APP_ID)
///   또는 steam_config.cfg / steam_appid.txt를 정식 Steam AppID로 교체해야 한다.
/// </summary>
public sealed class SteamRuntimeBridge
{
    public const string SteamSingletonName = "Steam";
    public const string SteamPeerClassName = "SteamMultiplayerPeer";
    public const string AppIdEnvVarName = "SEAL_MAFIA_STEAM_APP_ID";
    public const string ConfigFileResPath = "res://steam_config.cfg";
    public const string ConfigFileUserPath = "user://steam_config.cfg";

    /// <summary>
    /// 개발용 기본 테스트 AppID (480 = Spacewar).
    /// [정식 출시 전 필수] 실제 출시 시 게임 전용 Steam AppID로 교체하거나 SEAL_MAFIA_STEAM_APP_ID / steam_config.cfg를 설정할 것.
    /// </summary>
    public const uint DevelopmentFallbackAppId = 480;

    // Steamworks ELobbyType 상수 (GodotSteam 표준 값)
    // 참고: CodeOnly(6자리 방 코드 검색)는 Steamworks의 requestLobbyList 검색을 허용하기 위해
    // Steam 레벨 타입을 Public(2)으로 생성하되 메타데이터 visibility="code_only"로 공개 브라우저 목록에서 제외한다.
    private const int SteamLobbyTypeFriendsOnly = 1;
    private const int SteamLobbyTypePublic = 2;

    // Steamworks ELobbyComparison.Equal (0), ELobbyDistanceFilter.Worldwide (3)
    private const int LobbyComparisonEqual = 0;
    private const int LobbyDistanceWorldwide = 3;

    private GodotObject? _steamSingleton;

    public bool IsAvailable { get; private set; }
    public string AvailabilityStatusText { get; private set; } = "Steam 런타임 미확인";
    public uint AppId { get; private set; } = DevelopmentFallbackAppId;
    public ulong LocalSteamId { get; private set; }
    public string LocalPersonaName { get; private set; } = string.Empty;

    public GodotObject? RawSteamSingleton => _steamSingleton;

    /// <summary>
    /// 환경변수 → 설정 파일(user:// 또는 res://) → project.godot(steam/initialization/app_data/app_id) → 개발 기본값(480) 순으로 Steam AppID를 해석한다.
    /// </summary>
    public static uint ResolveConfiguredAppId()
    {
        var envVal = OS.GetEnvironment(AppIdEnvVarName);
        if (!string.IsNullOrWhiteSpace(envVal) && uint.TryParse(envVal.Trim(), out var envAppId) && envAppId > 0)
        {
            return envAppId;
        }

        foreach (var cfgPath in new[] { ConfigFileUserPath, ConfigFileResPath })
        {
            if (!FileAccess.FileExists(cfgPath))
            {
                continue;
            }

            var cfg = new ConfigFile();
            if (cfg.Load(cfgPath) == Error.Ok)
            {
                var raw = cfg.GetValue("steam", "app_id", 0);
                var parsed = ParsePositiveLong(raw);
                if (parsed > 0 && parsed <= uint.MaxValue)
                {
                    return (uint)parsed;
                }
            }
        }

        const string projectSettingKey = "steam/initialization/app_data/app_id";
        if (ProjectSettings.HasSetting(projectSettingKey))
        {
            var projVal = ParsePositiveLong(ProjectSettings.GetSetting(projectSettingKey));
            if (projVal > 0 && projVal <= uint.MaxValue)
            {
                return (uint)projVal;
            }
        }

        return DevelopmentFallbackAppId;
    }

    private static long ParsePositiveLong(Variant raw) => raw.VariantType switch
    {
        Variant.Type.Int => raw.AsInt64(),
        Variant.Type.String => long.TryParse(raw.AsString().Trim(), out var v) ? v : 0L,
        _ => 0L
    };

    /// <summary>
    /// GodotSteam 싱글톤과 SteamMultiplayerPeer 가용 여부를 안전하게 점검·초기화한다.
    /// </summary>
    public bool ProbeAndInitialize(bool isAutoPlayMode)
    {
        IsAvailable = false;
        _steamSingleton = null;
        LocalSteamId = 0;
        LocalPersonaName = string.Empty;
        AppId = ResolveConfiguredAppId();

        if (isAutoPlayMode)
        {
            AvailabilityStatusText = "자동화 모드 ENet 고정";
            return false;
        }

        if (!Engine.HasSingleton(SteamSingletonName))
        {
            AvailabilityStatusText = "GodotSteam 플러그인 미설치 (Phase 8-2 안내 참고)";
            return false;
        }

        if (!ClassDB.ClassExists(SteamPeerClassName))
        {
            AvailabilityStatusText = "SteamMultiplayerPeer 미지원 (GodotSteam GDExtension 확인 필요)";
            return false;
        }

        var singleton = Engine.GetSingleton(SteamSingletonName);
        if (singleton is null)
        {
            AvailabilityStatusText = "GodotSteam 싱글톤을 불러올 수 없습니다.";
            return false;
        }

        try
        {
            // Steamworks 초기화 전 AppID 환경 변수 설정 (정식 출시 시 ResolveConfiguredAppId로 교체)
            OS.SetEnvironment("SteamAppId", AppId.ToString());
            OS.SetEnvironment("SteamGameId", AppId.ToString());

            var initOk = TryInvokeSteamInit(singleton, AppId, out var initFailReason);
            if (!initOk)
            {
                AvailabilityStatusText = string.IsNullOrWhiteSpace(initFailReason)
                    ? "Steam 클라이언트 미실행 (Steam 로그인 후 다시 시도해 주세요)"
                    : initFailReason;
                return false;
            }

            if (singleton.HasMethod("isSteamRunning"))
            {
                var running = singleton.Call("isSteamRunning").AsBool();
                if (!running)
                {
                    AvailabilityStatusText = "Steam 클라이언트 미실행 (Steam 로그인 후 다시 시도해 주세요)";
                    return false;
                }
            }

            // Valve SDR(Steam Datagram Relay) 네트워크 접근을 미리 초기화해 첫 접속 지연을 줄인다.
            if (singleton.HasMethod("initRelayNetworkAccess"))
            {
                singleton.Call("initRelayNetworkAccess");
            }

            _steamSingleton = singleton;
            LocalSteamId = singleton.HasMethod("getSteamID")
                ? (ulong)Math.Max(0L, singleton.Call("getSteamID").AsInt64())
                : 0UL;
            LocalPersonaName = singleton.HasMethod("getPersonaName")
                ? singleton.Call("getPersonaName").AsString()
                : string.Empty;

            IsAvailable = true;
            var displayName = string.IsNullOrWhiteSpace(LocalPersonaName) ? "Steam 사용자" : LocalPersonaName;
            AvailabilityStatusText = $"Steam 릴레이 사용 가능 ({displayName} · AppID {AppId})";
            return true;
        }
        catch (Exception ex)
        {
            _steamSingleton = null;
            IsAvailable = false;
            AvailabilityStatusText = $"Steam 초기화 실패: {ex.Message}";
            return false;
        }
    }

    public void RunCallbacks()
    {
        if (!IsAvailable || _steamSingleton is null)
        {
            return;
        }

        if (_steamSingleton.HasMethod("run_callbacks"))
        {
            _steamSingleton.Call("run_callbacks");
        }
    }

    public bool ConnectSignalIfPresent(StringName signalName, Callable callable)
    {
        if (_steamSingleton is null || !_steamSingleton.HasSignal(signalName))
        {
            return false;
        }

        if (_steamSingleton.IsConnected(signalName, callable))
        {
            return true;
        }

        return _steamSingleton.Connect(signalName, callable) == Error.Ok;
    }

    public void DisconnectSignalIfPresent(StringName signalName, Callable callable)
    {
        if (_steamSingleton is null || !_steamSingleton.HasSignal(signalName))
        {
            return;
        }

        if (_steamSingleton.IsConnected(signalName, callable))
        {
            _steamSingleton.Disconnect(signalName, callable);
        }
    }

    public bool CreateLobby(RoomVisibility visibility, int maxPlayers)
    {
        if (!IsAvailable || _steamSingleton is null || !_steamSingleton.HasMethod("createLobby"))
        {
            return false;
        }

        var steamLobbyType = visibility == RoomVisibility.FriendsOnly
            ? SteamLobbyTypeFriendsOnly
            : SteamLobbyTypePublic;
        var clampedMax = Math.Clamp(maxPlayers, RolePresetTable.MinPlayers, RolePresetTable.MaxPlayers);
        _steamSingleton.Call("createLobby", steamLobbyType, clampedMax);
        return true;
    }

    public bool SetLobbyData(ulong lobbyId, string key, string value)
    {
        if (!IsAvailable || _steamSingleton is null || lobbyId == 0 || !_steamSingleton.HasMethod("setLobbyData"))
        {
            return false;
        }

        return _steamSingleton.Call("setLobbyData", (long)lobbyId, key, value).AsBool();
    }

    public bool SetLobbyJoinable(ulong lobbyId, bool joinable)
    {
        if (!IsAvailable || _steamSingleton is null || lobbyId == 0 || !_steamSingleton.HasMethod("setLobbyJoinable"))
        {
            return false;
        }

        return _steamSingleton.Call("setLobbyJoinable", (long)lobbyId, joinable).AsBool();
    }

    public static bool TryParseLaunchConnectLobbyId(out ulong lobbyId) =>
        RoomCodePolicy.TryParseConnectLobbyArgument(OS.GetCmdlineArgs(), out lobbyId);

    public string GetLobbyData(ulong lobbyId, string key)
    {
        if (!IsAvailable || _steamSingleton is null || lobbyId == 0 || !_steamSingleton.HasMethod("getLobbyData"))
        {
            return string.Empty;
        }

        return _steamSingleton.Call("getLobbyData", (long)lobbyId, key).AsString();
    }

    public int GetNumLobbyMembers(ulong lobbyId)
    {
        if (!IsAvailable || _steamSingleton is null || lobbyId == 0 || !_steamSingleton.HasMethod("getNumLobbyMembers"))
        {
            return 0;
        }

        return _steamSingleton.Call("getNumLobbyMembers", (long)lobbyId).AsInt32();
    }

    public int GetLobbyMemberLimit(ulong lobbyId)
    {
        if (!IsAvailable || _steamSingleton is null || lobbyId == 0 || !_steamSingleton.HasMethod("getLobbyMemberLimit"))
        {
            return RolePresetTable.MaxPlayers;
        }

        return _steamSingleton.Call("getLobbyMemberLimit", (long)lobbyId).AsInt32();
    }

    public ulong GetLobbyOwner(ulong lobbyId)
    {
        if (!IsAvailable || _steamSingleton is null || lobbyId == 0 || !_steamSingleton.HasMethod("getLobbyOwner"))
        {
            return 0UL;
        }

        return (ulong)Math.Max(0L, _steamSingleton.Call("getLobbyOwner", (long)lobbyId).AsInt64());
    }

    public void AddRequestLobbyListStringFilter(string key, string value)
    {
        if (!IsAvailable || _steamSingleton is null || !_steamSingleton.HasMethod("addRequestLobbyListStringFilter"))
        {
            return;
        }

        _steamSingleton.Call("addRequestLobbyListStringFilter", key, value, LobbyComparisonEqual);
    }

    public void AddRequestLobbyListWorldwideFilter()
    {
        if (!IsAvailable || _steamSingleton is null || !_steamSingleton.HasMethod("addRequestLobbyListDistanceFilter"))
        {
            return;
        }

        _steamSingleton.Call("addRequestLobbyListDistanceFilter", LobbyDistanceWorldwide);
    }

    public bool RequestLobbyList()
    {
        if (!IsAvailable || _steamSingleton is null || !_steamSingleton.HasMethod("requestLobbyList"))
        {
            return false;
        }

        _steamSingleton.Call("requestLobbyList");
        return true;
    }

    public bool JoinLobby(ulong lobbyId)
    {
        if (!IsAvailable || _steamSingleton is null || lobbyId == 0 || !_steamSingleton.HasMethod("joinLobby"))
        {
            return false;
        }

        _steamSingleton.Call("joinLobby", (long)lobbyId);
        return true;
    }

    public void LeaveLobby(ulong lobbyId)
    {
        if (!IsAvailable || _steamSingleton is null || lobbyId == 0 || !_steamSingleton.HasMethod("leaveLobby"))
        {
            return;
        }

        _steamSingleton.Call("leaveLobby", (long)lobbyId);
    }

    public bool ActivateGameOverlayInviteDialog(ulong lobbyId)
    {
        if (!IsAvailable || _steamSingleton is null || lobbyId == 0 || !_steamSingleton.HasMethod("activateGameOverlayInviteDialog"))
        {
            return false;
        }

        _steamSingleton.Call("activateGameOverlayInviteDialog", (long)lobbyId);
        return true;
    }

    public bool TryCreateSteamHostPeer(out MultiplayerPeer? peer, out string errorMessage, int virtualPort = 0)
    {
        peer = null;
        errorMessage = string.Empty;

        if (!IsAvailable || !ClassDB.ClassExists(SteamPeerClassName))
        {
            errorMessage = AvailabilityStatusText;
            return false;
        }

        try
        {
            var rawObj = ClassDB.Instantiate(SteamPeerClassName).AsGodotObject();
            if (rawObj is not MultiplayerPeer mpPeer)
            {
                errorMessage = "SteamMultiplayerPeer 인스턴스 생성에 실패했습니다.";
                return false;
            }

            if (!rawObj.HasMethod("create_host"))
            {
                errorMessage = "SteamMultiplayerPeer.create_host 메서드를 찾을 수 없습니다.";
                return false;
            }

            if (rawObj.HasMethod("set_no_delay"))
            {
                rawObj.Call("set_no_delay", true);
            }

            var errVariant = rawObj.Call("create_host", virtualPort);
            var err = errVariant.VariantType == Variant.Type.Int ? (Error)errVariant.AsInt32() : Error.Ok;
            if (err != Error.Ok)
            {
                errorMessage = $"SteamMultiplayerPeer 호스트 생성 실패: {err}";
                return false;
            }

            peer = mpPeer;
            return true;
        }
        catch (Exception ex)
        {
            errorMessage = $"SteamMultiplayerPeer 호스트 초기화 예외: {ex.Message}";
            return false;
        }
    }

    public bool TryCreateSteamClientPeer(ulong hostSteamId, out MultiplayerPeer? peer, out string errorMessage, int virtualPort = 0)
    {
        peer = null;
        errorMessage = string.Empty;

        if (!IsAvailable || !ClassDB.ClassExists(SteamPeerClassName))
        {
            errorMessage = AvailabilityStatusText;
            return false;
        }

        if (hostSteamId == 0)
        {
            errorMessage = "방장의 Steam ID를 확인할 수 없습니다.";
            return false;
        }

        try
        {
            var rawObj = ClassDB.Instantiate(SteamPeerClassName).AsGodotObject();
            if (rawObj is not MultiplayerPeer mpPeer)
            {
                errorMessage = "SteamMultiplayerPeer 인스턴스 생성에 실패했습니다.";
                return false;
            }

            if (!rawObj.HasMethod("create_client"))
            {
                errorMessage = "SteamMultiplayerPeer.create_client 메서드를 찾을 수 없습니다.";
                return false;
            }

            if (rawObj.HasMethod("set_no_delay"))
            {
                rawObj.Call("set_no_delay", true);
            }

            var errVariant = rawObj.Call("create_client", (long)hostSteamId, virtualPort);
            var err = errVariant.VariantType == Variant.Type.Int ? (Error)errVariant.AsInt32() : Error.Ok;
            if (err != Error.Ok)
            {
                errorMessage = $"SteamMultiplayerPeer 클라이언트 접속 실패: {err}";
                return false;
            }

            peer = mpPeer;
            return true;
        }
        catch (Exception ex)
        {
            errorMessage = $"SteamMultiplayerPeer 클라이언트 초기화 예외: {ex.Message}";
            return false;
        }
    }

    private static bool TryInvokeSteamInit(GodotObject singleton, uint appId, out string failReason)
    {
        failReason = string.Empty;

        // GodotSteam v4.24 실측 시그니처: steamInitEx(app_id: int, embed_callbacks: bool) -> Dictionary { "status": 0(OK), "verbal": "..." }
        if (singleton.HasMethod("steamInitEx"))
        {
            var res = singleton.Call("steamInitEx", (long)appId, false);
            if (res.VariantType == Variant.Type.Dictionary)
            {
                var dict = res.AsGodotDictionary();
                var status = dict.ContainsKey("status") ? dict["status"].AsInt32() : -1;
                if (status == 0)
                {
                    return true;
                }

                var verbal = dict.ContainsKey("verbal") ? dict["verbal"].AsString() : string.Empty;
                failReason = string.IsNullOrWhiteSpace(verbal)
                    ? $"Steam 클라이언트 미실행 (status={status})"
                    : $"Steam 클라이언트 미실행 ({verbal})";
                return false;
            }
        }

        // 구버전/폴백 호환: steamInit(app_id: int, embed_callbacks: bool) -> bool
        if (singleton.HasMethod("steamInit"))
        {
            var res = singleton.Call("steamInit", (long)appId, false);
            if (res.VariantType == Variant.Type.Bool)
            {
                return res.AsBool();
            }

            if (res.VariantType == Variant.Type.Dictionary)
            {
                var dict = res.AsGodotDictionary();
                var status = dict.ContainsKey("status") ? dict["status"].AsInt32() : -1;
                return status == 0;
            }
        }

        failReason = "GodotSteam 초기화 메서드(steamInitEx / steamInit)를 찾을 수 없습니다.";
        return false;
    }
}
