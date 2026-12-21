namespace Game.Domain;

/// <summary>
/// 인게임 음성 채팅 채널 구분.
/// </summary>
public enum VoiceChannelKind
{
    /// <summary>송수신 차단 (밤 시민 침묵, 비권한 채널, Hot-Mic 보호 중).</summary>
    Muted,

    /// <summary>로비·역할 배정·낮 토론·낮 투표(생존자)·결과 전체 공개 음성 채널.</summary>
    Public,

    /// <summary>밤 페이즈 생존 포식자(범고래·레오파드 물범) 전용 비공개 밀담 음성 채널.</summary>
    PredatorNightWhisper,

    /// <summary>경기 진행 중 탈락자(관전자)끼리만 송수신하는 격리 음성 채널.</summary>
    SpectatorOnly
}

/// <summary>
/// 로비에서 Host가 설정하고 전체 클라이언트에 동기화하는 방 음성 규칙 설정.
/// </summary>
public sealed record VoiceRoomSettings(bool AllowNightPredatorVoice = true)
{
    public static VoiceRoomSettings Default { get; } = new(AllowNightPredatorVoice: true);
}

/// <summary>
/// 단일 발신자-수신자 쌍에 대한 음성 전달 판정 결과.
/// </summary>
public sealed record VoiceDeliveryDecision(bool CanDeliver, VoiceChannelKind Channel);

/// <summary>
/// Host 릴레이가 하나의 음성 프레임을 누구에게 어느 채널로 전달할지 계산한 결과.
/// </summary>
public sealed record VoiceRelayPlan(
    bool CanSend,
    VoiceChannelKind Channel,
    IReadOnlyList<long> RecipientPlayerIds,
    string? DenialReason = null);

/// <summary>
/// Host 권위 인게임 음성 채팅 라우팅 및 보안 격리 정책(순수 도메인, Godot 참조 없음).
/// - Lobby / RoleAssign / Result: 전원 Public 송수신.
/// - DayDiscussion / DayVote:
///   - 생존자 -> 생존자·탈락자 모두 Public 수신.
///   - 탈락자 -> 탈락자끼리만 SpectatorOnly 송수신 (생존자는 수신 차단).
/// - Night:
///   - 생존 시민군(점박이 물범 Insane 포함) -> 송수신 완전 차단(Muted).
///   - 생존 포식자(Mafia, Blocker) -> allowNightPredatorVoice가 true면 생존 포식자끼리만 PredatorNightWhisper, false면 Muted.
///   - 탈락자(관전자) -> 탈락자끼리만 SpectatorOnly (야간 포식자 밀담 수신 차단).
/// - Hot-Mic(오발) 방지: Night -> DayDiscussion/DayVote 전환 직후 1.0초 자동 송신 차단.
/// </summary>
public static class VoiceRoutingPolicy
{
    public const double HotMicGraceCutoffSeconds = 1.0;

    /// <summary>
    /// 발신자-수신자 쌍 기준으로 음성 전달 허용 여부와 채널을 판정한다.
    /// </summary>
    public static VoiceDeliveryDecision EvaluatePair(
        CommunicationPhase phase,
        bool senderAlive,
        RoleId senderTrueRole,
        bool receiverAlive,
        RoleId receiverTrueRole,
        bool allowNightPredatorVoice)
    {
        if (phase is CommunicationPhase.Lobby or CommunicationPhase.RoleAssign or CommunicationPhase.Result)
        {
            return new VoiceDeliveryDecision(true, VoiceChannelKind.Public);
        }

        if (phase is CommunicationPhase.DayDiscussion or CommunicationPhase.DayVote)
        {
            if (senderAlive)
            {
                return new VoiceDeliveryDecision(true, VoiceChannelKind.Public);
            }

            return !receiverAlive
                ? new VoiceDeliveryDecision(true, VoiceChannelKind.SpectatorOnly)
                : new VoiceDeliveryDecision(false, VoiceChannelKind.Muted);
        }

        // Night 페이즈
        if (!senderAlive)
        {
            return !receiverAlive
                ? new VoiceDeliveryDecision(true, VoiceChannelKind.SpectatorOnly)
                : new VoiceDeliveryDecision(false, VoiceChannelKind.Muted);
        }

        // 밤 생존자: 시민 진영(점박이 물범 Insane 포함)은 완전 침묵
        if (senderTrueRole.GetFaction() != Faction.Predator)
        {
            return new VoiceDeliveryDecision(false, VoiceChannelKind.Muted);
        }

        // 밤 생존 포식자: 옵션이 ON일 때만 생존 포식자끼리 밀담 허용
        if (allowNightPredatorVoice && receiverAlive && receiverTrueRole.GetFaction() == Faction.Predator)
        {
            return new VoiceDeliveryDecision(true, VoiceChannelKind.PredatorNightWhisper);
        }

        return new VoiceDeliveryDecision(false, VoiceChannelKind.Muted);
    }

