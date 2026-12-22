<#
.SYNOPSIS
  Builds the installable FlyBrain release: a self-contained single-file FlyBrain.exe (win-x64) plus the
  Python brain sources, module artifacts, docs and notices, zipped to
  artifacts/FlyBrain-<version>-win-x64.zip. Prints the zip's SHA-256.

  No FlyWire data, market data, learning runs, .venv or build output is ever bundled: sources are taken
  from `git ls-files`, and data/ contributes only its READMEs.

.EXAMPLE
  .\scripts\build-release.ps1                    # version from git describe
  .\scripts\build-release.ps1 -Version 0.1.0     # explicit version (a leading "v" is dropped)
  .\scripts\build-release.ps1 -DryRun            # print the plan and the file list, write nothing
#>
[CmdletBinding()]
param(
    [string]$Version,
    [string]$Runtime = "win-x64",
    [string]$Configuration = "Release",
    [string]$OutputDir,
    [switch]$DryRun
)

$ErrorActionPreference = "Stop"
Set-StrictMode -Version Latest

$Root = Split-Path -Parent $PSScriptRoot
if (-not $OutputDir) { $OutputDir = Join-Path $Root "artifacts" }

function Invoke-Git([string[]]$Arguments) {
    $output = & git -C $Root @Arguments 2>$null
    if ($LASTEXITCODE -ne 0) { throw "git $($Arguments -join ' ') failed ($LASTEXITCODE)" }
    return $output
}

# --- version -----------------------------------------------------------------------------------
if (-not $Version) { $Version = (Invoke-Git @("describe", "--tags", "--always", "--dirty") | Select-Object -First 1).Trim() }
$Version = $Version.Trim() -replace '^[vV](?=\d)', ''
if ($Version -notmatch '^[0-9A-Za-z][0-9A-Za-z.+_-]*$') { throw "Invalid version '$Version' (letters, digits, . + _ - only)." }
$Commit = (Invoke-Git @("rev-parse", "HEAD") | Select-Object -First 1).Trim()
$ZipName = "FlyBrain-$Version-$Runtime.zip"
$ZipPath = Join-Path $OutputDir $ZipName
$PublishDir = Join-Path $OutputDir "publish"
$StageDir = Join-Path $OutputDir "stage\FlyBrain"

# --- files from the repository (tracked only) --------------------------------------------------
# Each entry: repository path prefix -> destination prefix in the release folder.
$TrackedSources = @(
    @{ From = "brain_service/";          To = "brain_service/" },
    @{ From = "scripts/";                To = "scripts/" },
    @{ From = "brain/configs/";          To = "brain/configs/" },
    @{ From = "brain/requirements.txt";  To = "brain/requirements.txt" },
    @{ From = "modules/";                To = "modules/" },
    @{ From = "docs/";                   To = "docs/" },
    @{ From = "data/";                   To = "data/" },
    @{ From = "README.md";               To = "README.md" },
    @{ From = "LICENSE";                 To = "LICENSE" },
    @{ From = "release/NOTICE.txt";      To = "NOTICE.txt" },
    @{ From = "release/QUICKSTART.txt";  To = "QUICKSTART.txt" }
)
$DataPlaceholders = @("README.md", ".gitkeep")
$MaxSourceFileBytes = 20MB

$tracked = Invoke-Git @("-c", "core.quotepath=off", "ls-files")
$files = [System.Collections.Generic.List[object]]::new()
foreach ($source in $TrackedSources) {
    $matched = @($tracked | Where-Object { $_ -eq $source.From -or ($source.From.EndsWith("/") -and $_.StartsWith($source.From)) })
    if ($matched.Count -eq 0) { throw "No tracked files for $($source.From)" }
    foreach ($path in $matched) {
        $destination = $source.To + $path.Substring($source.From.Length)
        if ($source.From -eq "data/" -and (Split-Path -Leaf $path) -notin $DataPlaceholders) {
            throw "Refusing to bundle data file $path (only data READMEs are shipped)."
        }
        $full = Join-Path $Root $path
        if (-not (Test-Path -LiteralPath $full -PathType Leaf)) { continue }  # deleted in the working tree
        if ((Get-Item -LiteralPath $full -Force).Length -gt $MaxSourceFileBytes) { throw "Refusing to bundle large file $path." }
        $files.Add([pscustomobject]@{ Source = $full; Destination = $destination })
    }
}

# --- licence files from outside the repository -------------------------------------------------
$dotnetCommand = Get-Command dotnet -ErrorAction SilentlyContinue
$dotnetRoot = if ($env:DOTNET_ROOT) { $env:DOTNET_ROOT }
              elseif ($dotnetCommand) { Split-Path -Parent (Get-Item $dotnetCommand.Source).ResolvedTarget }
              else { $null }
$nugetRoot = if ($env:NUGET_PACKAGES) { $env:NUGET_PACKAGES } else { Join-Path $HOME ".nuget/packages" }
$webView2Version = ([xml](Get-Content (Join-Path $Root "src/FlyBrain.Visualization.Wpf/FlyBrain.Visualization.Wpf.csproj") -Raw)).
    SelectSingleNode("//PackageReference[@Include='Microsoft.Web.WebView2']").GetAttribute("Version")
