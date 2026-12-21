<#
.SYNOPSIS
    물범마피아 (Seal Mafia) 2인 창 실전 청음 · 마이크 테스트 원클릭 런처.

.DESCRIPTION
    --autoplay 플래그 없이(실제 BGM/SFX/마이크/음성 채팅 활성화 상태) 두 개의 Godot 4.8 창을
    화면 좌우에 겹치지 않게 나란히 실행해 로컬(127.0.0.1) Host/Client 실전 청음 및 마이크 테스트를 수행합니다.
    개인 로컬 경로는 포함하지 않으며, -GodotPath 인자, GODOT_EXE 환경 변수, 또는 PATH에서 실행 파일을 찾습니다.

.EXAMPLE
    .\scripts\run_live_2p_audio_test.ps1
.EXAMPLE
    .\scripts\run_live_2p_audio_test.ps1 -GodotPath "D:\Tools\Godot\Godot_v4.8-stable_mono_win64.exe"
#>
param(
    [string]$GodotPath = $env:GODOT_EXE,
    [switch]$SkipBuild,
    [int]$WindowWidth = 0,
    [int]$WindowHeight = 720
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent $PSScriptRoot
$slnPath = Join-Path $repoRoot 'MafiaTabletop.sln'
$godotProjectDir = Join-Path $repoRoot 'godot'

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
        throw "Godot 4.8 (.NET) 실행 파일 경로를 찾을 수 없습니다. `$env:GODOT_EXE 환경 변수를 설정하거나 -GodotPath 인자로 경로를 전달해 주세요."
    }

    if (-not (Test-Path -LiteralPath $InputPath)) {
        throw "지정된 Godot 경로를 찾을 수 없습니다: $InputPath"
    }

    $item = Get-Item -LiteralPath $InputPath
    $searchDir = if ($item.PSIsContainer) { $item.FullName } else { $item.DirectoryName }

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

function Quote-Arg {
    param([string]$Value)
    if ($Value -match '[\s"]') {
        return '"' + ($Value -replace '"', '\"') + '"'
    }
    return $Value
}

function Get-SideBySideRects {
    param(
        [int]$RequestedWidth,
        [int]$RequestedHeight
    )

    Add-Type -AssemblyName System.Windows.Forms
    $work = [System.Windows.Forms.Screen]::PrimaryScreen.WorkingArea

    $halfMaxW = [Math]::Max(640, [int][Math]::Floor($work.Width / 2.0) - 8)
    $w = if ($RequestedWidth -gt 0) { [Math]::Min($RequestedWidth, $halfMaxW) } else { [Math]::Min(1280, $halfMaxW) }
    $h = [Math]::Min([Math]::Max(480, $RequestedHeight), [Math]::Max(480, $work.Height - 48))

    $totalW = ($w * 2) + 8
    $startX = $work.X + [Math]::Max(0, [int][Math]::Floor(($work.Width - $totalW) / 2.0))
    $startY = $work.Y + [Math]::Max(32, [int][Math]::Floor(($work.Height - $h) / 2.0))

    return @(
        [pscustomobject]@{ Label = 'Left (Host)';   X = $startX;          Y = $startY; W = $w; H = $h },
        [pscustomobject]@{ Label = 'Right (Client)'; X = $startX + $w + 8; Y = $startY; W = $w; H = $h }
    )
}

$godotExe = Resolve-GodotGuiExecutable -InputPath $GodotPath
Write-Host "=========================================" -ForegroundColor Cyan
Write-Host " 물범마피아 (Seal Mafia) 2인 실전 음성 테스트" -ForegroundColor Cyan
Write-Host "=========================================" -ForegroundColor Cyan
Write-Host "Godot: $godotExe"

if (-not $SkipBuild) {
    Write-Host "[1/2] 솔루션 빌드 확인 (dotnet build MafiaTabletop.sln)..." -ForegroundColor Yellow
    & dotnet build $slnPath --nologo
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet build 실패 (exit code $LASTEXITCODE)"
    }
}

$rects = Get-SideBySideRects -RequestedWidth $WindowWidth -RequestedHeight $WindowHeight
Write-Host "[2/2] 실전 오디오/마이크 활성화 상태로 2인 창 실행 중..." -ForegroundColor Yellow

$procs = @()
foreach ($rect in $rects) {
    $argList = @(
        '--path', (Quote-Arg $godotProjectDir),
        '--windowed',
        '--position', "$($rect.X),$($rect.Y)",
        '--resolution', "$($rect.W)x$($rect.H)",
        '--',
        '--preserve-window'
    )

    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.FileName = $godotExe
    $psi.Arguments = ($argList -join ' ')
    $psi.WorkingDirectory = $repoRoot
    $psi.UseShellExecute = $false
    $psi.CreateNoWindow = $true

    $proc = [System.Diagnostics.Process]::Start($psi)
    $procs += $proc
    Write-Host ("  -> {0}: PID={1}, {2}x{3} @ ({4},{5})" -f $rect.Label, $proc.Id, $rect.W, $rect.H, $rect.X, $rect.Y) -ForegroundColor Green
    Start-Sleep -Milliseconds 350
}

Write-Host ""
Write-Host "실전 청음 / 마이크 테스트 체크리스트:" -ForegroundColor Cyan
Write-Host "  1. [단독 루프백 점검] 아무 창이나 우측 상단 '⚙ 설정' -> '🔊 오디오 · 음성' 탭 ->"
Write-Host "     '🎧 내 목소리 테스트 (코덱 루프백): ON' 을 켜고 말해 보세요 (음질·지연·잡음 확인)."
Write-Host "     ※ 창을 닫거나 경기를 시작하면 루프백은 자동으로 OFF 됩니다."
Write-Host "  2. [2인 연결] 왼쪽 창 '방 만들기'(127.0.0.1:7777) -> 오른쪽 창 '방 참가'."
Write-Host "     ※ 양쪽 창 BGM이 겹치면 한쪽 창 설정에서 BGM만 음소거하면 음성에 집중하기 좋습니다."
Write-Host "  3. [송수신 점검] 왼쪽 창 활성화 후 [V] 키를 누른 채 말하기(PTT) 또는 VAD 전환 후 발화."
Write-Host "     -> 오른쪽 창에서 상대 목소리 재생, 발화 링, '참가자별 음량/음소거'가 정상 동작하는지 확인."
Write-Host "  4. [포커스 안전] 채팅 입력창에 포커스를 둔 상태에서 'V'를 입력할 때 마이크가 켜지지 않는지 확인."
Write-Host ""
