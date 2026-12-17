using System;
using System.Collections.Generic;
using System.Linq;
using Game.Network;
using Game.Theme;
using Godot;

namespace Game.UI;

/// <summary>
/// ESC 키 또는 우측 상단 '⚙ 설정' 버튼으로 열고 닫는 인게임 설정 모달.
/// - 오디오: 전체(Master) / 배경음(BGM) / 효과음(SFX) / 음성 채팅(Voice) 볼륨 슬라이더(0~100%), 각 음소거 토글, 효과음 미리듣기.
/// - 음성 채팅: 입력 방식(PTT V키 / VAD 자유발화), VAD 감도 슬라이더, 마이크 입력 장치 드롭다운, 실시간 테스트 게이지, 참가자별 개별 음소거/볼륨(0~150%).
/// - 화면: 창 모드 / 테두리 없는 전체화면 전환, 해상도 프리셋(1280×720, 1600×900, 1920×1080).
/// - 방/접속 정보: 현재 방 IP:포트 표시 및 클립보드 복사.
/// </summary>
[GlobalClass]
public partial class SettingsModalView : Control
{
    private SessionSecurityBridge? _securityBridge;
    private ThemeManager? _themeManager;
    private AudioManagerNode? _audioManager;
    private VoiceChatManagerNode? _voiceManager;
    private UserSettingsStore? _settings;

    private ColorRect _backdropScrim = null!;
    private PanelContainer _modalCard = null!;
    private Label _titleLabel = null!;

    // 오디오 컨트롤 (Master / BGM / SFX / Voice)
    private HSlider _masterSlider = null!;
    private Label _masterValueLabel = null!;
    private CheckButton _masterMuteToggle = null!;

    private HSlider _bgmSlider = null!;
    private Label _bgmValueLabel = null!;
    private CheckButton _bgmMuteToggle = null!;

    private HSlider _sfxSlider = null!;
    private Label _sfxValueLabel = null!;
    private CheckButton _sfxMuteToggle = null!;

    private HSlider _voiceSlider = null!;
    private Label _voiceValueLabel = null!;
    private CheckButton _voiceMuteToggle = null!;

    private Button _testSfxButton = null!;

    // 음성 채팅 입력 설정 및 참가자별 볼륨 컨트롤
    private Button _pttModeButton = null!;
    private Button _vadModeButton = null!;
    private HSlider _vadThresholdSlider = null!;
    private Label _vadThresholdLabel = null!;
    private OptionButton _inputDeviceOption = null!;
    private ProgressBar _micTestLevelBar = null!;
    private Label _micStatusLabel = null!;
    private VBoxContainer _peerVoiceListBox = null!;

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
    public bool HasVoiceSettingsUi => _isBuilt && _voiceSlider is not null && _pttModeButton is not null && _inputDeviceOption is not null && _micTestLevelBar is not null;

    public void Initialize(
        SessionSecurityBridge securityBridge,
        ThemeManager themeManager,
        AudioManagerNode audioManager,
        UserSettingsStore settings,
        VoiceChatManagerNode? voiceManager = null)
    {
        EnsureUiBuilt();
        Unsubscribe();

        _securityBridge = securityBridge;
        _themeManager = themeManager;
        _audioManager = audioManager;
        _settings = settings;
        _voiceManager = voiceManager;

        _securityBridge.OnSessionStarted += HandleSessionChanged;
        _securityBridge.OnSessionDisconnected += HandleSessionDisconnected;
        _securityBridge.OnPlayersUpdated += HandlePlayersUpdated;
        _themeManager.OnThemeChanged += HandleThemeChanged;

        ApplyThemeStyling(_themeManager.CurrentTheme);
        RefreshInputDeviceOptions();
        SyncControlsFromStore();
        RefreshPeerVoiceList();
        RefreshRoomInfo();
        Visible = false;
    }

    public override void _ExitTree()
    {
        Unsubscribe();
    }

