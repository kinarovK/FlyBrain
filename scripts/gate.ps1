<#
.SYNOPSIS
  FlyBrain sprint gate: build, all tests, and (when the FlyWire data exists) the
  real-brain tests against a freshly started brain service. Writes a report.

.EXAMPLE
  .\scripts\gate.ps1 -Sprint G0
  .\scripts\gate.ps1 -Sprint G0 -RecordGolden   # first run only: record tests/golden/*
  .\scripts\gate.ps1 -NoReal                     # fast part only
  .\scripts\gate.ps1 -DryRun                     # list the steps
  .\scripts\gate.ps1 -Sprint V2 -NoUi            # skip the WebView2 UI smoke tests
  .\scripts\gate.ps1 -NoCheckoutSim               # skip the fresh-clone line-ending check
#>
[CmdletBinding()]
param(
    [string]$Sprint = "manual",
    [string]$Task = "0011_VIEWER-AND-LEARNING",
    [switch]$NoReal,
    [switch]$RecordGolden,
    [switch]$DryRun,
    [switch]$NoUi,
    [switch]$NoCheckoutSim,
    [int]$Port = 8765,
    [int]$ReadyTimeoutSeconds = 300
)

$ErrorActionPreference = "Stop"
Set-StrictMode -Version Latest

$Root = Split-Path -Parent $PSScriptRoot
$Python = Join-Path $Root ".venv\Scripts\python.exe"
$GraphMetadata = Join-Path $Root "data\flywire\derived\flytrader-sparse-v1\metadata.json"
$ReportDir = Join-Path $Root "docs\project\tasks\$Task\gates"
$ExtraBrainPorts = @(8766, 8767, 8768)  # decision 16: L6 experiment instances
$BaseUrl = "http://127.0.0.1:$Port"
$RealAvailable = (Test-Path $GraphMetadata) -and (Test-Path $Python)
$RunReal = -not $NoReal -and $RealAvailable
$Node = Get-Command node -ErrorAction SilentlyContinue
# UI smoke tests (WebView2 windows) need an interactive desktop session.
$RunUi = [Environment]::UserInteractive -and -not $NoUi

$Steps = @(
    [pscustomobject]@{ Name = "build";        Command = "dotnet build FlyBrain.sln -c Debug -warnaserror -nodeReuse:false (NuGet audit warnings excluded; binlog in the log folder)" },
    [pscustomobject]@{ Name = "dotnet-test";  Command = "dotnet test FlyBrain.sln --no-build" },
    [pscustomobject]@{ Name = "pytest";       Command = ".venv\Scripts\python.exe -m pytest tests\python -q -p no:cacheprovider" },
    [pscustomobject]@{ Name = "real-pytest";  Command = ".venv\Scripts\python.exe -m pytest tests\python\real -q with FLYBRAIN_REAL=1 (real FlyWire data, in-process service; no port)" },
    [pscustomobject]@{ Name = "js-test";      Command = "node --test tests/js/**/*.test.mjs (optional: skipped when Node is not on PATH)" },
    [pscustomobject]@{ Name = "checkout-sim"; Command = "fresh clones of the committed HEAD with core.autocrlf=true (Windows CI) and LF: recorded-hash pytest in both, dotnet test Trader.Tests + FlyBrain.Learning.Tests in the CRLF clone (optional: -NoCheckoutSim)" },
    [pscustomobject]@{ Name = "brain-start";  Command = "python -m brain_service.server (port $Port), wait for /health/ready" },
    [pscustomobject]@{ Name = "real-tests";   Command = "dotnet test FlyBrain.sln --no-build -m:1 (sequential) with FLYBRAIN_REAL=1 (+ FLYBRAIN_UI=1 in an interactive session)" },
    [pscustomobject]@{ Name = "brain-stop";   Command = "stop the service, assert no brain_service process and ports $Port, $($ExtraBrainPorts -join '/') free" }
)

if ($DryRun) {
    Write-Output "FlyBrain gate (dry run) - sprint $Sprint"
    foreach ($step in $Steps) {
        $note = if ($step.Name -in @("real-pytest", "brain-start", "real-tests", "brain-stop") -and -not $RunReal) { " [skipped: FlyWire data or .venv missing, or -NoReal]" }
                elseif ($step.Name -eq "js-test" -and -not $Node) { " [skipped: Node not on PATH]" }
                elseif ($step.Name -eq "checkout-sim" -and $NoCheckoutSim) { " [skipped: -NoCheckoutSim]" }
                else { "" }
        Write-Output ("STEP {0}: {1}{2}" -f $step.Name, $step.Command, $note)
    }
    exit 0
}

$Results = New-Object System.Collections.Generic.List[object]
$LogDir = Join-Path ([System.IO.Path]::GetTempPath()) ("flybrain-gate-" + (Get-Date -Format "yyyyMMdd-HHmmss"))
New-Item -ItemType Directory -Force -Path $LogDir | Out-Null

