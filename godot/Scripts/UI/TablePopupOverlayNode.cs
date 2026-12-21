using System;
using System.Collections.Generic;
using System.Linq;
using Game.Domain;
using Godot;

namespace Game.UI;

/// <summary>
/// 원형 테이블 좌석 레이어(_seatsLayer) 위에서 모든 말풍선과 퀵 핑 팝업을 전담 관리하는 상위 오버레이 노드.
/// - 모든 좌석 바운딩 박스(아바타·명찰·Result 카드 포함)뿐 아니라 현재 화면에 떠 있는 다른 활성 말풍선·핑들과의
///   상호 충돌까지 함께 회피해 겹침 0건으로 테이블 안쪽 빈 슬롯에 자동 배치한다.
/// - 활성 팝업 유무(OnActivePopupsChanged)를 전파해 중앙 테이블 페이즈 안내 텍스트를 자동 페이드 양보시킨다.
/// - 페이즈 전환 시 ClearTransientPopups() 호출로 직전 페이즈 팝업을 즉시 일괄 정리한다.
/// </summary>
[GlobalClass]
public partial class TablePopupOverlayNode : Control
{
    public readonly record struct LayoutSnapshot(
        Vector2 TableCenter,
        float TableRx,
        float TableRy,
        Rect2 StageBounds,
        IReadOnlyDictionary<long, Vector2> SeatCenters,
        IReadOnlyDictionary<long, Rect2> SeatBounds);

    private sealed class PeerPopupSlot
    {
        public PanelContainer SpeechPanel = null!;
        public StyleBoxFlat SpeechStyle = null!;
        public Label SpeechLabel = null!;
        public Tween? SpeechTween;

        public PanelContainer PingPanel = null!;
        public StyleBoxFlat PingStyle = null!;
        public Label PingLabel = null!;
        public Tween? PingTween;

        public long ActivationOrder;
    }

    public event Action<bool>? OnActivePopupsChanged;

    private readonly Dictionary<long, PeerPopupSlot> _slots = new();
    private Func<LayoutSnapshot>? _layoutProvider;
    private Color _accentColor = new(0.42f, 0.88f, 1.0f, 1.0f);
    private long _activationCounter;
    private bool _hasAnyActivePopups;

    public override void _Ready()
    {
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        MouseFilter = MouseFilterEnum.Ignore;
        ZIndex = 30;
    }

    public override void _ExitTree()
    {
        ClearTransientPopups();
    }

    public void BindLayoutProvider(Func<LayoutSnapshot> provider)
    {
        _layoutProvider = provider;
    }

    public void SetAccentColor(Color accentColor)
    {
        _accentColor = accentColor;
    }

    public void ClearTransientPopups()
    {
        foreach (var slot in _slots.Values)
        {
            slot.SpeechTween?.Kill();
            slot.SpeechTween = null;
            slot.SpeechPanel.Visible = false;
            slot.SpeechPanel.Modulate = Colors.White;

            slot.PingTween?.Kill();
            slot.PingTween = null;
            slot.PingPanel.Visible = false;
            slot.PingPanel.Modulate = Colors.White;
        }

        UpdateActivePopupsState();
    }

    public void RemoveUnusedPeers(HashSet<long> activePeerIds)
    {
        var stale = new List<long>();
        foreach (var peerId in _slots.Keys)
        {
            if (!activePeerIds.Contains(peerId))
            {
                stale.Add(peerId);
            }
        }

        foreach (var peerId in stale)
        {
            var slot = _slots[peerId];
            slot.SpeechTween?.Kill();
            slot.PingTween?.Kill();
            slot.SpeechPanel.QueueFree();
            slot.PingPanel.QueueFree();
            _slots.Remove(peerId);
        }

        UpdateActivePopupsState();
    }

