# SpireAdvisor 한글 확장판 설치 스크립트. 설치.bat이 실행합니다.
# 하는 일: 게임 폴더 찾기, 세이브 백업, 모드 파일 복사, Visual C++ 런타임 확인, AI 모델 내려받기, Python과 PyTorch 준비.
param(
    [string]$GameDir = "",      # 게임 폴더를 직접 지정 (비우면 스팀에서 찾음)
    [string]$ModelsDir = "",    # 모델을 받을 폴더 (비우면 %LOCALAPPDATA%\SpireAdvisor\models)
    [string]$SaveDir = "",      # 세이브 폴더 (비우면 %APPDATA%\SlayTheSpire2\steam)
    [string]$Only = "",         # 이 캐릭터 모델만 받기 (예: REGENT). 쉼표로 여러 개
    [switch]$SkipModels,
    [switch]$SkipVc,
    [switch]$SkipBackup,
    [switch]$SkipPython,
    [switch]$NoPause
)
$ErrorActionPreference = "Stop"
[Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12

$GameFolderName = "Slay the Spire 2"
$GameExe = "SlayTheSpire2.exe"
$ModelBase = "https://github.com/YuuLuo/spirenet/releases/download/v2.2/"
$ModelPage = "https://github.com/YuuLuo/spirenet/releases/tag/v2.2"
$VcUrl = "https://aka.ms/vs/17/release/vc_redist.x64.exe"
$RescueUrl = "https://sts2-save-rescue.pages.dev/fix"
# 이름, 파일, 크기(바이트), SHA-256 (YuuLuo/spirenet v2.2 배포 글에 공개된 값)
$Models = @(
    @("아이언클래드", "IRONCLAD-s49r4-h18-v97070-ema.pt", 81839619, "c79ee4cafc1fa5939378eabb4855670184c4fb885fea640bbd6e367475a60222"),
    @("사일런트", "SILENT-s59r4-h18-v244774-ema.pt", 81661535, "a9637cc156e593df3516bb838cb0419f587d638efc31b201f68efeeb9175c96c"),
    @("디펙트", "DEFECT-s48d12-h15-v104813-ema.pt", 111560593, "7ccd0b179b1835032d69410c169a5781e6501cc06481e1cb747172b28cf1225f"),
    @("네크로바인더", "NECROBINDER-s50r4-h12-v107696-ema.pt", 81693321, "db5b4ef330d0ef63f8ec53ec2eb7ad482ee8f5698b85a9b84c4bf5827fd02b6b"),
    @("리젠트", "REGENT-s58r4-h15-v64618-ema.pt", 81504409, "d8a02d6ed8370731739ac248924414367459fa8af1c27417aafcd4839eafd2b7"),
    @("풀", "FOOL-s44fr4-h15-v255133-ema.pt", 81809003, "579f2cad5bc2076ba39a35d7050fe924ad33d67e2e74370f56037322ac9d52c0")
)

$script:Warnings = New-Object System.Collections.Generic.List[string]
function Step([string]$t) { Write-Host ""; Write-Host ("■ " + $t) -ForegroundColor Cyan }
function Ok([string]$t) { Write-Host ("  [완료] " + $t) -ForegroundColor Green }
function Info([string]$t) { Write-Host ("  " + $t) }
function Warn([string]$t) { Write-Host ("  [주의] " + $t) -ForegroundColor Yellow; $script:Warnings.Add($t) }
function Finish([int]$code) {
    Write-Host ""
    if (-not $NoPause) { Write-Host "아무 키나 누르면 창이 닫힙니다."; try { [void][Console]::ReadKey($true) } catch { } }
    exit $code
}
function Fail([string]$t) {
    Write-Host ""; Write-Host ("[실패] " + $t) -ForegroundColor Red
    Write-Host "  설치를 마치지 못했습니다. 위 내용을 확인한 뒤 설치.bat을 다시 실행해 주세요."
    Finish 1
}

function Find-GameDir {
    $roots = New-Object System.Collections.Generic.List[string]
    foreach ($k in @("HKCU:\Software\Valve\Steam", "HKLM:\SOFTWARE\WOW6432Node\Valve\Steam", "HKLM:\SOFTWARE\Valve\Steam")) {
        try {
            $p = Get-ItemProperty -Path $k -ErrorAction Stop
            foreach ($n in @("SteamPath", "InstallPath")) { if ($p.$n) { $roots.Add(([string]$p.$n).Replace("/", "\")) } }
        } catch { }
    }
    $libs = New-Object System.Collections.Generic.List[string]
    foreach ($r in $roots) {
        $libs.Add($r)
        $vdf = Join-Path $r "steamapps\libraryfolders.vdf"
        if (Test-Path -LiteralPath $vdf) {
            foreach ($m in [regex]::Matches((Get-Content -LiteralPath $vdf -Raw), '"path"\s+"([^"]+)"')) {
                $libs.Add($m.Groups[1].Value.Replace("\\", "\"))
            }
        }
    }
    foreach ($l in ($libs | Select-Object -Unique)) {
        $g = Join-Path $l ("steamapps\common\" + $GameFolderName)
        if (Test-Path -LiteralPath (Join-Path $g $GameExe)) { return $g }
    }
    return $null
}

function Pick-GameDir {
    Add-Type -AssemblyName System.Windows.Forms
    while ($true) {
        $dlg = New-Object System.Windows.Forms.FolderBrowserDialog
        $dlg.Description = "Slay the Spire 2가 설치된 폴더를 골라 주세요 (SlayTheSpire2.exe가 있는 폴더)"
        $dlg.ShowNewFolderButton = $false
        if ($dlg.ShowDialog() -ne [System.Windows.Forms.DialogResult]::OK) { return $null }
        $p = $dlg.SelectedPath
        foreach ($c in @($p, (Split-Path $p -Parent))) {
            if ($c -and (Test-Path -LiteralPath (Join-Path $c $GameExe))) { return $c }
        }
        Write-Host "  그 폴더에 SlayTheSpire2.exe가 없습니다. 다시 골라 주세요." -ForegroundColor Yellow
    }
}

# 모드 없이 하던 기록이 모드용 세이브에는 없는지 봅니다. 읽기만 하고 아무것도 바꾸지 않습니다.
function Test-ProgressOnlyInVanilla([string]$saveRoot) {
    if (-not $saveRoot -or -not (Test-Path -LiteralPath $saveRoot)) { return $false }
    function Read-Playtime([string]$file) {
        if (-not (Test-Path -LiteralPath $file)) { return 0 }
        try { $v = (Get-Content -LiteralPath $file -Raw -Encoding UTF8 | ConvertFrom-Json).total_playtime; if ($v) { return [double]$v } } catch { }
        return 0
    }
    foreach ($acct in Get-ChildItem -LiteralPath $saveRoot -Directory -ErrorAction SilentlyContinue) {
        foreach ($n in 1..3) {
            $rel = "profile$n\saves\progress.save"
            $vanilla = Read-Playtime (Join-Path $acct.FullName $rel)
            $modded = Read-Playtime (Join-Path $acct.FullName ("modded\" + $rel))
            if ($vanilla -ge 600 -and $modded -lt 3600 -and $modded -lt $vanilla) { return $true }
        }
    }
    return $false
}

function Get-Sha256([string]$path) {
    $sha = [System.Security.Cryptography.SHA256]::Create()
    $fs = [System.IO.File]::OpenRead($path)
    try { return ([BitConverter]::ToString($sha.ComputeHash($fs))).Replace("-", "").ToLowerInvariant() }
    finally { $fs.Dispose(); $sha.Dispose() }
}

function Download-File([string]$url, [string]$dest, [long]$expected, [string]$label) {
    $req = [System.Net.HttpWebRequest]::Create($url)
    $req.UserAgent = "SpireAdvisor-installer"
    $req.Timeout = 30000
    $req.ReadWriteTimeout = 60000
    $resp = $req.GetResponse()
    try {
        $total = $resp.ContentLength
        if ($total -le 0) { $total = $expected }
        $in = $resp.GetResponseStream()
        $out = [System.IO.File]::Create($dest)
        try {
            $buf = New-Object byte[] 1048576
            $done = 0L; $last = -1
            while (($n = $in.Read($buf, 0, $buf.Length)) -gt 0) {
                $out.Write($buf, 0, $n); $done += $n
                $pct = 0; if ($total -gt 0) { $pct = [int](100 * $done / $total) }
                if ($pct -ne $last) {
                    $last = $pct
                    Write-Host ("`r  {0} 받는 중 {1,3}%  ({2:N0} / {3:N0} MB)   " -f $label, $pct, ($done / 1MB), ($total / 1MB)) -NoNewline
                }
            }
            Write-Host ""
        } finally { $out.Dispose(); $in.Dispose() }
    } finally { $resp.Close() }
}

# ---------------------------------------------------------------------------------------------------
Write-Host "SpireAdvisor 한글 확장판 설치" -ForegroundColor White
Write-Host "게임 폴더에 모드를 넣고, AI 모델과 필요한 구성 요소를 준비합니다."

Step "설치할 파일 확인"
$pkg = Split-Path -Parent $PSScriptRoot
$src = Join-Path $pkg "mod\SpireAdvisor"
if (-not (Test-Path -LiteralPath (Join-Path $src "SpireAdvisor.dll")) -or -not (Test-Path -LiteralPath (Join-Path $src "impl"))) {
    Fail "설치할 모드 파일을 찾지 못했습니다. zip 파일을 열어 본 창에서 바로 실행하면 안 됩니다. zip을 오른쪽 클릭해 '압축 풀기'를 한 다음, 풀린 폴더 안의 설치.bat을 실행해 주세요."
}
Ok "모드 파일 확인"

Step "게임이 꺼져 있는지 확인"
while (Get-Process -Name "SlayTheSpire2" -ErrorAction SilentlyContinue) {
    Write-Host "  Slay the Spire 2가 켜져 있습니다. 게임을 끈 다음 Enter를 눌러 주세요." -ForegroundColor Yellow
    if ($NoPause) { Fail "게임이 켜져 있어 설치할 수 없습니다." }
    [void](Read-Host)
}
Ok "게임 꺼짐"

Step "게임 폴더 찾기"
$game = $GameDir
if ($game -and -not (Test-Path -LiteralPath (Join-Path $game $GameExe))) { Fail ("지정한 폴더에 " + $GameExe + "가 없습니다: " + $game) }
if (-not $game) { $game = Find-GameDir }
if (-not $game) {
    Info "스팀에서 게임 폴더를 찾지 못했습니다. 폴더 선택 창에서 직접 골라 주세요."
    Info "(스팀 라이브러리에서 게임을 오른쪽 클릭 → 관리 → 로컬 파일 보기로 열리는 폴더입니다.)"
    if ($NoPause) { Fail "게임 폴더를 찾지 못했습니다." }
    $game = Pick-GameDir
    if (-not $game) { Fail "게임 폴더를 고르지 않았습니다." }
}
Ok ("게임 폴더: " + $game)
$dest = Join-Path $game "mods\SpireAdvisor"
$firstInstall = -not (Test-Path -LiteralPath (Join-Path $dest "SpireAdvisor.dll"))

if (-not $SkipBackup) {
    Step "세이브 백업"
    $save = $SaveDir
    if (-not $save) { $save = Join-Path $env:APPDATA "SlayTheSpire2\steam" }
    if (-not (Test-Path -LiteralPath $save)) {
        Info "세이브 폴더가 아직 없습니다. 백업할 것이 없어 건너뜁니다."
    } elseif (-not $firstInstall) {
        Info "이미 모드를 쓰고 있어서 백업은 건너뜁니다."
    } else {
        $bak = Join-Path (Split-Path $save -Parent) ("세이브백업-SpireAdvisor설치전-" + (Get-Date -Format "yyyyMMdd-HHmmss"))
        try {
            Copy-Item -LiteralPath $save -Destination $bak -Recurse -Force
            Ok ("백업해 둔 곳: " + $bak)
        } catch { Warn ("세이브를 백업하지 못했습니다: " + $_.Exception.Message) }
    }
}

Step "모드 파일 넣기"
try {
    New-Item -ItemType Directory -Force -Path $dest | Out-Null
    foreach ($old in @("SpireAdvisor.dll", "SpireAdvisor.json", "impl", "server", "vocab")) {
        $p = Join-Path $dest $old
        if (Test-Path -LiteralPath $p) { Remove-Item -LiteralPath $p -Recurse -Force }
    }
    foreach ($item in Get-ChildItem -LiteralPath $src -Force) {
        Copy-Item -LiteralPath $item.FullName -Destination $dest -Recurse -Force
    }
} catch {
    Fail ("게임 폴더에 파일을 쓰지 못했습니다: " + $_.Exception.Message + " 설치.bat을 오른쪽 클릭해 '관리자 권한으로 실행'으로 다시 해 보세요.")
}
if (-not (Test-Path -LiteralPath (Join-Path $dest "impl\v115\SpireAdvisor.Impl.dll"))) { Fail "모드 파일이 다 들어가지 않았습니다." }
if ($firstInstall) { Ok ("새로 설치: " + $dest) } else { Ok ("새 판으로 교체 (모델과 내 설정은 그대로): " + $dest) }

if (-not $SkipVc) {
    Step "Visual C++ 런타임 확인"
    $vcOk = $false
    foreach ($k in @("HKLM:\SOFTWARE\Microsoft\VisualStudio\14.0\VC\Runtimes\x64", "HKLM:\SOFTWARE\WOW6432Node\Microsoft\VisualStudio\14.0\VC\Runtimes\x64")) {
        try { if ((Get-ItemProperty -Path $k -ErrorAction Stop).Installed -eq 1) { $vcOk = $true } } catch { }
    }
    if ($vcOk) { Ok "이미 설치돼 있음" }
    else {
        Info "설치돼 있지 않아 Microsoft에서 받아 설치합니다. '이 앱이 디바이스를 변경하도록 허용' 창이 뜨면 '예'를 눌러 주세요."
        $vc = Join-Path $env:TEMP "vc_redist.x64.exe"
        try {
            Download-File $VcUrl $vc 26000000 "Visual C++ 런타임"
            $sig = Get-AuthenticodeSignature -LiteralPath $vc
            if ($sig.Status -ne "Valid" -or $sig.SignerCertificate.Subject -notmatch "Microsoft Corporation") { throw "받은 파일의 Microsoft 서명을 확인하지 못했습니다." }
            $p = Start-Process -FilePath $vc -ArgumentList "/install", "/passive", "/norestart" -Wait -PassThru
            if ($p.ExitCode -eq 0 -or $p.ExitCode -eq 3010 -or $p.ExitCode -eq 1638) { Ok "설치 완료" }
            else { Warn ("Visual C++ 런타임 설치가 끝나지 않았습니다 (코드 " + $p.ExitCode + "). 직접 설치: " + $VcUrl) }
        } catch { Warn ("Visual C++ 런타임을 설치하지 못했습니다: " + $_.Exception.Message + " 직접 설치: " + $VcUrl) }
    }
}

if (-not $SkipModels) {
    Step "AI 모델 받기"
    $mdir = $ModelsDir
    if (-not $mdir) {
        # 설정에서 모델 폴더를 따로 정해 둔 사람은 그 폴더를 그대로 씁니다.
        try {
            $cfgFile = Join-Path $dest "SpireAdvisor.config.json"
            if (Test-Path -LiteralPath $cfgFile) {
                $cfgDir = [string]((Get-Content -LiteralPath $cfgFile -Raw -Encoding UTF8 | ConvertFrom-Json).models_dir)
                if ($cfgDir -and $cfgDir.Trim() -and (Test-Path -LiteralPath $cfgDir.Trim())) { $mdir = $cfgDir.Trim() }
            }
        } catch { }
    }
    if (-not $mdir) { $mdir = Join-Path $env:LOCALAPPDATA "SpireAdvisor\models" }
    New-Item -ItemType Directory -Force -Path $mdir | Out-Null
    $want = @($Only.Split(",") | ForEach-Object { $_.Trim().ToUpperInvariant() } | Where-Object { $_ })
    $todo = @()
    foreach ($m in $Models) {
        if ($want.Count -gt 0 -and ($want -notcontains $m[1].Split("-")[0])) { continue }
        $have = $false
        foreach ($d in @($mdir, (Join-Path $dest "models"))) {
            $f = Join-Path $d $m[1]
            if ((Test-Path -LiteralPath $f) -and ((Get-Item -LiteralPath $f).Length -eq $m[2])) { $have = $true }
        }
        if ($have) { Ok ($m[0] + ": 이미 있음") } else { $todo += , $m }
    }
    if ($todo.Count -gt 0) {
        $bytes = 0L; foreach ($m in $todo) { $bytes += $m[2] }
        Info ("캐릭터 {0}개의 모델을 받습니다. 모두 {1:N0} MB이고, 인터넷 속도에 따라 몇 분 걸립니다." -f $todo.Count, ($bytes / 1MB))
        Info ("받는 곳: " + $mdir)
        try {
            $free = (New-Object System.IO.DriveInfo ([System.IO.Path]::GetPathRoot($mdir))).AvailableFreeSpace
            if ($free -lt ($bytes + 200MB)) { Warn ("디스크 공간이 모자랄 수 있습니다 (남은 공간 {0:N0} MB)." -f ($free / 1MB)) }
        } catch { }
        foreach ($m in $todo) {
            $final = Join-Path $mdir $m[1]; $part = $final + ".part"
            $good = $false
            for ($try = 1; $try -le 2 -and -not $good; $try++) {
                try {
                    Download-File ($ModelBase + $m[1]) $part $m[2] $m[0]
                    if ((Get-Sha256 $part) -ne $m[3]) { throw "받은 파일이 원본과 다릅니다 (SHA-256 불일치)." }
                    Move-Item -LiteralPath $part -Destination $final -Force
                    $good = $true
                } catch {
                    Write-Host ""
                    if (Test-Path -LiteralPath $part) { Remove-Item -LiteralPath $part -Force -ErrorAction SilentlyContinue }
                    if ($try -eq 2) { Warn ($m[0] + " 모델을 받지 못했습니다: " + $_.Exception.Message) } else { Info "다시 시도합니다." }
                }
            }
            if ($good) { Ok ($m[0] + ": 받음") }
        }
    }
}

$pythonReady = $false
if (-not $SkipPython) {
    Step "AI 계산 프로그램 준비 (Python, PyTorch)"
    # 모드가 첫 실행 때 쓰는 것과 같은 스크립트를 준비만 하는 방식으로 불러, 게임에서 다시 받는 일이 없게 합니다.
    $setup = Join-Path $dest "server\start_server.ps1"
    if (-not (Test-Path -LiteralPath $setup)) {
        Warn "준비 스크립트를 찾지 못했습니다. 게임을 처음 켤 때 자동으로 준비됩니다."
    } else {
        Info "이미 준비돼 있으면 바로 끝납니다. 처음이면 수백 MB를 받느라 몇 분 걸립니다."
        $psExe = Join-Path $env:SystemRoot "System32\WindowsPowerShell\v1.0\powershell.exe"
        if (-not (Test-Path -LiteralPath $psExe)) { $psExe = "powershell.exe" }
        $stageText = @{
            "INSTALLING_PYTHON" = "Python을 받는 중입니다."
            "CREATING_VENV"     = "PC에 있는 Python으로 전용 환경을 만드는 중입니다."
            "INSTALLING_DEPS"   = "PyTorch를 받아 설치하는 중입니다. 가장 오래 걸리는 단계입니다."
        }
        $tail = New-Object System.Collections.Generic.Queue[string]
        $lastStage = ""; $code = 1
        $sw = [System.Diagnostics.Stopwatch]::StartNew()
        # 출력은 파일로 받고 여기서는 1초마다 경과 시간을 갱신합니다. 받는 동안 화면이 멈춘 것처럼 보이지 않게 하려는 것입니다.
        $outLog = Join-Path $env:TEMP ("spireadvisor-setup-" + $PID + ".log")
        $errLog = $outLog + ".err"
        $reader = $null
        try {
            $proc = Start-Process -FilePath $psExe -ArgumentList @("-NoProfile", "-ExecutionPolicy", "Bypass", "-File", ('"' + $setup + '"'), "-SetupOnly") `
                -NoNewWindow -PassThru -RedirectStandardOutput $outLog -RedirectStandardError $errLog
            $null = $proc.Handle
            $fs = $null
            while ($true) {
                $exited = $proc.HasExited
                if (-not $reader -and (Test-Path -LiteralPath $outLog)) {
                    $fs = New-Object System.IO.FileStream($outLog, [System.IO.FileMode]::Open, [System.IO.FileAccess]::Read, [System.IO.FileShare]::ReadWrite)
                    $reader = New-Object System.IO.StreamReader($fs, [System.Text.Encoding]::UTF8)
                }
                if ($reader) {
                    while ($null -ne ($line = $reader.ReadLine())) {
                        if ($line -match '\[SA_STAGE\]\s*(\S+)') {
                            $st = $Matches[1]
                            if ($st -ne $lastStage) {
                                $lastStage = $st
                                if ($stageText.ContainsKey($st)) { Write-Host ("`r" + (" " * 40) + "`r") -NoNewline; Write-Host ("  " + $stageText[$st]) }
                            }
                        } elseif ($line.Trim()) {
                            $tail.Enqueue($line); while ($tail.Count -gt 6) { [void]$tail.Dequeue() }
                        }
                    }
                }
                if ($exited) { break }
                Write-Host ("`r  진행 중... {0}분 {1:00}초   " -f [int][Math]::Floor($sw.Elapsed.TotalMinutes), $sw.Elapsed.Seconds) -NoNewline
                Start-Sleep -Milliseconds 1000
            }
            $code = $proc.ExitCode
        } catch {
            $tail.Enqueue($_.Exception.Message)
        } finally {
            if ($reader) { $reader.Dispose() }
            Remove-Item -LiteralPath $outLog, $errLog -Force -ErrorAction SilentlyContinue
        }
        Write-Host ("`r" + (" " * 40) + "`r") -NoNewline
        if ($code -eq 0 -and $lastStage -eq "SETUP_DONE") {
            $pythonReady = $true
            Ok "준비 완료"
        } elseif ($lastStage -eq "NEED_VCREDIST" -or $code -eq 3) {
            Warn ("Visual C++ 런타임이 없어 PyTorch를 불러오지 못했습니다. 이 파일을 설치한 뒤 설치.bat을 다시 실행해 주세요: " + $VcUrl)
        } else {
            Warn "Python과 PyTorch를 미리 준비하지 못했습니다. 인터넷 연결을 확인하고 설치.bat을 다시 실행해 주세요. 그대로 두어도 게임을 처음 켤 때 다시 시도합니다."
            foreach ($t in $tail) { Write-Host ("    " + $t) -ForegroundColor DarkGray }
        }
    }
}

Write-Host ""
Write-Host "────────────────────────────────────────────"
if ($script:Warnings.Count -eq 0) {
    Write-Host "설치가 끝났습니다." -ForegroundColor Green
} else {
    Write-Host "설치는 됐지만 확인할 것이 있습니다." -ForegroundColor Yellow
    foreach ($w in $script:Warnings) { Write-Host ("  - " + $w) -ForegroundColor Yellow }
    Write-Host ("  모델을 받지 못했다면 설치.bat을 다시 실행하거나, 직접 받아 넣어 주세요: " + $ModelPage)
}
Write-Host ""
Write-Host "이제 할 일"
Write-Host "  1. Slay the Spire 2를 켭니다."
Write-Host "  2. 모드를 켜겠냐고 물으면 켭니다. 모드를 켜면 세이브가 모드용 프로필로 따로 관리됩니다."
if ($pythonReady) {
    Write-Host "  3. 게임을 시작하면 추천이 자동으로 나타납니다. 처음 한 번은 AI를 불러오느라 조금 기다릴 수 있습니다."
} else {
    Write-Host "  3. 처음 한 번은 AI 계산에 필요한 프로그램(PyTorch)을 받느라 몇 분 걸립니다. 게임을 하다 보면 추천이 자동으로 나타납니다."
}
Write-Host "  설정창은 게임 안에서 F11입니다."
$saveRootForCheck = $SaveDir
if (-not $saveRootForCheck) { $saveRootForCheck = Join-Path $env:APPDATA "SlayTheSpire2\steam" }
$needRescue = $false
try { $needRescue = Test-ProgressOnlyInVanilla $saveRootForCheck } catch { }
if ($needRescue) {
    Step "기존 기록이 안 보일 수 있습니다"
    Info "모드를 켜면 게임이 세이브를 따로 관리합니다."
    Info "그래서 게임을 켰을 때 처음 하는 것처럼 보일 수 있습니다."
    Info "기록이 지워진 것은 아닙니다. 아래 주소에서 되살릴 수 있습니다."
    Info $RescueUrl
}
Finish 0
