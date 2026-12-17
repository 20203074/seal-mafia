using System;
using System.Collections.Generic;
using Game.Network;
using Game.Theme;
using Godot;

namespace Game.UI;

/// <summary>
/// ESC 키 또는 우측 상단 '⚙ 설정' 버튼으로 열고 닫는 인게임 설정 모달.
/// - 오디오: 전체(Master) / 배경음(BGM) / 효과음(SFX) 볼륨 슬라이더(0~100%), 각 음소거 토글,
///   효과음 미리듣기 버튼, Phase 7-2 음성(Voice) 버스 준비 상태 표시.
/// - 화면: 창 모드 / 테두리 없는 전체화면 전환, 해상도 프리셋(1280×720, 1600×900, 1920×1080).
/// - 방/접속 정보: 현재 방 IP:포트 표시 및 클립보드 복사.
/// </summary>
[GlobalClass]
public partial class SettingsModalView : Control
{
    private SessionSecurityBridge? _securityBridge;
    private ThemeManager? _themeManager;
    private AudioManagerNode? _audioManager;
    private UserSettingsStore? _settings;

    private ColorRect _backdropScrim = null!;
    private PanelContainer _modalCard = null!;
    private Label _titleLabel = null!;

    // 오디오 컨트롤
    private HSlider _masterSlider = null!;
    private Label _masterValueLabel = null!;
    private CheckButton _masterMuteToggle = null!;

    private HSlider _bgmSlider = null!;
    private Label _bgmValueLabel = null!;
    private CheckButton _bgmMuteToggle = null!;

    private HSlider _sfxSlider = null!;
    private Label _sfxValueLabel = null!;
    private CheckButton _sfxMuteToggle = null!;

    private Button _testSfxButton = null!;
    private Label _voicePrepLabel = null!;

    // 화면 컨트롤
    private Button _windowedButton = null!;
    private Button _fullscreenButton = null!;
    private readonly List<(Vector2I Size, Button Btn)> _resolutionButtons = new();
    private Label _displayNoteLabel = null!;

    // 방 / 접속 정보 컨트롤
    private Label _roomEndpointLabel = null!;
    private Button _copyRoomButton = null!;
    private Label _copyFeedbackLabel = null!;

    private bool _isBuilt;
    private bool _suppressUiEvents;

    public bool IsOpen => Visible;

    public void Initialize(
        SessionSecurityBridge securityBridge,
        ThemeManager themeManager,
        AudioManagerNode audioManager,
        UserSettingsStore settings)
    {
        EnsureUiBuilt();
        Unsubscribe();

        _securityBridge = securityBridge;
        _themeManager = themeManager;
        _audioManager = audioManager;
        _settings = settings;

        _securityBridge.OnSessionStarted += HandleSessionChanged;
        _securityBridge.OnSessionDisconnected += HandleSessionDisconnected;
        _themeManager.OnThemeChanged += HandleThemeChanged;

        ApplyThemeStyling(_themeManager.CurrentTheme);
        SyncControlsFromStore();
        RefreshRoomInfo();
        Visible = false;
    }

    public override void _ExitTree()
    {
        Unsubscribe();
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        if (@event is InputEventKey keyEvent &&
            keyEvent.Pressed &&
            !keyEvent.Echo &&
            keyEvent.Keycode == Key.Escape)
        {
            Toggle();
            GetViewport().SetInputAsHandled();
        }
    }

    public void Open()
    {
        EnsureUiBuilt();
        SyncControlsFromStore();
        RefreshRoomInfo();
        _copyFeedbackLabel.Visible = false;
        Visible = true;
        _audioManager?.PlayUiClick();
    }

    public void Close()
    {
        if (!Visible)
        {
            return;
        }

        Visible = false;
        _audioManager?.PlayUiClick();
    }

    public void Toggle()
    {
        if (Visible)
        {
            Close();
        }
        else
        {
            Open();
        }
    }

    private void Unsubscribe()
    {
        if (_securityBridge is not null)
        {
            _securityBridge.OnSessionStarted -= HandleSessionChanged;
            _securityBridge.OnSessionDisconnected -= HandleSessionDisconnected;
        }

        if (_themeManager is not null)
        {
            _themeManager.OnThemeChanged -= HandleThemeChanged;
        }
    }