function Add-Result([string]$Name, [bool]$Ok, [double]$Seconds, [string]$Summary) {
    $Results.Add([pscustomobject]@{ Name = $Name; Ok = $Ok; Seconds = [math]::Round($Seconds, 1); Summary = $Summary })
    $mark = if ($Ok) { "PASS" } else { "FAIL" }
    Write-Host ("[{0}] {1} ({2:N1} s) {3}" -f $mark, $Name, $Seconds, $Summary) -ForegroundColor ($(if ($Ok) { "Green" } else { "Red" }))
}

function Invoke-Step([string]$Name, [scriptblock]$Body, [scriptblock]$Summarize) {
    $log = Join-Path $LogDir "$Name.log"
    $watch = [System.Diagnostics.Stopwatch]::StartNew()
    $global:LASTEXITCODE = 0
    # Native tools write progress to stderr; do not turn that into terminating errors.
    $ErrorActionPreference = "Continue"
    try {
        & $Body 2>&1 | Tee-Object -FilePath $log | Out-Host
        $ok = ($LASTEXITCODE -eq 0)
    }
    catch {
        $_ | Out-File -Append $log
        $ok = $false
    }
    $watch.Stop()
    $text = if (Test-Path $log) { Get-Content $log -Raw } else { "" }
    $summary = if ($Summarize) { & $Summarize $text } else { "" }
    Add-Result $Name $ok $watch.Elapsed.TotalSeconds $summary
    return $ok
}

function Get-DotnetTestSummary([string]$Text) {
    $passed = 0; $failed = 0; $skipped = 0
    foreach ($m in [regex]::Matches($Text, "Failed:\s+(\d+),\s+Passed:\s+(\d+),\s+Skipped:\s+(\d+)")) {
        $failed += [int]$m.Groups[1].Value; $passed += [int]$m.Groups[2].Value; $skipped += [int]$m.Groups[3].Value
    }
    return "passed $passed, failed $failed, skipped $skipped"
}

function Get-PytestSummary([string]$Text) {
    $m = [regex]::Matches($Text, "(\d+ (passed|failed|skipped|error)[^\r\n]*)")
    if ($m.Count -gt 0) { return $m[$m.Count - 1].Groups[1].Value }
    return ""
}

function Test-PortListening([int]$P) {
    $c = Get-NetTCPConnection -LocalPort $P -State Listen -ErrorAction SilentlyContinue
    return $null -ne $c
}

function Get-BrainProcesses {
    Get-CimInstance Win32_Process -Filter "Name='python.exe'" -ErrorAction SilentlyContinue |
        Where-Object { $_.CommandLine -and $_.CommandLine -match "brain_service" }
}

