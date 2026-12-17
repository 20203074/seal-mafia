using System;
using System.Collections.Generic;
using System.Linq;
using Game.Domain;
using Game.Network;
using Game.Theme;
using Godot;

namespace Game.UI;

/// <summary>
/// 우측 반투명 오버레이 드로어형 사건·채팅 피드 수동 뷰(Passive View).
/// - 기본 접힘(Visible = false) 상태로 시작해 원형 테이블이 항상 정중앙을 차지하도록 한다.
/// - 접혀 있는 동안 신규 이벤트/채팅이 도착하면 UnreadCount를 증가시켜 토글 배지에 알린다.
/// - 로비 복귀(OnMatchReset) 또는 새 판 시작(Lobby -> RoleAssign) 시 이전 판 로그를 완전히 초기화한다.
/// </summary>
[GlobalClass]
public partial class NightLogView : PanelContainer
{
    public event Action? OnCollapseRequested;
    public event Action<int>? OnUnreadCountChanged;

    private SessionSecurityBridge? _securityBridge;
    private ThemeManager? _themeManager;

    private Label _headerLabel = null!;
    private RichTextLabel _logRichText = null!;
    private HBoxContainer _lobbyChatRow = null!;
    private LineEdit _lobbyChatInput = null!;
    private Button _lobbyChatSendButton = null!;

    private GamePhase _lastPhase = GamePhase.Lobby;
    private int _unreadCount;
    private bool _isUiBuilt;

    public int UnreadCount => _unreadCount;

    public string GetLogPlainText() => _isUiBuilt ? _logRichText.GetParsedText() : string.Empty;

    public void Initialize(SessionSecurityBridge securityBridge, ThemeManager themeManager)
    {
        EnsureUiBuilt();
        Unsubscribe();

        _securityBridge = securityBridge;
        _themeManager = themeManager;

        _securityBridge.OnSessionStarted += HandleSessionStarted;
        _securityBridge.OnSessionDisconnected += HandleSessionDisconnected;
        _securityBridge.OnPhaseChanged += HandlePhaseChanged;
        _securityBridge.OnMatchReset += HandleMatchReset;
        _securityBridge.OnLocalRoleAssigned += HandleLocalRoleAssigned;
        _securityBridge.OnPublicNightReportReceived += HandlePublicNightReport;
        _securityBridge.OnLocalPrivateNightResultReceived += HandlePrivateNightResult;
        _securityBridge.OnPublicDayVoteReportReceived += HandlePublicDayVoteReport;
        _securityBridge.OnGameResultReceived += HandleGameResult;
        _securityBridge.OnChatMessageReceived += HandleChatMessageReceived;
        _securityBridge.OnQuickPingReceived += HandleQuickPingReceived;
        _themeManager.OnThemeChanged += HandleThemeChanged;

        _lastPhase = _securityBridge.CurrentPhaseSnapshot.Phase;
        SetDrawerVisible(false);
        RefreshLobbyChatVisibility();
        ApplyThemeColors(_themeManager.CurrentTheme);
        AppendSystemLog("사건·채팅 피드가 준비되었습니다.");
    }

    public void SetDrawerVisible(bool visible)
    {
        Visible = visible;
        if (visible && _unreadCount != 0)
        {
            _unreadCount = 0;
            OnUnreadCountChanged?.Invoke(0);
        }
    }

    public void ClearForNewMatch(string? bannerNote = null)
    {
        EnsureUiBuilt();
        _logRichText.Clear();
        _unreadCount = 0;
        OnUnreadCountChanged?.Invoke(0);

        if (!string.IsNullOrWhiteSpace(bannerNote))
        {
            AppendSystemLog(bannerNote, countAsUnread: false);
        }
    }

    public override void _ExitTree()
    {
        Unsubscribe();
    }