    public override void _Process(double delta)
    {
        if (!Visible || !_isBuilt || _voiceManager is null)
        {
            return;
        }

        _micTestLevelBar.Value = Mathf.Clamp(_voiceManager.LocalInputLevel01 * 100f, 0f, 100f);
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
        RefreshInputDeviceOptions();
        SyncControlsFromStore();
        RefreshPeerVoiceList();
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
            _securityBridge.OnPlayersUpdated -= HandlePlayersUpdated;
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
            CustomMinimumSize = new Vector2(650, 580),
            MouseFilter = MouseFilterEnum.Stop
        };
        center.AddChild(_modalCard);

        var outerVBox = new VBoxContainer { Name = "SettingsOuterVBox" };
        outerVBox.AddThemeConstantOverride("separation", 8);
        _modalCard.AddChild(outerVBox);

        // 헤더 (스크롤 바깥 상단 고정)
        var headerRow = new HBoxContainer();
        headerRow.AddThemeConstantOverride("separation", 8);
        outerVBox.AddChild(headerRow);

        _titleLabel = new Label
        {
            Name = "SettingsTitleLabel",
            Text = "⚙ 게임 설정",
            SizeFlagsHorizontal = SizeFlags.ExpandFill
        };
        _titleLabel.AddThemeFontSizeOverride("font_size", 22);
        ThemeApplier.ApplyDisplayFontIfAvailable(_titleLabel);
        headerRow.AddChild(_titleLabel);

        var closeBtn = new Button
        {
            Name = "SettingsCloseButton",
            Text = "닫기 [ESC]",
            CustomMinimumSize = new Vector2(104, 32)
        };
        closeBtn.Pressed += Close;
        headerRow.AddChild(closeBtn);

        outerVBox.AddChild(new HSeparator());

        // 본문 스크롤 영역 (모든 섹션이 1280x720 및 축소 창에서도 잘리지 않음)
        var scroll = new ScrollContainer
        {
            Name = "SettingsContentScroll",
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill
        };
        outerVBox.AddChild(scroll);

        var rootVBox = new VBoxContainer
        {
            Name = "SettingsRootVBox",
            SizeFlagsHorizontal = SizeFlags.ExpandFill
        };
        rootVBox.AddThemeConstantOverride("separation", 8);
        scroll.AddChild(rootVBox);

        // 1. 오디오 볼륨 섹션 (Master / BGM / SFX / Voice)
        var audioHeaderRow = new HBoxContainer();
        audioHeaderRow.AddThemeConstantOverride("separation", 8);
        rootVBox.AddChild(audioHeaderRow);

        var audioHeader = new Label
        {
            Text = "🔊 오디오 볼륨 (Master / BGM / SFX / Voice)",
            SizeFlagsHorizontal = SizeFlags.ExpandFill
        };
        audioHeader.AddThemeFontSizeOverride("font_size", 16);
        ThemeApplier.ApplyDisplayFontIfAvailable(audioHeader);
        audioHeaderRow.AddChild(audioHeader);

        _testSfxButton = new Button
        {
            Name = "TestSfxButton",
            Text = "🔔 효과음 미리듣기",
            CustomMinimumSize = new Vector2(148, 28)
        };
        _testSfxButton.AddThemeFontSizeOverride("font_size", 12);
        _testSfxButton.Pressed += () => _audioManager?.PlayTestSfx();
        audioHeaderRow.AddChild(_testSfxButton);

        (_masterSlider, _masterValueLabel, _masterMuteToggle) = CreateVolumeRow(
            rootVBox, "전체 (Master)", "Master", OnAudioControlsChanged);
        (_bgmSlider, _bgmValueLabel, _bgmMuteToggle) = CreateVolumeRow(
            rootVBox, "배경음 (BGM)", "Bgm", OnAudioControlsChanged);
        (_sfxSlider, _sfxValueLabel, _sfxMuteToggle) = CreateVolumeRow(
            rootVBox, "효과음 (SFX)", "Sfx", OnAudioControlsChanged);
        (_voiceSlider, _voiceValueLabel, _voiceMuteToggle) = CreateVolumeRow(
            rootVBox, "음성 채팅 (Voice)", "Voice", OnAudioControlsChanged);