Push-Location $Root
try {
    $allOk = $true
    $allOk = (Invoke-Step "build" {
        # -nodeReuse:false: do not attach to idle MSBuild nodes left by earlier builds (one gate build took 297 s
        # in L1 and was not reproducible: 13 s full rebuild); the binlog keeps per-target timings if it happens again.
        dotnet build FlyBrain.sln -c Debug -warnaserror -nodeReuse:false "-p:WarningsNotAsErrors=NU1901%3BNU1902%3BNU1903%3BNU1904" "-bl:$(Join-Path $LogDir 'build.binlog')"
    } { param($t) if ($t -match "(\d+) Warning\(s\)") { "$($Matches[1]) warnings" } else { "" } }) -and $allOk

    if ($allOk) {
        $allOk = (Invoke-Step "dotnet-test" { dotnet test FlyBrain.sln --no-build } { param($t) Get-DotnetTestSummary $t }) -and $allOk
    }

    if (Test-Path $Python) {
        $allOk = (Invoke-Step "pytest" { & $Python -m pytest tests\python -q -p no:cacheprovider } { param($t) Get-PytestSummary $t }) -and $allOk
    } else {
        Add-Result "pytest" $false 0 "missing .venv (run the app's setup or python -m venv .venv)"
        $allOk = $false
    }

    if ($RunReal -and $allOk) {
        # Real-data Python tests (task 0011 L1 onwards): run in-process against the local FlyWire data.
        $env:FLYBRAIN_REAL = "1"
        # Real-data Python tests may append measurement rows to the report too (task 0011 L3).
        $env:FLYBRAIN_GATE_MEASUREMENTS = Join-Path $LogDir "measurements.md"
        if ($RecordGolden) { $env:FLYBRAIN_RECORD_GOLDEN = "1" }
        try {
            $allOk = (Invoke-Step "real-pytest" { & $Python -m pytest tests\python\real -q -p no:cacheprovider } { param($t) Get-PytestSummary $t }) -and $allOk
        } finally {
            Remove-Item Env:FLYBRAIN_REAL, Env:FLYBRAIN_RECORD_GOLDEN, Env:FLYBRAIN_GATE_MEASUREMENTS -ErrorAction SilentlyContinue
        }
    }

    if ($Node) {
        $allOk = (Invoke-Step "js-test" { & $Node.Source --test "tests/js/**/*.test.mjs" } { param($t)
            $pass = if ($t -match "(?m)^\S*\s*pass (\d+)") { $Matches[1] } else { "?" }
            $fail = if ($t -match "(?m)^\S*\s*fail (\d+)") { $Matches[1] } else { "?" }
            "passed $pass, failed $fail (node $(& $Node.Source --version))"
        }) -and $allOk
    } else {
        Add-Result "js-test" $true 0 "skipped (Node not on PATH)"
    }

    if ($NoCheckoutSim) {
        Add-Result "checkout-sim" $true 0 "skipped (-NoCheckoutSim)"
    } elseif ($allOk) {
        # Files hashed by their raw bytes (protocol inputs, protocols, Topo configs) must be byte-identical in every
        # checkout. The windows-latest CI runner clones with core.autocrlf=true, which a developer checkout may not use,
        # so clone the committed HEAD both ways and run the byte-hash tests there (ci-fix2, 2026-12-16).
        # Uncommitted changes are not part of the clones.
        $simRoot = Join-Path $LogDir "checkout-sim"
        $head = (git rev-parse HEAD).Trim()
        $allOk = (Invoke-Step "checkout-sim" {
            foreach ($mode in @(@{ Name = "crlf"; AutoCrlf = "true" }, @{ Name = "lf"; AutoCrlf = "false" })) {
                $dir = Join-Path $simRoot $mode.Name
                git clone -q --no-checkout -c "core.autocrlf=$($mode.AutoCrlf)" -c core.eol=lf $Root $dir
                if ($LASTEXITCODE -ne 0) { return }
                git -C $dir checkout -q --detach $head
                if ($LASTEXITCODE -ne 0) { return }
                Write-Output "== $($mode.Name) clone (core.autocrlf=$($mode.AutoCrlf)) at $head"
                Push-Location $dir
                try {
                    & $Python -m pytest tests\python\test_recorded_file_hashes.py -q -p no:cacheprovider
                    if ($LASTEXITCODE -ne 0) { return }
                    if ($mode.Name -eq "crlf") {
                        foreach ($project in @("tests\dotnet\Trader.Tests", "tests\dotnet\FlyBrain.Learning.Tests")) {
                            dotnet test $project -nodeReuse:false
                            if ($LASTEXITCODE -ne 0) { return }
                        }
                    }
                } finally {
                    Pop-Location
                }
            }
        } { param($t)
            $py = [regex]::Matches($t, "(\d+) passed").Count
            "autocrlf=true and LF clones: hash tests passed in $py runs; CRLF clone dotnet $(Get-DotnetTestSummary $t)"
        }) -and $allOk
        Remove-Item -Recurse -Force $simRoot -ErrorAction SilentlyContinue
    }

    if ($RunReal -and $allOk) {
        $brain = $null
        $startWatch = [System.Diagnostics.Stopwatch]::StartNew()
        if (Test-PortListening $Port) {
            Add-Result "brain-start" $false 0 "port $Port is already in use - stop the running brain/app first"
            $allOk = $false
        } else {
            $env:FLYBRAIN_EAGER_WHOLE = "0"
            $brain = Start-Process -FilePath $Python -ArgumentList @("-u", "-m", "brain_service.server") `
                -WorkingDirectory $Root -WindowStyle Hidden -PassThru `
                -RedirectStandardOutput (Join-Path $LogDir "brain.out.log") -RedirectStandardError (Join-Path $LogDir "brain.err.log")
            $MeasurementsPath = Join-Path $LogDir "measurements.md"
            $ready = $false
            while ($startWatch.Elapsed.TotalSeconds -lt $ReadyTimeoutSeconds -and -not $brain.HasExited) {
                try {
                    $r = Invoke-WebRequest -Uri "$BaseUrl/health/ready" -UseBasicParsing -TimeoutSec 3
                    if ($r.StatusCode -eq 200) { $ready = $true; break }
                } catch { }
                Start-Sleep -Milliseconds 500
            }
            Add-Result "brain-start" $ready $startWatch.Elapsed.TotalSeconds ($(if ($ready) { "ready (reference domain)" } else { "not ready; see $LogDir\brain.err.log" }))
            $allOk = $ready -and $allOk

            if ($ready) {
                $env:FLYBRAIN_REAL = "1"
                $env:FLYBRAIN_GATE_MEASUREMENTS = $MeasurementsPath
                if ($RunUi) { $env:FLYBRAIN_UI = "1" }
                $env:FLYBRAIN_BRAIN_SERVICE_URL = $BaseUrl
                if ($RecordGolden) { $env:FLYBRAIN_RECORD_GOLDEN = "1" }
                try {
                    # Sequential: the brain allows only 4 sessions, so real-brain tests must not run in parallel.
                    $allOk = (Invoke-Step "real-tests" {
                        dotnet test FlyBrain.sln --no-build -m:1 -- RunConfiguration.DisableParallelization=true xUnit.ParallelizeTestCollections=false
                    } { param($t) Get-DotnetTestSummary $t }) -and $allOk
                } finally {
                    Remove-Item Env:FLYBRAIN_REAL, Env:FLYBRAIN_RECORD_GOLDEN, Env:FLYBRAIN_UI, Env:FLYBRAIN_GATE_MEASUREMENTS -ErrorAction SilentlyContinue
                }
            }

            $stopWatch = [System.Diagnostics.Stopwatch]::StartNew()
            if ($brain -and -not $brain.HasExited) {
                Stop-Process -Id $brain.Id -Force -ErrorAction SilentlyContinue
                $brain.WaitForExit(10000) | Out-Null
            }
            Start-Sleep -Milliseconds 500
            $leftovers = @(Get-BrainProcesses)
            # Decision 16 (task 0011 L6): the extra experiment instances use ports 8766-8768; none may be left either.
            $busyPorts = @(@($Port) + $ExtraBrainPorts | Where-Object { Test-PortListening $_ })
            $portBusy = $busyPorts.Count -gt 0
            $stopOk = ($leftovers.Count -eq 0) -and -not $portBusy
            Add-Result "brain-stop" $stopOk $stopWatch.Elapsed.TotalSeconds ($(if ($stopOk) { "no brain_service process, ports $Port and $($ExtraBrainPorts -join '/') free" } else { "leftover processes: $($leftovers.Count), busy ports: $($busyPorts -join ', ')" }))
            $allOk = $stopOk -and $allOk
        }
    } elseif (-not $RunReal) {
        $reason = if ($NoReal) { "-NoReal" } else { "FlyWire data or .venv missing" }
        Add-Result "real-tests" $true 0 "skipped ($reason)"
    }

    New-Item -ItemType Directory -Force -Path $ReportDir | Out-Null
    $commit = (git rev-parse --short HEAD 2>$null)
    $branch = (git branch --show-current 2>$null)
    $dirty = if (git status --porcelain 2>$null) { " (uncommitted changes)" } else { "" }
    $verdict = if ($allOk) { "PASS" } else { "FAIL" }
    $lines = @(
        "# Gate report: $Sprint",
        "",
        "- Result: **$verdict**",
        "- Date: $(Get-Date -Format 'yyyy-MM-dd HH:mm')",
        "- Branch / commit: $branch / $commit$dirty",
        "- Real-brain tests: $(if ($RunReal) { 'run' } else { 'skipped' })$(if ($RecordGolden) { ' (golden files recorded)' } else { '' })",
        "- UI smoke tests: $(if ($RunReal -and $RunUi) { 'run (FLYBRAIN_UI=1)' } else { 'skipped (no interactive session, -NoUi or no real-brain run)' })",
        "- Logs: $LogDir",
        "",
        "| Step | Result | Seconds | Summary |",
        "|---|---|---:|---|"
    )
    foreach ($r in $Results) {
        $lines += "| $($r.Name) | $(if ($r.Ok) { 'pass' } else { 'FAIL' }) | $($r.Seconds) | $($r.Summary) |"
    }
    $measurementsFile = Join-Path $LogDir "measurements.md"
    if (Test-Path $measurementsFile) {
        $lines += ""
        $lines += "## Measurements (dev machine: $([Environment]::ProcessorCount) logical CPUs, $([math]::Round((Get-CimInstance Win32_ComputerSystem).TotalPhysicalMemory / 1GB)) GB RAM)"
        $lines += ""
        $lines += "| Measurement | Value |"
        $lines += "|---|---|"
        $lines += @(Get-Content $measurementsFile)
    }
    $reportPath = Join-Path $ReportDir "$Sprint.md"
    ($lines -join [Environment]::NewLine) + [Environment]::NewLine | Set-Content -Path $reportPath -Encoding UTF8
    Write-Host ""
    Write-Host "Gate $verdict - report: $reportPath" -ForegroundColor ($(if ($allOk) { "Green" } else { "Red" }))
    if (-not $allOk) { exit 1 }
    exit 0
}
finally {
    Remove-Item Env:FLYBRAIN_EAGER_WHOLE, Env:FLYBRAIN_BRAIN_SERVICE_URL, Env:FLYBRAIN_REAL, Env:FLYBRAIN_RECORD_GOLDEN, Env:FLYBRAIN_UI, Env:FLYBRAIN_GATE_MEASUREMENTS -ErrorAction SilentlyContinue
    Pop-Location
}