    public void RelayoutVisiblePopups()
    {
        if (_layoutProvider is null)
        {
            return;
        }

        var layout = _layoutProvider();
        var activeEntries = _slots
            .Where(kv => kv.Value.SpeechPanel.Visible || kv.Value.PingPanel.Visible)
            .OrderBy(kv => kv.Value.ActivationOrder)
            .ToList();

        if (activeEntries.Count == 0)
        {
            return;
        }

        var placedPopupRects = new List<Rect2>(activeEntries.Count);
        foreach (var (peerId, slot) in activeEntries)
        {
            var placedRect = PositionSlotAvoidingSeatsAndPopups(peerId, slot, layout, placedPopupRects);
            if (placedRect.HasValue)
            {
                placedPopupRects.Add(placedRect.Value);
            }
        }
    }

    public void ShowSpeechBubble(long peerId, ChatChannel channel, string message)
    {
        var slot = GetOrCreateSlot(peerId);
        if (!slot.SpeechPanel.Visible && !slot.PingPanel.Visible)
        {
            slot.ActivationOrder = ++_activationCounter;
        }

        var prefix = channel switch
        {
            ChatChannel.Spectator => "[관전] ",
            ChatChannel.PredatorNight => "[밀담] ",
            _ => string.Empty
        };

        if (channel == ChatChannel.PredatorNight)
        {
            slot.SpeechStyle.BgColor = new Color(0.24f, 0.05f, 0.10f, 0.96f);
            slot.SpeechStyle.BorderColor = new Color(0.98f, 0.36f, 0.42f, 1.0f);
            slot.SpeechLabel.AddThemeColorOverride("font_color", new Color(1.0f, 0.92f, 0.94f, 1.0f));
            slot.SpeechLabel.AddThemeConstantOverride("outline_size", 2);
        }
        else if (channel == ChatChannel.Spectator)
        {
            slot.SpeechStyle.BgColor = new Color(0.16f, 0.12f, 0.30f, 0.96f);
            slot.SpeechStyle.BorderColor = new Color(0.76f, 0.62f, 1.00f, 1.0f);
            slot.SpeechLabel.AddThemeColorOverride("font_color", new Color(0.95f, 0.91f, 1.0f, 1.0f));
            slot.SpeechLabel.AddThemeConstantOverride("outline_size", 2);
        }
        else
        {
            slot.SpeechStyle.BgColor = new Color(0.99f, 0.99f, 1.0f, 0.98f);
            slot.SpeechStyle.BorderColor = _accentColor;
            slot.SpeechLabel.AddThemeColorOverride("font_color", new Color(0.08f, 0.15f, 0.25f, 1.0f));
            slot.SpeechLabel.AddThemeConstantOverride("outline_size", 0);
            slot.SpeechLabel.AddThemeConstantOverride("shadow_offset_y", 0);
        }

        var clipped = message.Length > 34 ? message[..34] + "…" : message;
        slot.SpeechLabel.Text = prefix + clipped;
        slot.SpeechPanel.ResetSize();
        slot.SpeechPanel.Visible = true;
        slot.SpeechPanel.Modulate = Colors.White;

        RelayoutVisiblePopups();
        UpdateActivePopupsState();

        slot.SpeechTween?.Kill();
        if (!IsInsideTree())
        {
            return;
        }

        slot.SpeechPanel.PivotOffset = slot.SpeechPanel.Size * 0.5f;
        slot.SpeechPanel.Scale = new Vector2(0.55f, 0.55f);

        slot.SpeechTween = CreateTween();
        slot.SpeechTween.SetEase(Tween.EaseType.Out).SetTrans(Tween.TransitionType.Back);
        slot.SpeechTween.TweenProperty(slot.SpeechPanel, "scale", Vector2.One, 0.22f);
        slot.SpeechTween.TweenInterval(4.0f);
        slot.SpeechTween.TweenProperty(slot.SpeechPanel, "modulate:a", 0.0f, 0.38f);
        slot.SpeechTween.TweenCallback(Callable.From(() =>
        {
            slot.SpeechPanel.Visible = false;
            UpdateActivePopupsState();
            RelayoutVisiblePopups();
        }));
    }