        rootVBox.AddChild(new HSeparator());

        // 2. 음성 채팅 입력 및 참가자별 음량 섹션
        var voiceHeader = new Label { Text = "🎙️ 음성 채팅 입력 · 장치 · 참가자별 음량" };
        voiceHeader.AddThemeFontSizeOverride("font_size", 16);
        ThemeApplier.ApplyDisplayFontIfAvailable(voiceHeader);
        rootVBox.AddChild(voiceHeader);

        var voiceModeRow = new HBoxContainer { Name = "VoiceInputModeRow" };
        voiceModeRow.AddThemeConstantOverride("separation", 8);
        rootVBox.AddChild(voiceModeRow);

        _pttModeButton = new Button
        {
            Name = "VoicePttModeButton",
            Text = "눌러서 말하기 (PTT · V키)",
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            CustomMinimumSize = new Vector2(0, 32)
        };
        _pttModeButton.AddThemeFontSizeOverride("font_size", 13);
        _pttModeButton.Pressed += () => SetVoiceMode(usePushToTalk: true);
        voiceModeRow.AddChild(_pttModeButton);

        _vadModeButton = new Button
        {
            Name = "VoiceVadModeButton",
            Text = "음성 감지 자유발화 (VAD)",
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            CustomMinimumSize = new Vector2(0, 32)
        };
        _vadModeButton.AddThemeFontSizeOverride("font_size", 13);
        _vadModeButton.Pressed += () => SetVoiceMode(usePushToTalk: false);
        voiceModeRow.AddChild(_vadModeButton);

        var vadRow = new HBoxContainer { Name = "VadSensitivityRow" };
        vadRow.AddThemeConstantOverride("separation", 8);
        rootVBox.AddChild(vadRow);