    /// <summary>
    /// 발신자가 현재 페이즈에서 사용 가능한 송신 채널을 판정한다.
    /// (클라이언트 UI 배지는 DisplayRole을 넘겨도 Insane 포함 모든 역할의 진영이 TrueRole과 동일하므로 보안 누출이 없다.)
    /// </summary>
    public static VoiceChannelKind GetOutgoingChannel(
        CommunicationPhase phase,
        bool senderAlive,
        RoleId senderRoleForFaction,
        bool allowNightPredatorVoice)
    {
        if (phase is CommunicationPhase.Lobby or CommunicationPhase.RoleAssign or CommunicationPhase.Result)
        {
            return VoiceChannelKind.Public;
        }

        if (!senderAlive)
        {
            return VoiceChannelKind.SpectatorOnly;
        }

        if (phase is CommunicationPhase.DayDiscussion or CommunicationPhase.DayVote)
        {
            return VoiceChannelKind.Public;
        }

        // Night 생존자
        return senderRoleForFaction.GetFaction() == Faction.Predator && allowNightPredatorVoice
            ? VoiceChannelKind.PredatorNightWhisper
            : VoiceChannelKind.Muted;
    }

    /// <summary>
    /// Night -> DayDiscussion/DayVote 전환 시 오발(Hot-Mic) 방지 1초 차단을 개시해야 하는지 판정한다.
    /// </summary>
    public static bool ShouldTriggerHotMicCutoff(CommunicationPhase previousPhase, CommunicationPhase nextPhase) =>
        previousPhase == CommunicationPhase.Night &&
        nextPhase is CommunicationPhase.DayDiscussion or CommunicationPhase.DayVote;

    /// <summary>
    /// 밤->낮 전환 후 경과 시간 기준으로 Hot-Mic 1.0초 송신 차단 구간인지 판정한다.
    /// </summary>
    public static bool IsInHotMicCutoffWindow(double secondsSinceNightToDayTransition) =>
        !double.IsNaN(secondsSinceNightToDayTransition) &&
        secondsSinceNightToDayTransition >= 0.0 &&
        secondsSinceNightToDayTransition < HotMicGraceCutoffSeconds;

    /// <summary>
    /// Host 메모리 기준(TrueRole, 생존 여부, 방 설정, Hot-Mic 차단)으로 음성 프레임 릴레이 대상 목록을 확정한다.
    /// </summary>
    public static VoiceRelayPlan ResolveRelay(
        CommunicationPhase phase,
        long senderPlayerId,
        IReadOnlyCollection<long> connectedPlayerIds,
        IReadOnlyDictionary<long, PlayerRoleState> hostRoleStates,
        bool allowNightPredatorVoice,
        double secondsSinceNightToDayTransition = 10.0)
    {
        ArgumentNullException.ThrowIfNull(connectedPlayerIds);
        ArgumentNullException.ThrowIfNull(hostRoleStates);

        var sortedConnected = connectedPlayerIds.Distinct().OrderBy(id => id).ToArray();
        if (!sortedConnected.Contains(senderPlayerId))
        {
            return Deny("세션에 접속하지 않은 발신자입니다.");
        }

        if (phase is CommunicationPhase.DayDiscussion or CommunicationPhase.DayVote &&
            IsInHotMicCutoffWindow(secondsSinceNightToDayTransition))
        {
            return Deny("밤→낮 전환 직후 1초 오발 방지 보호 중입니다.");
        }

        if (phase is CommunicationPhase.Lobby or CommunicationPhase.RoleAssign or CommunicationPhase.Result)
        {
            var recipients = sortedConnected.Where(id => id != senderPlayerId).ToArray();
            return new VoiceRelayPlan(
                CanSend: true,
                Channel: VoiceChannelKind.Public,
                RecipientPlayerIds: recipients);
        }

        if (!hostRoleStates.TryGetValue(senderPlayerId, out var senderState))
        {
            return Deny("현재 경기에 참여 중인 플레이어가 아닙니다.");
        }

        var outgoingChannel = GetOutgoingChannel(phase, senderState.IsAlive, senderState.TrueRole, allowNightPredatorVoice);
        if (outgoingChannel == VoiceChannelKind.Muted)
        {
            return Deny("현재 페이즈/역할에서는 음성 송신이 제한됩니다.");
        }

        var allowedRecipients = new List<long>();
        foreach (var peerId in sortedConnected)
        {
            if (peerId == senderPlayerId)
            {
                continue;
            }

            if (!hostRoleStates.TryGetValue(peerId, out var receiverState))
            {
                continue;
            }

            var decision = EvaluatePair(
                phase,
                senderState.IsAlive,
                senderState.TrueRole,
                receiverState.IsAlive,
                receiverState.TrueRole,
                allowNightPredatorVoice);

            if (decision.CanDeliver && decision.Channel == outgoingChannel)
            {
                allowedRecipients.Add(peerId);
            }
        }

        return new VoiceRelayPlan(
            CanSend: true,
            Channel: outgoingChannel,
            RecipientPlayerIds: allowedRecipients);
    }

    private static VoiceRelayPlan Deny(string reason) =>
        new(false, VoiceChannelKind.Muted, Array.Empty<long>(), reason);
}
