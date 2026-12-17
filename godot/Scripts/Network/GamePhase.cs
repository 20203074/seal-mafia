using System.Collections.Generic;
using Game.Domain;

namespace Game.Network;

/// <summary>
/// Host(Peer ID 1) 권한 상태 머신 게임 페이즈.
/// Lobby → RoleAssign → Night → DayDiscussion → DayVote → Result
/// </summary>
public enum GamePhase
{
    Lobby,
    RoleAssign,
    Night,
    DayDiscussion,
    DayVote,
    Result
}

public static class GamePhaseExtensions
{
    public static CommunicationPhase ToCommunicationPhase(this GamePhase phase) => phase switch
    {
        GamePhase.Lobby => CommunicationPhase.Lobby,
        GamePhase.RoleAssign => CommunicationPhase.RoleAssign,
        GamePhase.Night => CommunicationPhase.Night,
        GamePhase.DayDiscussion => CommunicationPhase.DayDiscussion,
        GamePhase.DayVote => CommunicationPhase.DayVote,
        GamePhase.Result => CommunicationPhase.Result,
        _ => CommunicationPhase.Lobby
    };
}

/// <summary>
/// 모든 클라이언트에 공개 가능한 플레이어 요약 정보 (역할 정보 미포함, 스킨 ID 포함).
/// </summary>
public sealed record LobbyPlayerInfo(long PeerId, string DisplayName, bool IsAlive, int SkinId = 0);

/// <summary>
/// 모든 클라이언트에 브로드캐스트되는 현재 페이즈 및 라운드 타이머 스냅샷.
/// </summary>
public sealed record PhaseSnapshot(GamePhase Phase, int RoundNumber, float RemainingSeconds);

/// <summary>
/// 모든 클라이언트에 브로드캐스트되는 낮 투표 공개 결과.
/// </summary>
public sealed record PublicDayVoteReport(
    long? EliminatedPlayerId,
    bool IsTie,
    bool IsSkipped,
    IReadOnlyList<long> TiedPlayerIds,
    IReadOnlyDictionary<long, int> VoteCounts,
    int SkipVoteCount);

/// <summary>
/// 게임 종료(Result) 시점에만 전체 공개되는 플레이어별 실제 직업(TrueRole) 정보.
/// 게임 진행 중(Lobby~DayVote)에는 절대 전송되지 않는다.
/// </summary>
public sealed record RevealedPlayerRole(
    long PlayerId,
    RoleId TrueRole,
    RoleId DisplayRole,
    bool IsAlive);

/// <summary>
/// 게임 종료 시 모든 클라이언트에 브로드캐스트되는 최종 승패 및 실제 직업 공개 리포트.
/// </summary>
public sealed record GameResultReport(
    GameOutcome Outcome,
    Faction? WinningFaction,
    int AliveCitizenCount,
    int AlivePredatorCount,
    IReadOnlyList<RevealedPlayerRole> RevealedRoles);

/// <summary>
/// 네트워크를 통해 수신된 인게임 텍스트 채팅 메시지 페이로드.
/// </summary>
public sealed record ChatMessagePacket(
    ChatChannel Channel,
    long SenderPeerId,
    string SenderDisplayName,
    string Message);

/// <summary>
/// 네트워크를 통해 수신된 퀵 핑 / 리액션 이모티콘 페이로드.
/// </summary>
public sealed record QuickPingPacket(
    long SenderPeerId,
    string SenderDisplayName,
    QuickPingType PingType,
    long? TargetPlayerId,
    bool IsFromSpectator);

/// <summary>
/// Host(Peer ID 1)의 VoiceRoutingPolicy 보안 검증을 통과해 1:1 RpcId로 전달된 압축 음성 프레임.
/// </summary>
public sealed record VoiceFramePacket(
    long SenderPeerId,
    VoiceChannelKind Channel,
    uint SequenceNumber,
    byte[] AdpcmPayload);