$webView2Dir = Join-Path $nugetRoot "microsoft.web.webview2/$webView2Version"
$licenses = @(
    [pscustomobject]@{ Source = Join-Path $Root "src/FlyBrain.Visualization.Wpf/Assets/BrainViewer/vendor/three/LICENSE"; Destination = "licenses/three.js-LICENSE.txt" },
    [pscustomobject]@{ Source = if ($dotnetRoot) { Join-Path $dotnetRoot "LICENSE.txt" } else { "" }; Destination = "licenses/dotnet-LICENSE.txt" },
    [pscustomobject]@{ Source = if ($dotnetRoot) { Join-Path $dotnetRoot "ThirdPartyNotices.txt" } else { "" }; Destination = "licenses/dotnet-ThirdPartyNotices.txt" },
    [pscustomobject]@{ Source = Join-Path $webView2Dir "LICENSE.txt"; Destination = "licenses/WebView2-LICENSE.txt" },
    [pscustomobject]@{ Source = Join-Path $webView2Dir "NOTICE.txt"; Destination = "licenses/WebView2-NOTICE.txt" }
)

$publishArguments = @(
    "publish", (Join-Path $Root "src/FlyBrain.App/FlyBrain.App.csproj"),
    "-c", $Configuration, "-r", $Runtime, "--self-contained", "true",
    "-p:PublishSingleFile=true", "-p:IncludeNativeLibrariesForSelfExtract=true",
    "-p:DebugType=none", "-p:InformationalVersion=$Version", "-nodeReuse:false",
    "-o", $PublishDir
)

if ($DryRun) {
    Write-Output "FlyBrain release (dry run)"
    Write-Output "version: $Version"
    Write-Output "commit: $Commit"
    Write-Output "zip: $ZipPath"
    Write-Output "publish: dotnet $($publishArguments -join ' ')"
    Write-Output "stage: $StageDir"
    foreach ($license in $licenses) {
        $state = if ($license.Source -and (Test-Path -LiteralPath $license.Source)) { "found" } else { "MISSING (the real build fails)" }
        Write-Output "license: $($license.Destination) <- $($license.Source) [$state]"
    }
    Write-Output "files: $($files.Count) from the repository, plus FlyBrain.exe, Assets/ and VERSION.txt"
    foreach ($file in $files) { Write-Output "  + $($file.Destination)" }
    foreach ($license in $licenses) { Write-Output "  + $($license.Destination)" }
    Write-Output "  + VERSION.txt"
    exit 0
}

# --- build -------------------------------------------------------------------------------------
foreach ($license in $licenses) {
    if (-not $license.Source -or -not (Test-Path -LiteralPath $license.Source)) { throw "License file missing: $($license.Destination) <- '$($license.Source)'" }
}

foreach ($folder in @($PublishDir, (Split-Path -Parent $StageDir))) {
    if (Test-Path $folder) { Remove-Item -LiteralPath $folder -Recurse -Force }
}
New-Item -ItemType Directory -Force -Path $StageDir | Out-Null

Write-Output "Publishing FlyBrain.exe ($Runtime, self-contained, single file)..."
& dotnet @publishArguments
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed ($LASTEXITCODE)" }

Get-ChildItem -LiteralPath $PublishDir -Force | Where-Object { $_.Extension -notin @(".pdb", ".xml") } |
    ForEach-Object { Copy-Item -LiteralPath $_.FullName -Destination $StageDir -Recurse }

foreach ($file in @($files) + @($licenses)) {
    $target = Join-Path $StageDir $file.Destination
    New-Item -ItemType Directory -Force -Path (Split-Path -Parent $target) | Out-Null
    Copy-Item -LiteralPath $file.Source -Destination $target   # byte copy: recorded hashes stay valid
}

$builtUtc = [DateTime]::UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ")
[System.IO.File]::WriteAllText((Join-Path $StageDir "VERSION.txt"),
    "$Version`ncommit $Commit`nbuilt $builtUtc`nruntime $Runtime self-contained`n", [System.Text.UTF8Encoding]::new($false))

# --- verify ------------------------------------------------------------------------------------
foreach ($required in @("FlyBrain.exe", "VERSION.txt", "brain_service/server.py", "brain/requirements.txt",
                        "Assets/BrainViewer/index.html", "modules/trader/config/brain-trader.json", "NOTICE.txt", "LICENSE")) {
    if (-not (Test-Path -LiteralPath (Join-Path $StageDir $required))) { throw "Release is missing $required" }
}
$dataFiles = @(Get-ChildItem -LiteralPath (Join-Path $StageDir "data") -Recurse -File -Force | Where-Object { $_.Name -notin $DataPlaceholders })
if ($dataFiles.Count -gt 0) { throw "Release data/ holds more than READMEs: $($dataFiles[0].FullName)" }
foreach ($forbidden in @(".venv", "src", "tests", "data/flywire/derived", "data/market/binance", "data/learning")) {
    if (Test-Path -LiteralPath (Join-Path $StageDir $forbidden)) { throw "Release must not contain $forbidden" }
}

# --- zip ---------------------------------------------------------------------------------------
if (Test-Path -LiteralPath $ZipPath) { Remove-Item -LiteralPath $ZipPath -Force }
Add-Type -AssemblyName System.IO.Compression.FileSystem
[System.IO.Compression.ZipFile]::CreateFromDirectory($StageDir, $ZipPath, [System.IO.Compression.CompressionLevel]::Optimal, $true)
$hash = (Get-FileHash -Algorithm SHA256 -LiteralPath $ZipPath).Hash.ToLowerInvariant()
[System.IO.File]::WriteAllText("$ZipPath.sha256", "$hash  $ZipName`n", [System.Text.UTF8Encoding]::new($false))
$stagedBytes = (Get-ChildItem -LiteralPath $StageDir -Recurse -File -Force | Measure-Object Length -Sum).Sum
$zipBytes = (Get-Item -LiteralPath $ZipPath).Length

Write-Output ("Release folder: {0} ({1:N0} MB unpacked)" -f $StageDir, ($stagedBytes / 1MB))
Write-Output ("Zip: {0} ({1:N0} MB)" -f $ZipPath, ($zipBytes / 1MB))
Write-Output "SHA-256: $hash"