    private void Unsubscribe()
    {
        if (_securityBridge is not null)
        {
            _securityBridge.OnSessionStarted -= HandleSessionStarted;
            _securityBridge.OnSessionDisconnected -= HandleSessionDisconnected;
            _securityBridge.OnPhaseChanged -= HandlePhaseChanged;
            _securityBridge.OnMatchReset -= HandleMatchReset;
            _securityBridge.OnLocalRoleAssigned -= HandleLocalRoleAssigned;
            _securityBridge.OnPublicNightReportReceived -= HandlePublicNightReport;
            _securityBridge.OnLocalPrivateNightResultReceived -= HandlePrivateNightResult;
            _securityBridge.OnPublicDayVoteReportReceived -= HandlePublicDayVoteReport;
            _securityBridge.OnGameResultReceived -= HandleGameResult;
            _securityBridge.OnChatMessageReceived -= HandleChatMessageReceived;
            _securityBridge.OnQuickPingReceived -= HandleQuickPingReceived;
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
        ZIndex = 36;
        CustomMinimumSize = new Vector2(300, 0);

        // 반투명 오버레이 드로어 스타일
        var drawerStyle = new StyleBoxFlat
        {
            BgColor = new Color(0.04f, 0.10f, 0.19f, 0.92f),
            BorderColor = new Color(0.45f, 0.86f, 1.0f, 0.80f),
            ShadowColor = new Color(0f, 0f, 0f, 0.65f),
            ShadowSize = 14
        };
        drawerStyle.SetBorderWidthAll(2);
        drawerStyle.SetCornerRadiusAll(12);
        drawerStyle.SetContentMarginAll(10f);
        AddThemeStyleboxOverride("panel", drawerStyle);

        var rootVBox = new VBoxContainer { Name = "FeedVBox" };
        rootVBox.AddThemeConstantOverride("separation", 6);
        AddChild(rootVBox);

        var topRow = new HBoxContainer { Name = "FeedHeaderRow" };
        topRow.AddThemeConstantOverride("separation", 6);
        rootVBox.AddChild(topRow);

        _headerLabel = new Label
        {
            Name = "FeedHeaderLabel",
            Text = "사건 · 채팅 피드",
            SizeFlagsHorizontal = SizeFlags.ExpandFill
        };
        _headerLabel.AddThemeFontSizeOverride("font_size", 16);
        topRow.AddChild(_headerLabel);

        var collapseButton = new Button
        {
            Name = "CollapseFeedButton",
            Text = "닫기 ✕"
        };
        collapseButton.AddThemeFontSizeOverride("font_size", 13);
        collapseButton.Pressed += () => OnCollapseRequested?.Invoke();
        topRow.AddChild(collapseButton);

        rootVBox.AddChild(new HSeparator());

        _logRichText = new RichTextLabel
        {
            Name = "FeedRichText",
            BbcodeEnabled = true,
            ScrollFollowing = true,
            SelectionEnabled = true,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill
        };
        rootVBox.AddChild(_logRichText);

        _lobbyChatRow = new HBoxContainer { Name = "LobbyChatRow" };
        _lobbyChatRow.AddThemeConstantOverride("separation", 6);
        rootVBox.AddChild(_lobbyChatRow);

        _lobbyChatInput = new LineEdit
        {
            Name = "LobbyChatInput",
            PlaceholderText = "로비 채팅...",
            SizeFlagsHorizontal = SizeFlags.ExpandFill
        };
        _lobbyChatInput.TextSubmitted += _ => SubmitLobbyChat();
        _lobbyChatRow.AddChild(_lobbyChatInput);

        _lobbyChatSendButton = new Button
        {
            Name = "LobbyChatSendButton",
            Text = "전송"
        };
        _lobbyChatSendButton.Pressed += SubmitLobbyChat;
        _lobbyChatRow.AddChild(_lobbyChatSendButton);
    }

    private void HandleMatchReset()
    {
        ClearForNewMatch("로비로 복귀해 이전 경기 기록이 초기화되었습니다.");
    }

    private void HandleSessionStarted(long peerId, bool isHost)
    {
        var roleTag = isHost ? "HOST" : "CLIENT";
        AppendLine($"[color=#7dd3fc][세션][/color] {roleTag} 연결 (Peer {peerId})", countAsUnread: false);
        RefreshLobbyChatVisibility();
    }

    private void HandleSessionDisconnected()
    {
        ClearForNewMatch("연결이 종료되었습니다.");
        RefreshLobbyChatVisibility();
    }

    private void HandlePhaseChanged(PhaseSnapshot snapshot)
    {
        var enteringNewMatch = snapshot.Phase == GamePhase.RoleAssign &&
                               snapshot.RoundNumber == 1 &&
                               _lastPhase == GamePhase.Lobby;

        if (enteringNewMatch)
        {
            ClearForNewMatch("새 경기가 시작되었습니다.");
            SetDrawerVisible(false);
        }
        else if (snapshot.Phase == GamePhase.Lobby && _lastPhase != GamePhase.Lobby)
        {
            ClearForNewMatch("로비로 복귀했습니다.");
            SetDrawerVisible(false);
        }

        _lastPhase = snapshot.Phase;

        var phaseText = snapshot.Phase switch
        {
            GamePhase.Lobby => "로비",
            GamePhase.RoleAssign => $"R{snapshot.RoundNumber} 역할 배정",
            GamePhase.Night => $"R{snapshot.RoundNumber} 밤 시작",
            GamePhase.DayDiscussion => $"R{snapshot.RoundNumber} 낮 토론",
            GamePhase.DayVote => $"R{snapshot.RoundNumber} 낮 투표",
            GamePhase.Result => "최종 결과",
            _ => snapshot.Phase.ToString()
        };

        AppendLine($"[color=#93c5fd][b]── {phaseText} ──[/b][/color]", countAsUnread: false);
        RefreshLobbyChatVisibility();
    }

    private void HandleLocalRoleAssigned(ClientRoleAssignment assignment)
    {
        var displayName = ResolveRoleName(assignment.DisplayRole);
        AppendLine($"[color=#67e8f9][내 직업][/color] [b]{displayName}[/b]");
    }

    private void HandlePublicNightReport(PublicNightReport report)
    {
        if (report.DeadPlayerIds.Count == 0)
        {
            AppendLine("[color=#86efac][밤 결과][/color] 탈락자 없음");
            return;
        }

        var deadNames = string.Join(", ", report.DeadPlayerIds.Select(ResolvePlayerName));
        AppendLine($"[color=#fca5a5][밤 결과][/color] 탈락: [b]{deadNames}[/b]");
    }

    private void HandlePrivateNightResult(PrivateNightResult result)
    {
        if (result.Outcome == NightActionOutcome.Blocked)
        {
            AppendLine("[color=#fcd34d][개별][/color] 행동이 방해받았습니다.");
            return;
        }

        var targetName = result.TargetPlayerId.HasValue
            ? ResolvePlayerName(result.TargetPlayerId.Value)
            : "알 수 없음";

        switch (result.DisplayRole)
        {
            case RoleId.Police:
                var factionLabel = result.InvestigatedFaction == Faction.Predator
                    ? "[color=#fca5a5]포식자 진영[/color]"
                    : "[color=#7dd3fc]시민 진영[/color]";
                AppendLine($"[color=#67e8f9][조사][/color] {targetName} → [b]{factionLabel}[/b]");
                break;

            case RoleId.Investigator:
                if (result.TrackedVisitedPlayerId.HasValue)
                {
                    AppendLine($"[color=#67e8f9][추적][/color] {targetName} → [b]{ResolvePlayerName(result.TrackedVisitedPlayerId.Value)}[/b] 방문");
                }
                else
                {
                    AppendLine($"[color=#67e8f9][추적][/color] {targetName} 방문 없음");
                }

                break;

            case RoleId.Doctor:
                AppendLine(result.SavedFromAttack
                    ? $"[color=#86efac][방어][/color] {targetName} 습격 방어 성공!"
                    : $"[color=#86efac][방어][/color] {targetName} 보호 완료.");
                break;

            case RoleId.Mafia:
                var mafiaText = result.Outcome switch
                {
                    NightActionOutcome.Succeeded => $"{targetName} 습격 성공",
                    NightActionOutcome.Prevented => $"{targetName} 보호로 저지됨",
                    NightActionOutcome.NotSelected => "다른 범고래 대상 확정",
                    _ => "미처리"
                };
                AppendLine($"[color=#fca5a5][습격][/color] {mafiaText}");
                break;

            case RoleId.Blocker:
                AppendLine($"[color=#d8b4fe][방해][/color] {targetName} 행동 무효화");
                break;
        }
    }

    private void HandlePublicDayVoteReport(PublicDayVoteReport report)
    {
        var tallyParts = new List<string>();
        foreach (var (targetId, count) in report.VoteCounts.OrderByDescending(kvp => kvp.Value).ThenBy(kvp => kvp.Key))
        {
            tallyParts.Add($"{ResolvePlayerName(targetId)}({count})");
        }

        if (report.SkipVoteCount > 0)
        {
            tallyParts.Add($"기권({report.SkipVoteCount})");
        }

        AppendLine($"[color=#fde047][집계][/color] {(tallyParts.Count > 0 ? string.Join(", ", tallyParts) : "무투표")}");

        if (report.EliminatedPlayerId.HasValue)
        {
            AppendLine($"[color=#fca5a5][처형][/color] [b]{ResolvePlayerName(report.EliminatedPlayerId.Value)}[/b] 탈락");
        }
        else if (report.IsTie)
        {
            AppendLine("[color=#fef08a][부결][/color] 동률로 처형 없음");
        }
        else if (report.IsSkipped)
        {
            AppendLine("[color=#fef08a][부결][/color] 기권 우세");
        }
    }

    private void HandleGameResult(GameResultReport report)
    {
        var winnerTitle = report.Outcome switch
        {
            GameOutcome.CitizenWin => "[color=#7dd3fc]시민 진영 승리![/color]",
            GameOutcome.PredatorWin => "[color=#fca5a5]포식자 진영 승리![/color]",
            _ => "[color=#fef08a]무승부[/color]"
        };

        AppendLine($"[b]★ {winnerTitle} ★[/b]");
        foreach (var revealed in report.RevealedRoles)
        {
            var playerName = ResolvePlayerName(revealed.PlayerId);
            var trueRoleName = ResolveRoleName(revealed.TrueRole);
            var disguiseNote = revealed.TrueRole == RoleId.Insane
                ? $" (위장:{ResolveRoleName(revealed.DisplayRole)})"
                : string.Empty;
            var lifeStatus = revealed.IsAlive ? "생존" : "탈락";
            AppendLine($"• {playerName}: [b]{trueRoleName}[/b]{disguiseNote} [{lifeStatus}]");
        }
    }

    private void HandleChatMessageReceived(ChatMessagePacket packet)
    {
        var safeSender = EscapeBbcode(packet.SenderDisplayName);
        var safeMessage = EscapeBbcode(packet.Message);

        var prefix = packet.Channel switch
        {
            ChatChannel.Spectator => "[color=#c4b5fd][관전][/color]",
            ChatChannel.PredatorNight => "[color=#f87171][밀담][/color]",
            _ => "[color=#e2e8f0][채팅][/color]"
        };

        AppendLine($"{prefix} [b]{safeSender}[/b]: {safeMessage}");
    }

    private void HandleQuickPingReceived(QuickPingPacket packet)
    {
        var safeSender = EscapeBbcode(packet.SenderDisplayName);
        var label = packet.PingType.GetDefaultLabel();

        if (packet.IsFromSpectator)
        {
            AppendLine($"[color=#c4b5fd][관전][/color] [b]{safeSender}[/b]: {label}");
        }
        else if (packet.TargetPlayerId.HasValue)
        {
            AppendLine($"[color=#fcd34d][핑][/color] [b]{safeSender}[/b]→[b]{EscapeBbcode(ResolvePlayerName(packet.TargetPlayerId.Value))}[/b]: {label}");
        }
        else
        {
            AppendLine($"[color=#fcd34d][핑][/color] [b]{safeSender}[/b]: {label}");
        }
    }

    private void HandleThemeChanged(ThemeData theme)
    {
        ApplyThemeColors(theme);
        AppendLine($"[color=#5eead4][테마][/color] {theme.ThemeName}", countAsUnread: false);
    }

    private void RefreshLobbyChatVisibility()
    {
        var isLobby = _securityBridge is null || _securityBridge.CurrentPhaseSnapshot.Phase == GamePhase.Lobby;
        var connected = _securityBridge is not null && _securityBridge.HasActiveMultiplayerPeer;
        _lobbyChatRow.Visible = isLobby;
        _lobbyChatInput.Editable = connected;
        _lobbyChatSendButton.Disabled = !connected;
    }

    private void SubmitLobbyChat()
    {
        if (_securityBridge is null || string.IsNullOrWhiteSpace(_lobbyChatInput.Text))
        {
            return;
        }

        _securityBridge.RequestSendChatMessage(_lobbyChatInput.Text);
        _lobbyChatInput.Clear();
    }

    private void ApplyThemeColors(ThemeData? theme)
    {
        if (theme is null)
        {
            return;
        }

        _headerLabel.AddThemeColorOverride("font_color", theme.AccentColor);
    }

    private void AppendSystemLog(string message, bool countAsUnread = false) =>
        AppendLine($"[color=#94a3b8][시스템][/color] {message}", countAsUnread);

    private void AppendLine(string bbcodeLine, bool countAsUnread = true)
    {
        _logRichText.AppendText(bbcodeLine + "\n");
        if (countAsUnread && !Visible)
        {
            _unreadCount++;
            OnUnreadCountChanged?.Invoke(_unreadCount);
        }
    }

    private static string EscapeBbcode(string text) => text.Replace("[", "[lb]");

    private string ResolvePlayerName(long peerId)
    {
        if (_securityBridge is not null &&
            _securityBridge.PublicPlayers.TryGetValue(peerId, out var info))
        {
            return info.DisplayName;
        }

        return $"Player {peerId}";
    }

    private string ResolveRoleName(RoleId roleId)
    {
        var config = _themeManager?.GetRoleConfig(roleId);
        return config is not null && !string.IsNullOrWhiteSpace(config.DisplayName)
            ? config.DisplayName
            : roleId.ToString();
    }
}