    public void ShowQuickPingPopup(long peerId, QuickPingType pingType, string? targetDisplayName, bool isFromSpectator)
    {
        var slot = GetOrCreateSlot(peerId);
        if (!slot.SpeechPanel.Visible && !slot.PingPanel.Visible)
        {
            slot.ActivationOrder = ++_activationCounter;
        }

        var icon = pingType switch
        {
            QuickPingType.Suspect => "❗",
            QuickPingType.Innocent => "✨",
            QuickPingType.Agree => "👍",
            QuickPingType.Question => "❓",
            QuickPingType.Laugh => "😄",
            QuickPingType.Clap => "👏",
            _ => "💬"
        };

        var label = pingType.GetDefaultLabel();
        slot.PingLabel.Text = !string.IsNullOrWhiteSpace(targetDisplayName)
            ? $"{icon} {label} → {targetDisplayName}"
            : isFromSpectator
                ? $"{icon} [관전] {label}"
                : $"{icon} {label}";

        if (pingType == QuickPingType.Suspect)
        {
            slot.PingStyle.BgColor = new Color(0.95f, 0.22f, 0.27f, 0.98f);
            slot.PingStyle.BorderColor = new Color(1.0f, 0.92f, 0.72f, 1.0f);
            slot.PingLabel.AddThemeColorOverride("font_color", Colors.White);
            slot.PingLabel.AddThemeConstantOverride("outline_size", 2);
        }
        else if (isFromSpectator)
        {
            slot.PingStyle.BgColor = new Color(0.44f, 0.32f, 0.78f, 0.97f);
            slot.PingStyle.BorderColor = new Color(0.90f, 0.85f, 1.0f, 1.0f);
            slot.PingLabel.AddThemeColorOverride("font_color", Colors.White);
            slot.PingLabel.AddThemeConstantOverride("outline_size", 2);
        }
        else
        {
            slot.PingStyle.BgColor = new Color(1.0f, 0.85f, 0.26f, 0.98f);
            slot.PingStyle.BorderColor = new Color(0.24f, 0.14f, 0.02f, 0.95f);
            slot.PingLabel.AddThemeColorOverride("font_color", new Color(0.10f, 0.07f, 0.03f, 1.0f));
            slot.PingLabel.AddThemeConstantOverride("outline_size", 0);
            slot.PingLabel.AddThemeConstantOverride("shadow_offset_y", 0);
        }

        slot.PingPanel.ResetSize();
        slot.PingPanel.Visible = true;
        slot.PingPanel.Modulate = Colors.White;

        RelayoutVisiblePopups();
        UpdateActivePopupsState();

        slot.PingTween?.Kill();
        if (!IsInsideTree())
        {
            return;
        }

        slot.PingPanel.PivotOffset = slot.PingPanel.Size * 0.5f;
        slot.PingPanel.Scale = new Vector2(0.40f, 0.40f);

        slot.PingTween = CreateTween();
        slot.PingTween.SetEase(Tween.EaseType.Out).SetTrans(Tween.TransitionType.Back);
        slot.PingTween.TweenProperty(slot.PingPanel, "scale", Vector2.One, 0.24f);
        slot.PingTween.TweenInterval(3.2f);
        slot.PingTween.TweenProperty(slot.PingPanel, "modulate:a", 0.0f, 0.36f);
        slot.PingTween.TweenCallback(Callable.From(() =>
        {
            slot.PingPanel.Visible = false;
            UpdateActivePopupsState();
            RelayoutVisiblePopups();
        }));
    }

    private void UpdateActivePopupsState()
    {
        var anyVisible = false;
        foreach (var slot in _slots.Values)
        {
            if (slot.SpeechPanel.Visible || slot.PingPanel.Visible)
            {
                anyVisible = true;
                break;
            }
        }

        if (anyVisible != _hasAnyActivePopups)
        {
            _hasAnyActivePopups = anyVisible;
            OnActivePopupsChanged?.Invoke(anyVisible);
        }
    }

