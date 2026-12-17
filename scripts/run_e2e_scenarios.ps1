param(
    [string]$GodotPath = $env:GODOT_EXE,
    [int]$ScenarioTimeoutSeconds = 90,
    [int]$RecordingFps = 15,
    [string[]]$OnlyScenarios = @()
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent $PSScriptRoot
$slnPath = Join-Path $repoRoot 'MafiaTabletop.sln'
$godotProjectDir = Join-Path $repoRoot 'godot'
$artifactsRoot = Join-Path $repoRoot 'artifacts\e2e_recordings'
$scenariosVideoDir = Join-Path $artifactsRoot 'scenarios'
$logsRoot = Join-Path $artifactsRoot 'logs'
$fullVideoPath = Join-Path $artifactsRoot 'full_e2e_all_scenarios.mp4'

function Resolve-GodotGuiExecutable {
    param([string]$InputPath)

    if ([string]::IsNullOrWhiteSpace($InputPath)) {
        foreach ($cmdName in @('Godot_v4.8-stable_mono_win64.exe', 'godot', 'godot4')) {
            $cmd = Get-Command $cmdName -ErrorAction SilentlyContinue
            if ($cmd) {
                $InputPath = $cmd.Source
                break
            }
        }
    }

    if ([string]::IsNullOrWhiteSpace($InputPath)) {
        throw "Godot 4.8 (.NET) 실행 파일 경로를 지정해 주세요. 예: -GodotPath 'path\to\Godot_v4.8-stable_mono_win64.exe' 또는 환경변수 GODOT_EXE 설정"
    }

    if (-not (Test-Path -LiteralPath $InputPath)) {
        throw "지정된 Godot 경로를 찾을 수 없습니다: $InputPath"
    }

    $item = Get-Item -LiteralPath $InputPath
    $searchDir = if ($item.PSIsContainer) { $item.FullName } else { $item.DirectoryName }

    # 녹화 중 CMD/콘솔 창 완전 비노출을 위해 GUI 바이너리(--log-file 지원)를 최우선 선택한다.
    $guiCandidate = Join-Path $searchDir 'Godot_v4.8-stable_mono_win64.exe'
    if (Test-Path -LiteralPath $guiCandidate) {
        return (Get-Item -LiteralPath $guiCandidate).FullName
    }

    if (-not $item.PSIsContainer) {
        return $item.FullName
    }

    $consoleCandidate = Join-Path $searchDir 'Godot_v4.8-stable_mono_win64_console.exe'
    if (Test-Path -LiteralPath $consoleCandidate) {
        return (Get-Item -LiteralPath $consoleCandidate).FullName
    }

    throw "폴더 내에서 Godot 실행 파일을 찾지 못했습니다: $searchDir"
}

function Resolve-GodotConsoleExecutable {
    param([string]$GuiExePath)
    $dir = Split-Path -Parent $GuiExePath
    $consoleCandidate = Join-Path $dir 'Godot_v4.8-stable_mono_win64_console.exe'
    if (Test-Path -LiteralPath $consoleCandidate) {
        return (Get-Item -LiteralPath $consoleCandidate).FullName
    }
    return $GuiExePath
}

function Quote-Arg {
    param([string]$Value)
    if ($Value -match '[\s"]') {
        return '"' + ($Value -replace '"', '\"') + '"'
    }
    return $Value
}

function Get-MonitorGeometry {
    Add-Type -AssemblyName System.Windows.Forms
    $screen = [System.Windows.Forms.Screen]::PrimaryScreen
    return [pscustomobject]@{
        BoundsW = $screen.Bounds.Width
        BoundsH = $screen.Bounds.Height
        WorkX   = $screen.WorkingArea.X
        WorkY   = $screen.WorkingArea.Y
        WorkW   = $screen.WorkingArea.Width
        WorkH   = $screen.WorkingArea.Height
    }
}

function Get-GaplessWindowRects {
    param(
        [int]$PlayerCount,
        [pscustomobject]$Monitor
    )

    # 화면 빈틈(데스크톱/터미널 노출)을 0으로 만드는 2행 분할 배치:
    # - 5인: 상단 2창 대형(960x516) + 하단 3창(640x516) = 100% 채움
    # - 7인: 상단 3창(640x516) + 하단 4창(480x516) = 100% 채움
    $topCount = [int][Math]::Floor($PlayerCount / 2.0)
    $bottomCount = $PlayerCount - $topCount
    $rowCounts = @($topCount, $bottomCount)

    $rowH = [int][Math]::Floor($Monitor.WorkH / 2.0)
    $winH = [Math]::Max(340, $rowH - 40)

    $rects = @()
    $slot = 0
    for ($row = 0; $row -lt 2; $row++) {
        $cols = $rowCounts[$row]
        if ($cols -le 0) { continue }
        $cellW = [int][Math]::Floor($Monitor.WorkW / [double]$cols)
        $winW = [Math]::Max(380, $cellW - 4)

        for ($col = 0; $col -lt $cols; $col++) {
            $x = $Monitor.WorkX + ($col * $cellW) + 2
            $y = $Monitor.WorkY + ($row * $rowH) + 32
            $rects += [pscustomobject]@{
                Slot = $slot
                X    = $x
                Y    = $y
                W    = $winW
                H    = $winH
            }
            $slot++
        }
    }

    return $rects
}

function New-DarkBackdropForm {
    param([pscustomobject]$Monitor)

    Add-Type -AssemblyName System.Windows.Forms
    Add-Type -AssemblyName System.Drawing

    $form = New-Object System.Windows.Forms.Form
    $form.FormBorderStyle = [System.Windows.Forms.FormBorderStyle]::None
    $form.StartPosition = [System.Windows.Forms.FormStartPosition]::Manual
    $form.ShowInTaskbar = $false
    $form.TopMost = $false
    $form.BackColor = [System.Drawing.Color]::FromArgb(10, 26, 46)
    $form.Bounds = New-Object System.Drawing.Rectangle($Monitor.WorkX, $Monitor.WorkY, $Monitor.WorkW, $Monitor.WorkH)
    # IDE/바탕화면 위로 한 번 올라온 뒤 TopMost를 해제해, 이어서 실행되는 --always-on-top Godot 창 바로 아래에 깔리도록 보장
    $form.TopMost = $true
    $form.Show()
    $form.BringToFront()
    $form.Refresh()
    [System.Windows.Forms.Application]::DoEvents()
    $form.TopMost = $false
    [System.Windows.Forms.Application]::DoEvents()
    return $form
}

function Close-DarkBackdropForm {
    param($Form)

    if ($null -eq $Form) {
        return
    }

    try {
        $Form.Close()
        $Form.Dispose()
        [System.Windows.Forms.Application]::DoEvents()
    } catch {
    }
}

function Start-ScreenRecording {
    param(
        [string]$FfmpegExe,
        [string]$OutputMp4,
        [pscustomobject]$Monitor,
        [int]$Fps
    )

    if (Test-Path -LiteralPath $OutputMp4) {
        Remove-Item -LiteralPath $OutputMp4 -Force
    }

    # 작업 영역(1920x1032)만 정확히 캡처해 작업표시줄을 배제하고 1920x1080으로 깔끔하게 패딩한다.
    $capW = $Monitor.WorkW - ($Monitor.WorkW % 2)
    $capH = $Monitor.WorkH - ($Monitor.WorkH % 2)
    $outW = $Monitor.BoundsW - ($Monitor.BoundsW % 2)
    $outH = $Monitor.BoundsH - ($Monitor.BoundsH % 2)

    $vf = "pad=${outW}:${outH}:0:0:color=0x0a1a2e,format=yuv420p"

    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.FileName = $FfmpegExe
    $psi.UseShellExecute = $false
    $psi.CreateNoWindow = $true
    $psi.RedirectStandardInput = $true
    $psi.RedirectStandardOutput = $false
    $psi.RedirectStandardError = $false

    $argsArray = @(
        '-y',
        '-loglevel', 'error',
        '-nostats',
        '-f', 'gdigrab',
        '-framerate', "$Fps",
        '-offset_x', "$($Monitor.WorkX)",
        '-offset_y', "$($Monitor.WorkY)",
        '-video_size', "${capW}x${capH}",
        '-i', 'desktop',
        '-an',
        '-vf', (Quote-Arg $vf),
        '-c:v', 'libx264',
        '-preset', 'ultrafast',
        '-crf', '22',
        '-r', "$Fps",
        '-pix_fmt', 'yuv420p',
        (Quote-Arg $OutputMp4)
    )
    $psi.Arguments = ($argsArray -join ' ')

    $proc = New-Object System.Diagnostics.Process
    $proc.StartInfo = $psi
    [void]$proc.Start()

    return [pscustomobject]@{
        Process   = $proc
        OutputMp4 = $OutputMp4
    }
}

function Stop-ScreenRecording {
    param([pscustomobject]$Recorder)

    if ($null -eq $Recorder -or $null -eq $Recorder.Process) {
        return
    }

    $proc = $Recorder.Process
    try {
        if (-not $proc.HasExited) {
            try {
                $proc.StandardInput.WriteLine('q')
                $proc.StandardInput.Flush()
            } catch {
            }

            if (-not $proc.WaitForExit(10000)) {
                try { $proc.Kill() } catch {}
                [void]$proc.WaitForExit(3000)
            }
        }
    } finally {
        $proc.Dispose()
    }
}

function Escape-FfmpegFilterPath {
    param([string]$Path)
    return ($Path -replace '\\', '/' -replace ':', '\:')
}

function New-ScenarioTitleCardMp4 {
    param(
        [string]$FfmpegExe,
        [string]$TitleText,
        [string]$SubtitleText,
        [string]$OutputMp4,
        [string]$TempDir,
        [int]$Width,
        [int]$Height,
        [int]$Fps
    )

    $utf8NoBom = New-Object System.Text.UTF8Encoding($false)
    $titleFile = Join-Path $TempDir 'title.txt'
    $subFile = Join-Path $TempDir 'subtitle.txt'
    [System.IO.File]::WriteAllText($titleFile, $TitleText, $utf8NoBom)
    [System.IO.File]::WriteAllText($subFile, $SubtitleText, $utf8NoBom)

    $fontPath = Escape-FfmpegFilterPath 'C:\Windows\Fonts\malgunbd.ttf'
    $titlePathEsc = Escape-FfmpegFilterPath $titleFile
    $subPathEsc = Escape-FfmpegFilterPath $subFile

    $vf = "drawtext=fontfile='${fontPath}':textfile='${titlePathEsc}':fontcolor=0x6ee7ff:fontsize=56:x=(w-text_w)/2:y=(h-text_h)/2-46," +
          "drawtext=fontfile='${fontPath}':textfile='${subPathEsc}':fontcolor=0xf0f8ff:fontsize=30:x=(w-text_w)/2:y=(h-text_h)/2+36," +
          "format=yuv420p"

    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.FileName = $FfmpegExe
    $psi.UseShellExecute = $false
    $psi.CreateNoWindow = $true
    $psi.Arguments = @(
        '-y',
        '-loglevel', 'error',
        '-f', 'lavfi',
        '-i', "color=c=0x0b1f33:s=${Width}x${Height}:r=${Fps}:d=1.5",
        '-an',
        '-vf', (Quote-Arg $vf),
        '-c:v', 'libx264',
        '-preset', 'ultrafast',
        '-crf', '22',
        '-r', "$Fps",
        '-pix_fmt', 'yuv420p',
        (Quote-Arg $OutputMp4)
    ) -join ' '

    $proc = [System.Diagnostics.Process]::Start($psi)
    [void]$proc.WaitForExit(15000)
    $code = $proc.ExitCode
    $proc.Dispose()

    return ($code -eq 0 -and (Test-Path -LiteralPath $OutputMp4))
}

function Merge-FullScenarioVideo {
    param(
        [string]$FfmpegExe,
        [array]$ScenarioResults,
        [string]$OutputFullMp4,
        [string]$TempRoot,
        [int]$Width,
        [int]$Height,
        [int]$Fps
    )

    if (Test-Path -LiteralPath $OutputFullMp4) {
        Remove-Item -LiteralPath $OutputFullMp4 -Force
    }

    $segments = @()
    $index = 1
    foreach ($r in $ScenarioResults) {
        if (-not $r.RecordingPath -or -not (Test-Path -LiteralPath $r.RecordingPath)) {
            continue
        }

        $titleDir = Join-Path $TempRoot "title_$($r.Name)"
        New-Item -ItemType Directory -Path $titleDir -Force | Out-Null
        $titleMp4 = Join-Path $titleDir 'card.mp4'

        $okCard = New-ScenarioTitleCardMp4 `
            -FfmpegExe $FfmpegExe `
            -TitleText "[$index/$($ScenarioResults.Count)] $($r.Name) ($($r.Players)인)" `
            -SubtitleText $r.Desc `
            -OutputMp4 $titleMp4 `
            -TempDir $titleDir `
            -Width $Width `
            -Height $Height `
            -Fps $Fps

        if ($okCard) {
            $segments += $titleMp4
        }

        $segments += $r.RecordingPath
        $index++
    }

    if ($segments.Count -eq 0) {
        return $false
    }

    $inputArgs = @('-y', '-loglevel', 'error')
    $filterParts = @()
    $concatInputs = ''
    for ($i = 0; $i -lt $segments.Count; $i++) {
        $inputArgs += @('-i', (Quote-Arg $segments[$i]))
        $filterParts += "[$i`:v]fps=${Fps},scale=${Width}:${Height}:force_original_aspect_ratio=decrease,pad=${Width}:${Height}:(ow-iw)/2:(oh-ih)/2:color=0x0a1a2e,setsar=1,format=yuv420p[v$i]"
        $concatInputs += "[v$i]"
    }

    $filterComplex = ($filterParts -join ';') + ";${concatInputs}concat=n=$($segments.Count):v=1:a=0[outv]"

    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.FileName = $FfmpegExe
    $psi.UseShellExecute = $false
    $psi.CreateNoWindow = $true
    $psi.Arguments = ($inputArgs + @(
        '-filter_complex', (Quote-Arg $filterComplex),
        '-map', '[outv]',
        '-an',
        '-c:v', 'libx264',
        '-preset', 'veryfast',
        '-crf', '22',
        '-r', "$Fps",
        '-pix_fmt', 'yuv420p',
        '-movflags', '+faststart',
        (Quote-Arg $OutputFullMp4)
    )) -join ' '

    $proc = [System.Diagnostics.Process]::Start($psi)
    [void]$proc.WaitForExit(120000)
    $code = $proc.ExitCode
    $proc.Dispose()

    return ($code -eq 0 -and (Test-Path -LiteralPath $OutputFullMp4))
}

function Get-VideoProbeInfo {
    param([string]$Mp4Path)
    if (-not $Mp4Path -or -not (Test-Path -LiteralPath $Mp4Path)) {
        return [pscustomobject]@{ DurationSeconds = 0.0; StreamInfo = '-' }
    }

    $ffprobeCmd = Get-Command ffprobe -ErrorAction SilentlyContinue
    if ($null -eq $ffprobeCmd) {
        return [pscustomobject]@{ DurationSeconds = 0.0; StreamInfo = 'ffprobe N/A' }
    }

    $durRaw = (& $ffprobeCmd.Source -v error -show_entries format=duration -of default=noprint_wrappers=1:nokey=1 $Mp4Path 2>$null | Select-Object -First 1)
    $streamRaw = (& $ffprobeCmd.Source -v error -select_streams v:0 -show_entries stream=width,height,codec_name,nb_frames -of csv=p=0 $Mp4Path 2>$null | Select-Object -First 1)
    $durVal = 0.0
    [void][double]::TryParse($durRaw, [System.Globalization.NumberStyles]::Float, [System.Globalization.CultureInfo]::InvariantCulture, [ref]$durVal)

    return [pscustomobject]@{
        DurationSeconds = [Math]::Round($durVal, 1)
        StreamInfo      = if ($streamRaw) { $streamRaw.Trim() } else { '-' }
    }
}

Write-Host "=== [1/5] 사전 환경 확인 ===" -ForegroundColor Cyan
$godotGuiExe = Resolve-GodotGuiExecutable -InputPath $GodotPath
$godotConsoleExe = Resolve-GodotConsoleExecutable -GuiExePath $godotGuiExe
$godotVersion = (& $godotConsoleExe --version | Select-Object -First 1).Trim()
Write-Host "Godot GUI 실행 파일 (CMD 비노출): $godotGuiExe ($godotVersion)"

$ffmpegCmd = Get-Command ffmpeg -ErrorAction SilentlyContinue
$hasFfmpeg = $null -ne $ffmpegCmd
$ffmpegExe = if ($hasFfmpeg) { $ffmpegCmd.Source } else { $null }
if ($hasFfmpeg) {
    $ffmpegVer = (& $ffmpegExe -version | Select-Object -First 1).Trim()
    Write-Host "ffmpeg 확인: $ffmpegExe ($ffmpegVer)"
} else {
    Write-Warning "ffmpeg가 설치되어 있지 않습니다. 뷰포트 스크린샷 PNG 폴백으로 진행합니다."
}

$monitor = Get-MonitorGeometry
Write-Host ("주 모니터 해상도: {0}x{1} (작업 영역: {2},{3} {4}x{5})" -f $monitor.BoundsW, $monitor.BoundsH, $monitor.WorkX, $monitor.WorkY, $monitor.WorkW, $monitor.WorkH)

Write-Host "`n=== [2/5] 솔루션 빌드 및 단위 테스트 확인 ===" -ForegroundColor Cyan
& dotnet build $slnPath --nologo
if ($LASTEXITCODE -ne 0) {
    throw "dotnet build 실패 (ExitCode=$LASTEXITCODE)"
}

& dotnet test $slnPath --nologo --no-build
if ($LASTEXITCODE -ne 0) {
    throw "dotnet test 실패 (ExitCode=$LASTEXITCODE)"
}

New-Item -ItemType Directory -Path $artifactsRoot -Force | Out-Null
New-Item -ItemType Directory -Path $scenariosVideoDir -Force | Out-Null
New-Item -ItemType Directory -Path $logsRoot -Force | Out-Null

# 구버전 루트 개별 mp4가 남아 있다면 정리
Get-ChildItem -LiteralPath $artifactsRoot -Filter 'S*_*.mp4' -ErrorAction SilentlyContinue | Remove-Item -Force -ErrorAction SilentlyContinue

$scenarios = @(
    [pscustomobject]@{ Name = 'S1_LobbyAndTheme';          Players = 5; Port = 17701; Seed = 1001; Desc = '5인 로비 + 타이머 5:00/2:00 + 야간 포식자 음성 밀담 토글 + ⚙ 음성 설정 모달 + 테마 전환' },
    [pscustomobject]@{ Name = 'S2_SecrecyAndInsane';       Players = 5; Port = 17702; Seed = 1002; Desc = '역할 카드 플립 + 점박이 물범 위장 + 밤 [포식자 밀담] 및 비밀 SFX 비노출 검증' },
    [pscustomobject]@{ Name = 'S3_NightProtectAndDistort'; Players = 5; Port = 17703; Seed = 1003; Desc = '[아쿠아리움 무대] 하프 물범 보호 + 점박이 물범 왜곡 + 낮 말풍선/의심 핑 연출' },
    [pscustomobject]@{ Name = 'S4_Blocker7Players';        Players = 7; Port = 17704; Seed = 1004; Desc = '7인 밤 포식자 음성 밀담·붉은 발화 링 격리 + 레오파드 방해 + 탈락자 [관전] 음성/채팅 격리' },
    [pscustomobject]@{ Name = 'S5_DayVoteTieAndCitizenWin';Players = 5; Port = 17705; Seed = 1005; Desc = '실전 05:00 낮 Public 음성·시안 발화 링 + Hot-Mic 1초 보호 + 과반 조기 투표 -> 시민 승리' },
    [pscustomobject]@{ Name = 'S6_PredatorWinAndRestart';  Players = 5; Port = 17706; Seed = 1006; Desc = '탈락자 2인 [관전] 음성/채팅 양방향 격리 + 포식자 승리 -> 로비 복귀 및 2판째 초기화' }
)

if ($OnlyScenarios.Count -gt 0) {
    $scenarios = @($scenarios | Where-Object { $OnlyScenarios -contains $_.Name })
}

Write-Host "`n=== [3/5] E2E 시나리오 순차 실행 ($($scenarios.Count)개, CMD 비노출 + 빈틈없는 바둑판 배치) ===" -ForegroundColor Cyan
$scenarioResults = @()

foreach ($sc in $scenarios) {
    Write-Host "`n--- 시나리오 실행: $($sc.Name) ($($sc.Players)인, Port=$($sc.Port), Seed=$($sc.Seed)) ---" -ForegroundColor Yellow

    $scLogDir = Join-Path $logsRoot $sc.Name
    if (Test-Path -LiteralPath $scLogDir) {
        Remove-Item -LiteralPath $scLogDir -Recurse -Force
    }
    New-Item -ItemType Directory -Path $scLogDir -Force | Out-Null

    $mp4Path = Join-Path $scenariosVideoDir "$($sc.Name).mp4"
    $rects = Get-GaplessWindowRects -PlayerCount $sc.Players -Monitor $monitor

    $recorder = $null
    $backdrop = $null
    $procs = @()
    $timedOut = $false
    $sw = [System.Diagnostics.Stopwatch]::StartNew()

    try {
        # 1) 바탕화면/IDE가 1픽셀 틈새로도 노출되지 않도록 작업 영역 전체에 심해색 배경 폼을 배치한다.
        #    Godot 창은 모두 --always-on-top 으로 띄워져 항상 배경 폼 위에 100% 노출된다.
        if ($hasFfmpeg) {
            $backdrop = New-DarkBackdropForm -Monitor $monitor
        }

        # 2) 모든 플레이어 Godot GUI 창을 바둑판 배치로 띄운다 (CMD 창 완전 비노출).
        for ($slot = 0; $slot -lt $sc.Players; $slot++) {
            $role = if ($slot -eq 0) { 'host' } else { 'client' }
            $rect = $rects[$slot]
            $godotLogFile = Join-Path $scLogDir "godot_slot${slot}_${role}.log"

            $godotArgs = @(
                '--path', (Quote-Arg $godotProjectDir),
                '--windowed',
                '--always-on-top',
                '--position', "$($rect.X),$($rect.Y)",
                '--resolution', "$($rect.W)x$($rect.H)",
                '--log-file', (Quote-Arg $godotLogFile),
                '--',
                '--autoplay',
                "--role=$role",
                "--slot=$slot",
                "--port=$($sc.Port)",
                "--scenario=$($sc.Name)",
                "--seed=$($sc.Seed)",
                "--players=$($sc.Players)",
                (Quote-Arg "--log-dir=$scLogDir")
            )

            if (-not $hasFfmpeg) {
                $scShotDir = Join-Path $scenariosVideoDir $sc.Name
                New-Item -ItemType Directory -Path $scShotDir -Force | Out-Null
                $godotArgs += (Quote-Arg "--screenshot-dir=$scShotDir")
            }

            $psi = New-Object System.Diagnostics.ProcessStartInfo
            $psi.FileName = $godotGuiExe
            $psi.Arguments = ($godotArgs -join ' ')
            $psi.UseShellExecute = $false
            $psi.CreateNoWindow = $true

            $proc = [System.Diagnostics.Process]::Start($psi)
            $null = $proc.Handle

            $procs += [pscustomobject]@{
                Slot    = $slot
                Role    = $role
                Process = $proc
                LogFile = $godotLogFile
            }

            [System.Windows.Forms.Application]::DoEvents()
            if ($slot -eq 0) {
                Start-Sleep -Milliseconds 600
            } else {
                Start-Sleep -Milliseconds 120
            }
        }

        # 3) 시작 핸드셰이크: 모든 슬롯이 초기 UI 렌더링 및 ENet 접속을 완료하고 ready_slot_<N>.flag를 쓸 때까지 대기
        #    (검은 Godot 스플래시 및 창 로딩 구간을 녹화에서 원천 배제)
        $readyDeadline = (Get-Date).AddSeconds(25)
        $allReady = $false
        while ((Get-Date) -lt $readyDeadline) {
            [System.Windows.Forms.Application]::DoEvents()
            $readyCount = 0
            for ($s = 0; $s -lt $sc.Players; $s++) {
                if (Test-Path -LiteralPath (Join-Path $scLogDir "ready_slot_${s}.flag")) {
                    $readyCount++
                }
            }
            if ($readyCount -ge $sc.Players) {
                $allReady = $true
                break
            }
            $exitedEarly = @($procs | Where-Object { $_.Process.HasExited }).Count
            if ($exitedEarly -gt 0) {
                break
            }
            Start-Sleep -Milliseconds 100
        }

        if (-not $allReady) {
            Write-Warning "시나리오 $($sc.Name): 일부 ready_slot 플래그 대기 타임아웃 — 현재 상태로 녹화를 시작합니다."
        }

        # 모든 창이 DWM에 완전히 합성되도록 0.5초 버퍼 대기 후 녹화 시작
        for ($b = 0; $b -lt 5; $b++) {
            [System.Windows.Forms.Application]::DoEvents()
            Start-Sleep -Milliseconds 100
        }

        if ($hasFfmpeg) {
            $recorder = Start-ScreenRecording `
                -FfmpegExe $ffmpegExe `
                -OutputMp4 $mp4Path `
                -Monitor $monitor `
                -Fps $RecordingFps
            for ($b = 0; $b -lt 3; $b++) {
                [System.Windows.Forms.Application]::DoEvents()
                Start-Sleep -Milliseconds 100
            }
        }

        # 4) 녹화가 정상 시작된 직후 start.flag를 생성해 Host가 시나리오 본 진행을 개시하도록 신호
        [System.IO.File]::WriteAllText((Join-Path $scLogDir 'start.flag'), 'start', (New-Object System.Text.UTF8Encoding($false)))

        # 5) 종료 핸드셰이크 대기: 모든 슬롯이 검증 완료 후 done_slot_<N>.flag를 쓸 때까지 대기
        $deadline = (Get-Date).AddSeconds($ScenarioTimeoutSeconds)
        while ($true) {
            [System.Windows.Forms.Application]::DoEvents()
            $doneCount = 0
            for ($s = 0; $s -lt $sc.Players; $s++) {
                if (Test-Path -LiteralPath (Join-Path $scLogDir "done_slot_${s}.flag")) {
                    $doneCount++
                }
            }
            if ($doneCount -ge $sc.Players) {
                break
            }

            $alive = @($procs | Where-Object { -not $_.Process.HasExited })
            if ($alive.Count -eq 0) {
                break
            }
            if ((Get-Date) -ge $deadline) {
                $timedOut = $true
                Write-Warning "시나리오 $($sc.Name) 타임아웃(${ScenarioTimeoutSeconds}s) — 잔여 프로세스 $($alive.Count)개 강제 종료"
                break
            }
            Start-Sleep -Milliseconds 150
        }

        # 마지막 프레임이 안정적으로 기록되도록 짧은 홀드 (모든 Godot 창은 여전히 화면에 그대로 열려 있음)
        for ($b = 0; $b -lt 2; $b++) {
            [System.Windows.Forms.Application]::DoEvents()
            Start-Sleep -Milliseconds 100
        }
    } finally {
        # 6) 모든 Godot 창이 화면에 열려 있는 상태에서 ffmpeg 녹화를 먼저 정상 종료(q) — IDE/바탕화면 0프레임 보장
        Stop-ScreenRecording -Recorder $recorder
        $recorder = $null

        # 7) 녹화 완료 후 quit.flag를 생성해 모든 Godot 인스턴스를 정상 종료(ExitCode=0)시킨다.
        try {
            if (Test-Path -LiteralPath $scLogDir) {
                [System.IO.File]::WriteAllText((Join-Path $scLogDir 'quit.flag'), 'quit', (New-Object System.Text.UTF8Encoding($false)))
            }
        } catch {
        }

        $quitDeadline = (Get-Date).AddSeconds(8)
        while ((Get-Date) -lt $quitDeadline) {
            [System.Windows.Forms.Application]::DoEvents()
            $stillRunning = @($procs | Where-Object { $null -ne $_.Process -and -not $_.Process.HasExited })
            if ($stillRunning.Count -eq 0) {
                break
            }
            Start-Sleep -Milliseconds 100
        }

        foreach ($entry in $procs) {
            if ($null -ne $entry.Process) {
                if (-not $entry.Process.HasExited) {
                    try {
                        Stop-Process -Id $entry.Process.Id -Force -ErrorAction SilentlyContinue
                    } catch {
                    }
                }
                try {
                    [void]$entry.Process.WaitForExit(3000)
                } catch {
                }
            }
        }

        Close-DarkBackdropForm -Form $backdrop
        $sw.Stop()
    }

    # 결과 수집 및 자동 판정
    $peerReports = @()
    $jsonFiles = @(Get-ChildItem -LiteralPath $scLogDir -Filter 'peer_slot*.json' -ErrorAction SilentlyContinue | Sort-Object Name)
    foreach ($jf in $jsonFiles) {
        try {
            $raw = [System.IO.File]::ReadAllText($jf.FullName, [System.Text.Encoding]::UTF8)
            $peerReports += ($raw | ConvertFrom-Json)
        } catch {
            Write-Warning "JSON 파싱 실패: $($jf.FullName) — $_"
        }
    }

    $consoleErrors = New-Object System.Collections.Generic.List[string]
    $consoleWarnings = New-Object System.Collections.Generic.List[string]
    foreach ($entry in $procs) {
        if (-not (Test-Path -LiteralPath $entry.LogFile)) { continue }
        $lines = [System.IO.File]::ReadAllLines($entry.LogFile, [System.Text.Encoding]::UTF8)
        foreach ($line in $lines) {
            if ($line -match '(^|\s)(ERROR:|SCRIPT ERROR|USER ERROR|Unhandled exception)') {
                $consoleErrors.Add("[Slot $($entry.Slot)/$($entry.Role)] $line")
            } elseif ($line -match '(^|\s)(WARNING:|USER WARNING:)') {
                $consoleWarnings.Add("[Slot $($entry.Slot)/$($entry.Role)] $line")
            }
        }
    }

    $nonZeroExits = @($procs | Where-Object { $_.Process.ExitCode -ne 0 })
    $passedPeers = @($peerReports | Where-Object { $_.Passed -eq $true })
    $allFailures = @()
    foreach ($pr in $peerReports) {
        foreach ($f in @($pr.Failures)) {
            if ($f) { $allFailures += "[Slot $($pr.Slot)/$($pr.Role)] $f" }
        }
        foreach ($sv in @($pr.SecrecyViolations)) {
            if ($sv) { $allFailures += "[Slot $($pr.Slot)/$($pr.Role)] SECRECY: $sv" }
        }
    }

    if ($timedOut) {
        $allFailures += "Timeout exceeded (${ScenarioTimeoutSeconds}s)"
    }
    if ($peerReports.Count -ne $sc.Players) {
        $allFailures += "Expected $($sc.Players) peer JSON reports, got $($peerReports.Count)"
    }
    if ($nonZeroExits.Count -gt 0) {
        $codes = ($nonZeroExits | ForEach-Object { "Slot$($_.Slot)=$($_.Process.ExitCode)" }) -join ', '
        $allFailures += "Non-zero Godot exit codes: $codes"
    }

    $recordingSize = if (Test-Path -LiteralPath $mp4Path) { (Get-Item -LiteralPath $mp4Path).Length } else { 0 }
    $probe = Get-VideoProbeInfo -Mp4Path $mp4Path
    $scenarioPassed = (-not $timedOut) -and
                      ($peerReports.Count -eq $sc.Players) -and
                      ($passedPeers.Count -eq $sc.Players) -and
                      ($nonZeroExits.Count -eq 0) -and
                      ($allFailures.Count -eq 0)

    $statusText = if ($scenarioPassed) { 'PASS' } else { 'FAIL' }
    $statusColor = if ($scenarioPassed) { 'Green' } else { 'Red' }
    Write-Host ("결과: {0} | 소요: {1:N1}초 | 피어 통과: {2}/{3} | 녹화: {4:N2} MB ({5}초) | 콘솔 에러: {6}, 경고: {7}" -f `
        $statusText, $sw.Elapsed.TotalSeconds, $passedPeers.Count, $sc.Players, ($recordingSize / 1MB), $probe.DurationSeconds, $consoleErrors.Count, $consoleWarnings.Count) -ForegroundColor $statusColor

    if ($allFailures.Count -gt 0) {
        foreach ($fail in $allFailures) {
            Write-Host "  - $fail" -ForegroundColor Red
        }
    }

    $scenarioResults += [pscustomobject]@{
        Name              = $sc.Name
        Desc              = $sc.Desc
        Players           = $sc.Players
        Port              = $sc.Port
        Seed              = $sc.Seed
        Passed            = $scenarioPassed
        TimedOut          = $timedOut
        ElapsedSeconds    = [Math]::Round($sw.Elapsed.TotalSeconds, 1)
        PeerReportCount   = $peerReports.Count
        PassedPeerCount   = $passedPeers.Count
        PeerReports       = $peerReports
        Failures          = $allFailures
        RecordingPath     = if ($recordingSize -gt 0) { $mp4Path } else { '' }
        RecordingBytes    = $recordingSize
        RecordingDuration = $probe.DurationSeconds
        RecordingStream   = $probe.StreamInfo
        ConsoleErrors     = @($consoleErrors | Select-Object -Unique)
        ConsoleWarnings   = @($consoleWarnings | Select-Object -Unique)
        LogDir            = $scLogDir
    }
}

Write-Host "`n=== [4/5] 전체 통합 풀영상 생성 (full_e2e_all_scenarios.mp4) ===" -ForegroundColor Cyan
$fullVideoOk = $false
$fullVideoSize = 0
$fullVideoProbe = [pscustomobject]@{ DurationSeconds = 0.0; StreamInfo = '-' }

if ($hasFfmpeg -and $scenarioResults.Count -gt 0) {
    $mergeTempDir = Join-Path $logsRoot '_title_cards'
    if (Test-Path -LiteralPath $mergeTempDir) {
        Remove-Item -LiteralPath $mergeTempDir -Recurse -Force
    }
    New-Item -ItemType Directory -Path $mergeTempDir -Force | Out-Null

    $outW = $monitor.BoundsW - ($monitor.BoundsW % 2)
    $outH = $monitor.BoundsH - ($monitor.BoundsH % 2)

    $fullVideoOk = Merge-FullScenarioVideo `
        -FfmpegExe $ffmpegExe `
        -ScenarioResults $scenarioResults `
        -OutputFullMp4 $fullVideoPath `
        -TempRoot $mergeTempDir `
        -Width $outW `
        -Height $outH `
        -Fps $RecordingFps

    if ($fullVideoOk) {
        $fullVideoSize = (Get-Item -LiteralPath $fullVideoPath).Length
        $fullVideoProbe = Get-VideoProbeInfo -Mp4Path $fullVideoPath
        Write-Host ("전체 통합 풀영상 생성 완료: {0} ({1:N2} MB, {2}초, {3})" -f $fullVideoPath, ($fullVideoSize / 1MB), $fullVideoProbe.DurationSeconds, $fullVideoProbe.StreamInfo) -ForegroundColor Green
    } else {
        Write-Warning "전체 통합 풀영상 병합에 실패했습니다."
    }
}

Write-Host "`n=== [5/5] 리포트 생성 (artifacts/e2e_recordings/report.md) ===" -ForegroundColor Cyan
$reportPath = Join-Path $artifactsRoot 'report.md'
$bt = [char]96
$recToolText = if ($hasFfmpeg) {
    "${bt}ffmpeg${bt} (${bt}gdigrab${bt} 작업영역 $($monitor.WorkW)x$($monitor.WorkH) -> $($monitor.BoundsW)x$($monitor.BoundsH) @ ${RecordingFps}fps, CreateNoWindow=True)"
} else {
    '미설치 (뷰포트 PNG 폴백)'
}

$sb = New-Object System.Text.StringBuilder
[void]$sb.AppendLine('# E2E 멀티플레이 자동 테스트 실행 리포트 (Phase 7-2)')
[void]$sb.AppendLine('')
[void]$sb.AppendLine("- **실행 시각:** $(Get-Date -Format 'yyyy-MM-dd HH:mm:ss')")
[void]$sb.AppendLine("- **Godot 엔진:** ${bt}$godotVersion${bt} (GUI 바이너리 + ${bt}--log-file${bt} + ${bt}--always-on-top${bt}, CMD 창 비노출)")
[void]$sb.AppendLine("- **녹화 도구:** $recToolText")
[void]$sb.AppendLine("- **녹화 핸드셰이크:** ${bt}ready_slot_<N>.flag${bt} → 0.5초 버퍼 → ${bt}ffmpeg${bt} 시작 → ${bt}start.flag${bt} → ${bt}done_slot_<N>.flag${bt} → ${bt}ffmpeg${bt} 정상 종료 → ${bt}quit.flag${bt} (IDE·바탕화면·스플래시 0프레임 노출 차단)")
[void]$sb.AppendLine("- **창 배치:** 5인(상단 2창 + 하단 3창) / 7인(상단 3창 + 하단 4창) 100% 빈틈없는 바둑판 배치")
[void]$sb.AppendLine("- **사전 검증:** ${bt}dotnet build MafiaTabletop.sln${bt} 및 ${bt}dotnet test MafiaTabletop.sln${bt} 통과")
if ($fullVideoOk) {
    [void]$sb.AppendLine(("- **전체 통합 풀영상:** {0}{1}{0} ({2:N2} MB / {3:N0} B, {4}초, {5})" -f $bt, $fullVideoPath, ($fullVideoSize / 1MB), $fullVideoSize, $fullVideoProbe.DurationSeconds, $fullVideoProbe.StreamInfo))
}
[void]$sb.AppendLine('')
[void]$sb.AppendLine('## 시나리오 요약')
[void]$sb.AppendLine('')
[void]$sb.AppendLine('| 시나리오 | 인원 | 결과 | 소요(초) | 피어 통과 | 개별 영상 | 크기 | 길이(초) | 콘솔 에러 | 콘솔 경고 |')
[void]$sb.AppendLine('| --- | :---: | :---: | ---: | :---: | --- | ---: | ---: | ---: | ---: |')

foreach ($r in $scenarioResults) {
    $badge = if ($r.Passed) { 'PASS' } else { 'FAIL' }
    $recFile = if ($r.RecordingBytes -gt 0) { "${bt}scenarios/$($r.Name).mp4${bt}" } else { '-' }
    $recSizeText = if ($r.RecordingBytes -gt 0) { "{0:N2} MB" -f ($r.RecordingBytes / 1MB) } else { '0 B' }
    [void]$sb.AppendLine("| $($r.Name) | $($r.Players) | **$badge** | $($r.ElapsedSeconds) | $($r.PassedPeerCount)/$($r.Players) | $recFile | $recSizeText | $($r.RecordingDuration) | $($r.ConsoleErrors.Count) | $($r.ConsoleWarnings.Count) |")
}

[void]$sb.AppendLine('')
[void]$sb.AppendLine('## 시나리오별 상세 검증 내역')

foreach ($r in $scenarioResults) {
    [void]$sb.AppendLine('')
    [void]$sb.AppendLine("### $($r.Name) — $(if ($r.Passed) { 'PASS' } else { 'FAIL' })")
    [void]$sb.AppendLine("- **목표:** $($r.Desc)")
    $recPathText = if ($r.RecordingPath) { "${bt}$($r.RecordingPath)${bt} ($($r.RecordingDuration)초, $($r.RecordingStream))" } else { '없음' }
    [void]$sb.AppendLine("- **개별 영상:** $recPathText")
    [void]$sb.AppendLine("- **로그 디렉터리:** ${bt}$($r.LogDir)${bt}")

    if ($r.Failures.Count -gt 0) {
        [void]$sb.AppendLine('- **실패 항목:**')
        foreach ($f in $r.Failures) {
            [void]$sb.AppendLine("  - $f")
        }
    }

    foreach ($pr in $r.PeerReports) {
        $rolesText = if (@($pr.AssignedDisplayRoles).Count -gt 0) { (@($pr.AssignedDisplayRoles) -join ' -> ') } else { '없음' }
        $passTag = if ($pr.Passed) { 'PASS' } else { 'FAIL' }
        [void]$sb.AppendLine("- **Slot $($pr.Slot) ($($pr.Role), Peer $($pr.PeerId)):** **$passTag** | DisplayRole: ${bt}$rolesText${bt} | 검증 통과: $(@($pr.Assertions).Count)건")
        foreach ($a in @($pr.Assertions)) {
            [void]$sb.AppendLine("  - $a")
        }
    }

    if ($r.ConsoleErrors.Count -gt 0) {
        [void]$sb.AppendLine('- **Godot 콘솔 에러:**')
        foreach ($e in $r.ConsoleErrors) {
            [void]$sb.AppendLine("  - ${bt}$e${bt}")
        }
    }

    if ($r.ConsoleWarnings.Count -gt 0) {
        [void]$sb.AppendLine('- **Godot 콘솔 경고:**')
        foreach ($w in $r.ConsoleWarnings) {
            [void]$sb.AppendLine("  - ${bt}$w${bt}")
        }
    }
}

[System.IO.File]::WriteAllText($reportPath, $sb.ToString(), (New-Object System.Text.UTF8Encoding($false)))
Write-Host "리포트 저장 완료: $reportPath" -ForegroundColor Green

$totalPassed = @($scenarioResults | Where-Object { $_.Passed }).Count
Write-Host ("`n=== E2E 최종 결과: {0}/{1} 시나리오 통과 | 풀영상 생성: {2} ===" -f $totalPassed, $scenarioResults.Count, $fullVideoOk) -ForegroundColor $(if ($totalPassed -eq $scenarioResults.Count -and (-not $hasFfmpeg -or $fullVideoOk)) { 'Green' } else { 'Red' })

if ($totalPassed -ne $scenarioResults.Count -or ($hasFfmpeg -and -not $fullVideoOk)) {
    exit 1
}
exit 0