        var vadTitle = new Label
        {
            Text = "VAD 감지 감도",
            CustomMinimumSize = new Vector2(132, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        vadTitle.AddThemeFontSizeOverride("font_size", 14);
        vadRow.AddChild(vadTitle);

        _vadThresholdSlider = new HSlider
        {
            Name = "VadThresholdSlider",
            MinValue = 2,
            MaxValue = 65,
            Step = 1,
            Value = 14,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ShrinkCenter
        };
        _vadThresholdSlider.ValueChanged += OnVadSliderChanged;
        vadRow.AddChild(_vadThresholdSlider);

        _vadThresholdLabel = new Label
        {
            Name = "VadThresholdValueLabel",
            Text = "14%",
            CustomMinimumSize = new Vector2(46, 0),
            HorizontalAlignment = HorizontalAlignment.Right
        };
        _vadThresholdLabel.AddThemeFontSizeOverride("font_size", 13);
        vadRow.AddChild(_vadThresholdLabel);

        var deviceRow = new HBoxContainer { Name = "MicDeviceRow" };
        deviceRow.AddThemeConstantOverride("separation", 8);
        rootVBox.AddChild(deviceRow);

        var devLabel = new Label
        {
            Text = "마이크 장치",
            CustomMinimumSize = new Vector2(132, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        devLabel.AddThemeFontSizeOverride("font_size", 14);
        deviceRow.AddChild(devLabel);

        _inputDeviceOption = new OptionButton
        {
            Name = "MicInputDeviceOption",
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            CustomMinimumSize = new Vector2(0, 30)
        };
        _inputDeviceOption.ItemSelected += OnInputDeviceSelected;
        deviceRow.AddChild(_inputDeviceOption);

        var micGaugeRow = new HBoxContainer { Name = "MicTestGaugeRow" };
        micGaugeRow.AddThemeConstantOverride("separation", 8);
        rootVBox.AddChild(micGaugeRow);

        var gaugeLbl = new Label
        {
            Text = "마이크 입력 레벨",
            CustomMinimumSize = new Vector2(132, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        gaugeLbl.AddThemeFontSizeOverride("font_size", 14);
        micGaugeRow.AddChild(gaugeLbl);

        _micTestLevelBar = new ProgressBar
        {
            Name = "MicTestLevelBar",
            MinValue = 0,
            MaxValue = 100,
            Value = 0,
            ShowPercentage = false,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            CustomMinimumSize = new Vector2(120, 14),
            SizeFlagsVertical = SizeFlags.ShrinkCenter
        };
        micGaugeRow.AddChild(_micTestLevelBar);

        _micStatusLabel = new Label
        {
            Name = "MicAvailabilityLabel",
            Text = "대기",
            CustomMinimumSize = new Vector2(104, 0),
            HorizontalAlignment = HorizontalAlignment.Right
        };
        _micStatusLabel.AddThemeFontSizeOverride("font_size", 12);
        micGaugeRow.AddChild(_micStatusLabel);

        var peerListHeader = new Label { Text = "참가자별 개별 음량 (0~150%) / 음소거" };
        peerListHeader.AddThemeFontSizeOverride("font_size", 13);
        peerListHeader.AddThemeColorOverride("font_color", new Color(0.82f, 0.92f, 1.0f, 0.90f));
        rootVBox.AddChild(peerListHeader);

        _peerVoiceListBox = new VBoxContainer { Name = "PeerVoiceControlList" };
        _peerVoiceListBox.AddThemeConstantOverride("separation", 4);
        rootVBox.AddChild(_peerVoiceListBox);

        rootVBox.AddChild(new HSeparator());

        // 3. 화면 섹션
        var displayHeader = new Label { Text = "🖥️ 화면 및 해상도" };
        displayHeader.AddThemeFontSizeOverride("font_size", 16);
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
            CustomMinimumSize = new Vector2(0, 32)
        };
        _windowedButton.Pressed += () => SetDisplayMode(fullscreen: false);
        modeRow.AddChild(_windowedButton);

        _fullscreenButton = new Button
        {
            Name = "FullscreenModeButton",
            Text = "테두리 없는 전체화면",
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            CustomMinimumSize = new Vector2(0, 32)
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
                CustomMinimumSize = new Vector2(0, 30)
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
        _displayNoteLabel.AddThemeFontSizeOverride("font_size", 12);
        _displayNoteLabel.AddThemeColorOverride("font_color", new Color(0.76f, 0.90f, 1.0f, 0.85f));
        rootVBox.AddChild(_displayNoteLabel);

        rootVBox.AddChild(new HSeparator());

        // 4. 방 / 접속 정보 섹션
        var roomHeader = new Label { Text = "🌐 현재 방 / 접속 정보" };
        roomHeader.AddThemeFontSizeOverride("font_size", 16);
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
        _roomEndpointLabel.AddThemeFontSizeOverride("font_size", 14);
        roomRow.AddChild(_roomEndpointLabel);

        _copyRoomButton = new Button
        {
            Name = "CopyRoomEndpointButton",
            Text = "📋 IP:포트 복사",
            CustomMinimumSize = new Vector2(142, 30)
        };
        _copyRoomButton.Pressed += OnCopyRoomEndpointPressed;
        roomRow.AddChild(_copyRoomButton);

        _copyFeedbackLabel = new Label
        {
            Name = "CopyFeedbackLabel",
            Text = string.Empty,
            Visible = false
        };
        _copyFeedbackLabel.AddThemeFontSizeOverride("font_size", 12);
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
        row.AddThemeConstantOverride("separation", 8);
        parent.AddChild(row);

        var nameLbl = new Label
        {
            Text = displayLabel,
            CustomMinimumSize = new Vector2(132, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        nameLbl.AddThemeFontSizeOverride("font_size", 14);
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
        pctLbl.AddThemeFontSizeOverride("font_size", 13);
        row.AddChild(pctLbl);

        var muteToggle = new CheckButton
        {
            Name = $"{keyPrefix}MuteToggle",
            Text = "음소거",
            CustomMinimumSize = new Vector2(98, 0)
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
        _settings.VoiceVolume = (float)_voiceSlider.Value / 100f;

        _settings.MasterMuted = _masterMuteToggle.ButtonPressed;
        _settings.BgmMuted = _bgmMuteToggle.ButtonPressed;
        _settings.SfxMuted = _sfxMuteToggle.ButtonPressed;
        _settings.VoiceMuted = _voiceMuteToggle.ButtonPressed;

        UpdateVolumeLabels();
        _settings.ApplyAudioSettings();
        _settings.Save();
    }

    private void SetVoiceMode(bool usePushToTalk)
    {
        if (_settings is null)
        {
            return;
        }

        _audioManager?.PlayUiClick();
        if (_voiceManager is not null)
        {
            _voiceManager.SetPushToTalkMode(usePushToTalk);
        }
        else
        {
            _settings.VoiceUsePushToTalk = usePushToTalk;
            _settings.Save();
        }

        RefreshVoiceInputUi();
    }

    private void OnVadSliderChanged(double value)
    {
        if (_suppressUiEvents || _settings is null)
        {
            return;
        }

        var threshold = (float)value / 100f;
        if (_voiceManager is not null)
        {
            _voiceManager.SetVadThreshold(threshold);
        }
        else
        {
            _settings.VoiceVadThreshold = threshold;
            _settings.Save();
        }

        _vadThresholdLabel.Text = $"{(int)value}%";
    }

    private void OnInputDeviceSelected(long index)
    {
        if (_suppressUiEvents || index < 0 || index >= _inputDeviceOption.ItemCount)
        {
            return;
        }

        var selectedDevice = _inputDeviceOption.GetItemText((int)index);
        _audioManager?.PlayUiClick();
        _voiceManager?.SelectInputDevice(selectedDevice);
    }

    private void RefreshInputDeviceOptions()
    {
        if (!_isBuilt)
        {
            return;
        }

        _suppressUiEvents = true;
        try
        {
            _inputDeviceOption.Clear();
            var devices = VoiceChatManagerNode.GetAvailableInputDevices();
            var saved = _settings?.VoiceInputDevice ?? "Default";
            var selectedIdx = 0;

            for (var i = 0; i < devices.Length; i++)
            {
                _inputDeviceOption.AddItem(devices[i], i);
                if (string.Equals(devices[i], saved, StringComparison.Ordinal))
                {
                    selectedIdx = i;
                }
            }

            if (_inputDeviceOption.ItemCount > 0)
            {
                _inputDeviceOption.Select(selectedIdx);
            }
        }
        finally
        {
            _suppressUiEvents = false;
        }
    }

    private void RefreshPeerVoiceList()
    {
        if (!_isBuilt)
        {
            return;
        }

        foreach (var child in _peerVoiceListBox.GetChildren())
        {
            child.QueueFree();
        }

        if (_securityBridge is null || _voiceManager is null)
        {
            return;
        }

        var localPeerId = _securityBridge.LocalPeerId;
        var remotePeers = _securityBridge.PublicPlayers.Values
            .Where(p => p.PeerId != localPeerId)
            .OrderBy(p => p.PeerId)
            .ToArray();

        if (remotePeers.Length == 0)
        {
            var emptyLbl = new Label { Text = "접속 중인 다른 참가자가 없습니다." };
            emptyLbl.AddThemeFontSizeOverride("font_size", 12);
            emptyLbl.AddThemeColorOverride("font_color", new Color(0.75f, 0.84f, 0.94f, 0.78f));
            _peerVoiceListBox.AddChild(emptyLbl);
            return;
        }

        foreach (var peer in remotePeers)
        {
            var targetId = peer.PeerId;
            var row = new HBoxContainer { Name = $"PeerVoiceRow_{targetId}" };
            row.AddThemeConstantOverride("separation", 8);
            _peerVoiceListBox.AddChild(row);

            var nameLbl = new Label
            {
                Text = peer.DisplayName,
                CustomMinimumSize = new Vector2(124, 0),
                ClipText = true
            };
            nameLbl.AddThemeFontSizeOverride("font_size", 13);
            row.AddChild(nameLbl);

            var volScale = _voiceManager.GetPeerVolumeScale(targetId);
            var pctLbl = new Label
            {
                Text = $"{MathF.Round(volScale * 100f):0}%",
                CustomMinimumSize = new Vector2(46, 0),
                HorizontalAlignment = HorizontalAlignment.Right
            };
            pctLbl.AddThemeFontSizeOverride("font_size", 12);

            var volSlider = new HSlider
            {
                MinValue = 0,
                MaxValue = 150,
                Step = 5,
                Value = MathF.Round(volScale * 100f),
                SizeFlagsHorizontal = SizeFlags.ExpandFill,
                SizeFlagsVertical = SizeFlags.ShrinkCenter
            };
            volSlider.ValueChanged += v =>
            {
                _voiceManager.SetPeerVolumeScale(targetId, (float)v / 100f);
                pctLbl.Text = $"{(int)v}%";
            };
            row.AddChild(volSlider);
            row.AddChild(pctLbl);

            var muteBtn = new CheckButton
            {
                Text = "음소거",
                ButtonPressed = _voiceManager.IsPeerIndividuallyMuted(targetId),
                CustomMinimumSize = new Vector2(92, 0)
            };
            muteBtn.Toggled += pressed => _voiceManager.SetPeerIndividuallyMuted(targetId, pressed);
            row.AddChild(muteBtn);
        }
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
            _voiceSlider.Value = MathF.Round(_settings.VoiceVolume * 100f);

            _masterMuteToggle.ButtonPressed = _settings.MasterMuted;
            _bgmMuteToggle.ButtonPressed = _settings.BgmMuted;
            _sfxMuteToggle.ButtonPressed = _settings.SfxMuted;
            _voiceMuteToggle.ButtonPressed = _settings.VoiceMuted;

            _vadThresholdSlider.Value = MathF.Round(_settings.VoiceVadThreshold * 100f);

            UpdateVolumeLabels();
            RefreshVoiceInputUi();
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
        _voiceValueLabel.Text = _voiceMuteToggle.ButtonPressed ? "음소거" : $"{(int)_voiceSlider.Value}%";
    }

    private void RefreshVoiceInputUi()
    {
        if (_settings is null)
        {
            return;
        }

        var usePtt = _settings.VoiceUsePushToTalk;
        _pttModeButton.Modulate = usePtt
            ? new Color(1.0f, 0.94f, 0.56f, 1.0f)
            : new Color(0.82f, 0.88f, 0.95f, 0.85f);
        _vadModeButton.Modulate = !usePtt
            ? new Color(1.0f, 0.94f, 0.56f, 1.0f)
            : new Color(0.82f, 0.88f, 0.95f, 0.85f);

        _vadThresholdSlider.Editable = !usePtt;
        _vadThresholdLabel.Text = $"{(int)_vadThresholdSlider.Value}%";

        if (_settings.IsAutoPlayMode)
        {
            _micStatusLabel.Text = "E2E 안전 우회";
        }
        else if (_voiceManager is not null && _voiceManager.IsMicrophoneAvailable)
        {
            _micStatusLabel.Text = _settings.LocalMicMuted ? "음소거 중" : "마이크 연결됨";
        }
        else
        {
            _micStatusLabel.Text = "마이크 없음";
        }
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

    private void HandleSessionChanged(long peerId, bool isHost)
    {
        RefreshRoomInfo();
        RefreshPeerVoiceList();
    }

    private void HandleSessionDisconnected()
    {
        RefreshRoomInfo();
        RefreshPeerVoiceList();
    }

    private void HandlePlayersUpdated(IReadOnlyList<LobbyPlayerInfo> players)
    {
        if (Visible)
        {
            RefreshPeerVoiceList();
        }
    }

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
        cardStyle.SetContentMarginAll(16f);
        _modalCard.AddThemeStyleboxOverride("panel", cardStyle);
        _titleLabel.AddThemeColorOverride("font_color", theme.AccentColor);
    }
}