    private PeerPopupSlot GetOrCreateSlot(long peerId)
    {
        if (_slots.TryGetValue(peerId, out var existing))
        {
            return existing;
        }

        var speechStyle = new StyleBoxFlat
        {
            BgColor = new Color(0.99f, 0.99f, 1.0f, 0.98f),
            BorderColor = _accentColor,
            ShadowColor = new Color(0f, 0f, 0f, 0.38f),
            ShadowSize = 6,
            ShadowOffset = new Vector2(0f, 2f)
        };
        speechStyle.SetBorderWidthAll(2);
        speechStyle.SetCornerRadiusAll(12);
        speechStyle.SetContentMarginAll(6f);

        var speechPanel = new PanelContainer
        {
            Name = $"SpeechOverlay_{peerId}",
            CustomMinimumSize = new Vector2(182, 36),
            Visible = false,
            ZIndex = 1,
            MouseFilter = MouseFilterEnum.Ignore
        };
        speechPanel.AddThemeStyleboxOverride("panel", speechStyle);
        AddChild(speechPanel);

        var speechLabel = new Label
        {
            Text = string.Empty,
            HorizontalAlignment = HorizontalAlignment.Center,
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            CustomMinimumSize = new Vector2(168, 0),
            MouseFilter = MouseFilterEnum.Ignore
        };
        speechLabel.AddThemeFontSizeOverride("font_size", 13);
        speechPanel.AddChild(speechLabel);

        var pingStyle = new StyleBoxFlat
        {
            BgColor = new Color(1.0f, 0.85f, 0.26f, 0.98f),
            BorderColor = new Color(0.24f, 0.14f, 0.02f, 0.95f),
            ShadowColor = new Color(0f, 0f, 0f, 0.42f),
            ShadowSize = 6,
            ShadowOffset = new Vector2(0f, 2f)
        };
        pingStyle.SetBorderWidthAll(2);
        pingStyle.SetCornerRadiusAll(14);
        pingStyle.SetContentMarginAll(5f);

        var pingPanel = new PanelContainer
        {
            Name = $"PingOverlay_{peerId}",
            CustomMinimumSize = new Vector2(146, 32),
            Visible = false,
            ZIndex = 2,
            MouseFilter = MouseFilterEnum.Ignore
        };
        pingPanel.AddThemeStyleboxOverride("panel", pingStyle);
        AddChild(pingPanel);

        var pingLabel = new Label
        {
            Text = string.Empty,
            HorizontalAlignment = HorizontalAlignment.Center,
            MouseFilter = MouseFilterEnum.Ignore
        };
        pingLabel.AddThemeFontSizeOverride("font_size", 14);
        ThemeApplier.ApplyDisplayFontIfAvailable(pingLabel);
        pingPanel.AddChild(pingLabel);

        var slot = new PeerPopupSlot
        {
            SpeechPanel = speechPanel,
            SpeechStyle = speechStyle,
            SpeechLabel = speechLabel,
            PingPanel = pingPanel,
            PingStyle = pingStyle,
            PingLabel = pingLabel
        };
        _slots[peerId] = slot;
        return slot;
    }