    private void EnsureUiBuilt()
    {
        if (_isBuilt)
        {
            return;
        }

        _isBuilt = true;
        ZIndex = 120;
        Visible = false;
        MouseFilter = MouseFilterEnum.Stop;
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);

        // 어두운 반투명 배경 스크림 (바깥 영역 클릭 시 닫기)
        _backdropScrim = new ColorRect
        {
            Name = "SettingsBackdropScrim",
            Color = new Color(0.02f, 0.06f, 0.14f, 0.64f),
            MouseFilter = MouseFilterEnum.Stop
        };
        AddChild(_backdropScrim);
        _backdropScrim.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        _backdropScrim.GuiInput += OnScrimGuiInput;

        var center = new CenterContainer
        {
            Name = "SettingsCenter",
            MouseFilter = MouseFilterEnum.Ignore
        };
        AddChild(center);
        center.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);

        _modalCard = new PanelContainer
        {
            Name = "SettingsModalCard",
            CustomMinimumSize = new Vector2(610, 500),
            MouseFilter = MouseFilterEnum.Stop
        };
        center.AddChild(_modalCard);

        var rootVBox = new VBoxContainer { Name = "SettingsRootVBox" };
        rootVBox.AddThemeConstantOverride("separation", 10);
        _modalCard.AddChild(rootVBox);

        // 헤더
        var headerRow = new HBoxContainer();
        headerRow.AddThemeConstantOverride("separation", 8);
        rootVBox.AddChild(headerRow);

        _titleLabel = new Label
        {
            Name = "SettingsTitleLabel",
            Text = "⚙ 게임 설정",
            SizeFlagsHorizontal = SizeFlags.ExpandFill
        };
        _titleLabel.AddThemeFontSizeOverride("font_size", 24);
        ThemeApplier.ApplyDisplayFontIfAvailable(_titleLabel);
        headerRow.AddChild(_titleLabel);

        var closeBtn = new Button
        {
            Name = "SettingsCloseButton",
            Text = "닫기 [ESC]",
            CustomMinimumSize = new Vector2(104, 34)
        };
        closeBtn.Pressed += Close;
        headerRow.AddChild(closeBtn);

        rootVBox.AddChild(new HSeparator());

        // 1. 오디오 섹션
        var audioHeader = new Label { Text = "🔊 오디오 볼륨 (Master / BGM / SFX)" };
        audioHeader.AddThemeFontSizeOverride("font_size", 17);
        ThemeApplier.ApplyDisplayFontIfAvailable(audioHeader);
        rootVBox.AddChild(audioHeader);

        (_masterSlider, _masterValueLabel, _masterMuteToggle) = CreateVolumeRow(
            rootVBox,
            "전체 (Master)",
            "Master",
            OnAudioControlsChanged);

        (_bgmSlider, _bgmValueLabel, _bgmMuteToggle) = CreateVolumeRow(
            rootVBox,
            "배경음 (BGM)",
            "Bgm",
            OnAudioControlsChanged);

        (_sfxSlider, _sfxValueLabel, _sfxMuteToggle) = CreateVolumeRow(
            rootVBox,
            "효과음 (SFX)",
            "Sfx",
            OnAudioControlsChanged);

        var audioFootRow = new HBoxContainer();
        audioFootRow.AddThemeConstantOverride("separation", 10);
        rootVBox.AddChild(audioFootRow);

        _testSfxButton = new Button
        {
            Name = "TestSfxButton",
            Text = "🔔 효과음 미리듣기",
            CustomMinimumSize = new Vector2(168, 34)
        };
        _testSfxButton.Pressed += () => _audioManager?.PlayTestSfx();
        audioFootRow.AddChild(_testSfxButton);

        _voicePrepLabel = new Label
        {
            Name = "VoiceBusReadyLabel",
            Text = "🎙️ Voice 버스 준비됨 (Phase 7-2 음성 채팅 확장 예정)",
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center
        };
        _voicePrepLabel.AddThemeFontSizeOverride("font_size", 13);
        _voicePrepLabel.AddThemeColorOverride("font_color", new Color(0.76f, 0.90f, 1.0f, 0.88f));
        audioFootRow.AddChild(_voicePrepLabel);

        rootVBox.AddChild(new HSeparator());

        // 2. 화면 섹션
        var displayHeader = new Label { Text = "🖥️ 화면 및 해상도" };
        displayHeader.AddThemeFontSizeOverride("font_size", 17);
        ThemeApplier.ApplyDisplayFontIfAvailable(displayHeader);
        rootVBox.AddChild(displayHeader);

        var modeRow = new HBoxContainer();
        modeRow.AddThemeConstantOverride("separation", 8);
        rootVBox.AddChild(modeRow);

        _windowedButton = new Button
        {
            Name = "WindowedModeButton",
            Text = "창 모드",
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            CustomMinimumSize = new Vector2(0, 36)
        };
        _windowedButton.Pressed += () => SetDisplayMode(fullscreen: false);
        modeRow.AddChild(_windowedButton);

        _fullscreenButton = new Button
        {
            Name = "FullscreenModeButton",
            Text = "테두리 없는 전체화면",
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            CustomMinimumSize = new Vector2(0, 36)
        };
        _fullscreenButton.Pressed += () => SetDisplayMode(fullscreen: true);
        modeRow.AddChild(_fullscreenButton);

        var resRow = new HBoxContainer();
        resRow.AddThemeConstantOverride("separation", 8);
        rootVBox.AddChild(resRow);

        foreach (var preset in UserSettingsStore.ResolutionPresets)
        {
            var size = preset;
            var btn = new Button
            {
                Name = $"ResPreset_{size.X}x{size.Y}",
                Text = $"{size.X} × {size.Y}",
                SizeFlagsHorizontal = SizeFlags.ExpandFill,
                CustomMinimumSize = new Vector2(0, 34)
            };
            btn.Pressed += () => SetWindowResolution(size);
            resRow.AddChild(btn);
            _resolutionButtons.Add((size, btn));
        }

        _displayNoteLabel = new Label
        {
            Name = "DisplayNoteLabel",
            Text = "변경한 설정은 user://settings.cfg 에 자동 저장됩니다.",
            AutowrapMode = TextServer.AutowrapMode.WordSmart
        };
        _displayNoteLabel.AddThemeFontSizeOverride("font_size", 13);
        _displayNoteLabel.AddThemeColorOverride("font_color", new Color(0.76f, 0.90f, 1.0f, 0.85f));
        rootVBox.AddChild(_displayNoteLabel);

        rootVBox.AddChild(new HSeparator());

        // 3. 방 / 접속 정보 섹션
        var roomHeader = new Label { Text = "🌐 현재 방 / 접속 정보" };
        roomHeader.AddThemeFontSizeOverride("font_size", 17);
        ThemeApplier.ApplyDisplayFontIfAvailable(roomHeader);
        rootVBox.AddChild(roomHeader);

        var roomRow = new HBoxContainer();
        roomRow.AddThemeConstantOverride("separation", 8);
        rootVBox.AddChild(roomRow);

        _roomEndpointLabel = new Label
        {
            Name = "RoomEndpointLabel",
            Text = "미연결 (127.0.0.1:7777)",
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            VerticalAlignment = VerticalAlignment.Center
        };
        _roomEndpointLabel.AddThemeFontSizeOverride("font_size", 15);
        roomRow.AddChild(_roomEndpointLabel);

        _copyRoomButton = new Button
        {
            Name = "CopyRoomEndpointButton",
            Text = "📋 IP:포트 복사",
            CustomMinimumSize = new Vector2(148, 34)
        };
        _copyRoomButton.Pressed += OnCopyRoomEndpointPressed;
        roomRow.AddChild(_copyRoomButton);

        _copyFeedbackLabel = new Label
        {
            Name = "CopyFeedbackLabel",
            Text = string.Empty,
            Visible = false
        };
        _copyFeedbackLabel.AddThemeFontSizeOverride("font_size", 13);
        _copyFeedbackLabel.AddThemeColorOverride("font_color", new Color(0.45f, 0.96f, 0.70f, 1.0f));
        rootVBox.AddChild(_copyFeedbackLabel);
    }

    private static (HSlider Slider, Label ValueLabel, CheckButton MuteToggle) CreateVolumeRow(
        VBoxContainer parent,
        string displayLabel,
        string keyPrefix,
        Action onChanged)
    {
        var row = new HBoxContainer { Name = $"AudioRow_{keyPrefix}" };
        row.AddThemeConstantOverride("separation", 10);
        parent.AddChild(row);

        var nameLbl = new Label
        {
            Text = displayLabel,
            CustomMinimumSize = new Vector2(128, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        nameLbl.AddThemeFontSizeOverride("font_size", 15);
        row.AddChild(nameLbl);

        var slider = new HSlider
        {
            Name = $"{keyPrefix}VolumeSlider",
            MinValue = 0,
            MaxValue = 100,
            Step = 1,
            Value = 80,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ShrinkCenter
        };
        slider.ValueChanged += _ => onChanged();
        row.AddChild(slider);

        var pctLbl = new Label
        {
            Name = $"{keyPrefix}VolumePctLabel",
            Text = "80%",
            CustomMinimumSize = new Vector2(46, 0),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center
        };
        pctLbl.AddThemeFontSizeOverride("font_size", 14);
        row.AddChild(pctLbl);

        var muteToggle = new CheckButton
        {
            Name = $"{keyPrefix}MuteToggle",
            Text = "음소거",
            CustomMinimumSize = new Vector2(104, 0)
        };
        muteToggle.Toggled += _ => onChanged();
        row.AddChild(muteToggle);

        return (slider, pctLbl, muteToggle);
    }

    private void OnScrimGuiInput(InputEvent @event)
    {
        if (@event is InputEventMouseButton mb && mb.Pressed && mb.ButtonIndex == MouseButton.Left)
        {
            Close();
        }
    }

    private void OnAudioControlsChanged()
    {
        if (_suppressUiEvents || _settings is null)
        {
            return;
        }

        _settings.MasterVolume = (float)_masterSlider.Value / 100f;
        _settings.BgmVolume = (float)_bgmSlider.Value / 100f;
        _settings.SfxVolume = (float)_sfxSlider.Value / 100f;

        _settings.MasterMuted = _masterMuteToggle.ButtonPressed;
        _settings.BgmMuted = _bgmMuteToggle.ButtonPressed;
        _settings.SfxMuted = _sfxMuteToggle.ButtonPressed;

        UpdateVolumeLabels();
        _settings.ApplyAudioSettings();
        _settings.Save();
    }

    private void SetDisplayMode(bool fullscreen)
    {
        if (_settings is null)
        {
            return;
        }

        _audioManager?.PlayUiClick();
        _settings.BorderlessFullscreen = fullscreen;
        _settings.ApplyDisplaySettings();
        _settings.Save();
        RefreshDisplayButtons();
    }

    private void SetWindowResolution(Vector2I size)
    {
        if (_settings is null)
        {
            return;
        }

        _audioManager?.PlayUiClick();
        _settings.BorderlessFullscreen = false;
        _settings.WindowWidth = size.X;
        _settings.WindowHeight = size.Y;
        _settings.ApplyDisplaySettings();
        _settings.Save();
        RefreshDisplayButtons();
    }

    private void OnCopyRoomEndpointPressed()
    {
        var endpoint = GetCurrentEndpointText();
        DisplayServer.ClipboardSet(endpoint);
        _audioManager?.PlayUiClick();
        _copyFeedbackLabel.Text = $"✓ '{endpoint}' 주소가 클립보드에 복사되었습니다.";
        _copyFeedbackLabel.Visible = true;
    }

    private void SyncControlsFromStore()
    {
        if (_settings is null)
        {
            return;
        }

        _suppressUiEvents = true;
        try
        {
            _masterSlider.Value = MathF.Round(_settings.MasterVolume * 100f);
            _bgmSlider.Value = MathF.Round(_settings.BgmVolume * 100f);
            _sfxSlider.Value = MathF.Round(_settings.SfxVolume * 100f);

            _masterMuteToggle.ButtonPressed = _settings.MasterMuted;
            _bgmMuteToggle.ButtonPressed = _settings.BgmMuted;
            _sfxMuteToggle.ButtonPressed = _settings.SfxMuted;

            UpdateVolumeLabels();
            RefreshDisplayButtons();
        }
        finally
        {
            _suppressUiEvents = false;
        }
    }

    private void UpdateVolumeLabels()
    {
        _masterValueLabel.Text = _masterMuteToggle.ButtonPressed ? "음소거" : $"{(int)_masterSlider.Value}%";
        _bgmValueLabel.Text = _bgmMuteToggle.ButtonPressed ? "음소거" : $"{(int)_bgmSlider.Value}%";
        _sfxValueLabel.Text = _sfxMuteToggle.ButtonPressed ? "음소거" : $"{(int)_sfxSlider.Value}%";
    }

    private void RefreshDisplayButtons()
    {
        if (_settings is null)
        {
            return;
        }

        var autoPlayLocked = _settings.IsAutoPlayMode;
        _windowedButton.Disabled = autoPlayLocked;
        _fullscreenButton.Disabled = autoPlayLocked;
        _windowedButton.Modulate = !_settings.BorderlessFullscreen
            ? new Color(1.0f, 0.94f, 0.56f, 1.0f)
            : new Color(0.82f, 0.88f, 0.95f, 0.85f);
        _fullscreenButton.Modulate = _settings.BorderlessFullscreen
            ? new Color(1.0f, 0.94f, 0.56f, 1.0f)
            : new Color(0.82f, 0.88f, 0.95f, 0.85f);

        foreach (var (size, btn) in _resolutionButtons)
        {
            btn.Disabled = autoPlayLocked || _settings.BorderlessFullscreen;
            var active = !_settings.BorderlessFullscreen &&
                         _settings.WindowWidth == size.X &&
                         _settings.WindowHeight == size.Y;
            btn.Modulate = active
                ? new Color(1.0f, 0.94f, 0.56f, 1.0f)
                : new Color(0.85f, 0.90f, 0.96f, 0.88f);
        }

        _displayNoteLabel.Text = autoPlayLocked
            ? "E2E 자동 실행(--autoplay) 중에는 창 배치 보호를 위해 화면 크기 변경과 설정 덮어쓰기가 우회됩니다."
            : "변경한 설정은 user://settings.cfg 에 자동 저장됩니다.";
    }

    private void RefreshRoomInfo()
    {
        var endpoint = GetCurrentEndpointText();
        if (_securityBridge is not null && _securityBridge.HasActiveMultiplayerPeer)
        {
            var roleTag = _securityBridge.IsHostAuthority ? "HOST 방 운영 중" : "CLIENT 접속 중";
            _roomEndpointLabel.Text = $"{roleTag}  ·  {endpoint}";
        }
        else
        {
            _roomEndpointLabel.Text = $"미연결  ·  기본 주소 {endpoint}";
        }
    }

    private string GetCurrentEndpointText()
    {
        var addr = _securityBridge?.ConnectedAddress;
        var port = _securityBridge?.ConnectedPort ?? 7777;
        return $"{(string.IsNullOrWhiteSpace(addr) ? "127.0.0.1" : addr)}:{port}";
    }

    private void HandleSessionChanged(long peerId, bool isHost) => RefreshRoomInfo();

    private void HandleSessionDisconnected() => RefreshRoomInfo();

    private void HandleThemeChanged(ThemeData theme) => ApplyThemeStyling(theme);

    private void ApplyThemeStyling(ThemeData? theme)
    {
        if (theme is null)
        {
            return;
        }

        var cardStyle = new StyleBoxFlat
        {
            BgColor = theme.PrimaryColor with { A = 0.94f },
            BorderColor = theme.AccentColor with { A = 0.95f },
            ShadowColor = new Color(0f, 0f, 0f, 0.72f),
            ShadowSize = 18,
            ShadowOffset = new Vector2(0f, 6f)
        };
        cardStyle.SetBorderWidthAll(3);
        cardStyle.SetCornerRadiusAll(18);
        cardStyle.SetContentMarginAll(18f);
        _modalCard.AddThemeStyleboxOverride("panel", cardStyle);
        _titleLabel.AddThemeColorOverride("font_color", theme.AccentColor);
    }
}
