param(
    [string]$Configuration = "Release",
    [string]$Runtime = "win-x64"
)

$ErrorActionPreference = "Stop"
$repoRoot = Split-Path -Parent $PSScriptRoot
$project = Join-Path $repoRoot "src/MCBench.App/MCBench.App.csproj"
$output = Join-Path $repoRoot "artifacts/portable"

if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    throw ".NET 10 SDK was not found. Install the .NET 10 SDK and retry."
}

if (Test-Path $output) {
    Remove-Item $output -Recurse -Force
}
New-Item -ItemType Directory -Path $output -Force | Out-Null

dotnet publish $project --configuration $Configuration --runtime $Runtime --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true --output $output

if ($LASTEXITCODE -ne 0) {
    throw "dotnet publish failed with exit code $LASTEXITCODE."
}

@("Data/Tools/Prism", "Data/PrismData", "Data/Java", "Data/Plans", "Data/Modules", "Data/Results", "Data/Cache", "Data/Logs", "Data/Database") |
    ForEach-Object {
        New-Item -ItemType Directory -Path (Join-Path $output $_) -Force | Out-Null
    }

Copy-Item (Join-Path $repoRoot "README.md") (Join-Path $output "README.txt") -Force

$executable = Join-Path $output "MCBench.exe"
if (Test-Path $executable) {
    $sha256 = (Get-FileHash -LiteralPath $executable -Algorithm SHA256).Hash.ToLowerInvariant()
    "$sha256  MCBench.exe" | Set-Content -LiteralPath (Join-Path $output "SHA256SUMS.txt") -Encoding ascii
}

Write-Host "Portable app published to: $output"
Write-Host "SHA256SUMS.txt contains the SHA-256 digest for MCBench.exe."
Write-Host "Place the official Prism Launcher portable files in Data/Tools/Prism, then select PrismLauncher.exe in MCBench."