    private static Rect2? PositionSlotAvoidingSeatsAndPopups(
        long peerId,
        PeerPopupSlot slot,
        LayoutSnapshot layout,
        IReadOnlyList<Rect2> placedPopupRects)
    {
        if (!layout.SeatCenters.TryGetValue(peerId, out var seatCenter) ||
            !layout.SeatBounds.TryGetValue(peerId, out var myBounds))
        {
            return null;
        }

        var showSpeech = slot.SpeechPanel.Visible;
        var showPing = slot.PingPanel.Visible;
        if (!showSpeech && !showPing)
        {
            return null;
        }

        var speechMin = slot.SpeechPanel.GetCombinedMinimumSize();
        var pingMin = slot.PingPanel.GetCombinedMinimumSize();
        var speechSize = new Vector2(
            Mathf.Max(182f, Mathf.Max(slot.SpeechPanel.Size.X, speechMin.X)),
            Mathf.Max(42f, Mathf.Max(slot.SpeechPanel.Size.Y, speechMin.Y)));
        var pingSize = new Vector2(
            Mathf.Max(146f, Mathf.Max(slot.PingPanel.Size.X, pingMin.X)),
            Mathf.Max(34f, Mathf.Max(slot.PingPanel.Size.Y, pingMin.Y)));

        const float slotGap = 6f;
        var groupWidth = showSpeech && showPing
            ? Mathf.Max(speechSize.X, pingSize.X)
            : showSpeech ? speechSize.X : pingSize.X;
        var groupHeight = showSpeech && showPing
            ? speechSize.Y + slotGap + pingSize.Y
            : showSpeech ? speechSize.Y : pingSize.Y;

        var toCenter = layout.TableCenter - seatCenter;
        var dir = toCenter.LengthSquared() > 0.001f ? toCenter.Normalized() : Vector2.Down;
        var perp = new Vector2(-dir.Y, dir.X);

        // 1. 화자 좌석 바운딩 박스 바깥의 "테이블 안쪽" 안전 위치로 초기 앵커 계산
        const float seatMargin = 12f;
        Vector2 baseCenter;
        if (Mathf.Abs(dir.Y) >= Mathf.Abs(dir.X) * 1.15f)
        {
            var targetY = dir.Y > 0f
                ? myBounds.End.Y + seatMargin + groupHeight * 0.5f
                : myBounds.Position.Y - seatMargin - groupHeight * 0.5f;
            var targetX = Mathf.Lerp(seatCenter.X, layout.TableCenter.X, 0.14f);
            baseCenter = new Vector2(targetX, targetY);
        }
        else
        {
            var targetX = dir.X > 0f
                ? myBounds.End.X + seatMargin + groupWidth * 0.5f
                : myBounds.Position.X - seatMargin - groupWidth * 0.5f;
            var targetY = Mathf.Lerp(seatCenter.Y, layout.TableCenter.Y, 0.25f);
            baseCenter = new Vector2(targetX, targetY);
        }

        var safeRect = ComputeSafeStageRect(layout.StageBounds);
        baseCenter = ClampGroupCenter(baseCenter, groupWidth, groupHeight, safeRect);

        // 2. 좌석 + 기배치된 다른 활성 말풍선/핑 영역을 최소 16px 안전 여백으로 회피하는 최적 위치 탐색
        ReadOnlySpan<float> radialSteps = [0f, 18f, 38f, 60f, 84f, 110f, 136f];
        ReadOnlySpan<float> lateralSteps = [0f, 32f, -32f, 66f, -66f, 102f, -102f, 144f, -144f];
        ReadOnlySpan<float> verticalNudges = [0f, 44f, -44f, 82f, -82f, 116f, -116f];

        var bestCenter = baseCenter;
        var bestScore = float.MaxValue;
        var foundZeroCollision = false;

        foreach (var rStep in radialSteps)
        {
            foreach (var lStep in lateralSteps)
            {
                var cand = ClampGroupCenter(baseCenter + dir * rStep + perp * lStep, groupWidth, groupHeight, safeRect);
                EvaluateCandidate(cand);
            }
        }

        if (!foundZeroCollision)
        {
            foreach (var vy in verticalNudges)
            {
                foreach (var rStep in radialSteps)
                {
                    var cand = ClampGroupCenter(baseCenter + dir * rStep + new Vector2(0f, vy), groupWidth, groupHeight, safeRect);
                    EvaluateCandidate(cand);
                }
            }
        }

        // 밀집 좌석(7~12인) 최후 안전망: 테이블 중앙 주변 링 포인트 탐색
        if (!foundZeroCollision)
        {
            ReadOnlySpan<float> ringAngles = [0f, 0.785f, 1.57f, 2.356f, 3.1416f, -2.356f, -1.57f, -0.785f];
            ReadOnlySpan<float> ringRadii = [0f, 48f, 96f];
            foreach (var rad in ringRadii)
            {
                foreach (var ang in ringAngles)
                {
                    var offset = new Vector2(MathF.Cos(ang) * rad * 1.25f, MathF.Sin(ang) * rad * 0.82f);
                    var cand = ClampGroupCenter(layout.TableCenter + offset, groupWidth, groupHeight, safeRect);
                    EvaluateCandidate(cand);
                }
            }
        }

        void EvaluateCandidate(Vector2 candCenter)
        {
            var candRect = new Rect2(
                candCenter.X - groupWidth * 0.5f,
                candCenter.Y - groupHeight * 0.5f,
                groupWidth,
                groupHeight);

            // 좌석 경계 8px, 인접 말풍선/핑 간 16px(그림자+테두리 포함 시각 여백) 안전 패딩 강제
            var seatOverlap = ComputeTotalOverlapArea(candRect, layout.SeatBounds.Values, padding: 8f);
            var popupOverlap = ComputeTotalOverlapArea(candRect, placedPopupRects, padding: 16f);
            var distCost = candCenter.DistanceTo(baseCenter) * 0.02f;

            var score = seatOverlap * 12.0f + popupOverlap * 16.0f + distCost;
            var zeroCol = seatOverlap <= 0.01f && popupOverlap <= 0.01f;

            if (zeroCol && !foundZeroCollision)
            {
                foundZeroCollision = true;
                bestScore = score;
                bestCenter = candCenter;
            }
            else if (zeroCol == foundZeroCollision && score < bestScore)
            {
                bestScore = score;
                bestCenter = candCenter;
            }
        }

        Rect2? actualPlacedUnion = null;
        var topY = bestCenter.Y - groupHeight * 0.5f;
        if (showSpeech)
        {
            var speechPos = ClampTopLeft(new Vector2(bestCenter.X - speechSize.X * 0.5f, topY), speechSize, safeRect);
            slot.SpeechPanel.Position = speechPos;
            actualPlacedUnion = new Rect2(speechPos, speechSize);
            topY = speechPos.Y + speechSize.Y + slotGap;
        }

        if (showPing)
        {
            var pingPos = ClampTopLeft(new Vector2(bestCenter.X - pingSize.X * 0.5f, topY), pingSize, safeRect);
            slot.PingPanel.Position = pingPos;
            var pingRect = new Rect2(pingPos, pingSize);
            actualPlacedUnion = actualPlacedUnion.HasValue ? actualPlacedUnion.Value.Merge(pingRect) : pingRect;
        }

        return actualPlacedUnion;
    }

    private static float ComputeTotalOverlapArea(Rect2 candidate, IEnumerable<Rect2> obstacles, float padding)
    {
        var total = 0f;
        foreach (var obs in obstacles)
        {
            var expanded = obs.Grow(padding);
            if (candidate.Intersects(expanded))
            {
                var inter = candidate.Intersection(expanded);
                total += inter.Size.X * inter.Size.Y;
            }
        }

        return total;
    }

    private static Rect2 ComputeSafeStageRect(Rect2 stageBounds)
    {
        if (stageBounds.Size.X < 120f || stageBounds.Size.Y < 120f)
        {
            return new Rect2(8f, 42f, 1180f, 440f);
        }

        const float padX = 8f;
        const float topSafe = 42f;
        const float bottomSafe = 50f;
        return new Rect2(
            stageBounds.Position.X + padX,
            stageBounds.Position.Y + topSafe,
            Mathf.Max(220f, stageBounds.Size.X - padX * 2f),
            Mathf.Max(120f, stageBounds.Size.Y - topSafe - bottomSafe));
    }

    private static Vector2 ClampGroupCenter(Vector2 center, float w, float h, Rect2 safeRect)
    {
        var minX = safeRect.Position.X + w * 0.5f;
        var maxX = Mathf.Max(minX, safeRect.End.X - w * 0.5f);
        var minY = safeRect.Position.Y + h * 0.5f;
        var maxY = Mathf.Max(minY, safeRect.End.Y - h * 0.5f);
        return new Vector2(Mathf.Clamp(center.X, minX, maxX), Mathf.Clamp(center.Y, minY, maxY));
    }

    private static Vector2 ClampTopLeft(Vector2 topLeft, Vector2 size, Rect2 safeRect)
    {
        var minX = safeRect.Position.X;
        var maxX = Mathf.Max(minX, safeRect.End.X - size.X);
        var minY = safeRect.Position.Y;
        var maxY = Mathf.Max(minY, safeRect.End.Y - size.Y);
        return new Vector2(Mathf.Clamp(topLeft.X, minX, maxX), Mathf.Clamp(topLeft.Y, minY, maxY));
    }
}
