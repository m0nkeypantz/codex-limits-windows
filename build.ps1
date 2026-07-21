param([switch]$Portable, [switch]$Install)
$ErrorActionPreference = 'Stop'
$project = Join-Path $PSScriptRoot 'CodexLimits.Windows.csproj'
if ($Portable -or $Install) {
    $publishDirectory = Join-Path $PSScriptRoot 'bin\publish'
    dotnet publish $project -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o $publishDirectory
    if ($Install) {
        Get-Process | Where-Object {
            $_.Path -eq (Join-Path $PSScriptRoot 'Codex Limits.exe')
        } | Stop-Process
        Copy-Item -LiteralPath (Join-Path $publishDirectory 'Codex Limits.exe') -Destination (Join-Path $PSScriptRoot 'Codex Limits.exe') -Force
        New-ItemProperty -Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -Name 'Codex Limits' -Value ('"' + (Join-Path $PSScriptRoot 'Codex Limits.exe') + '" --startup') -PropertyType String -Force | Out-Null
        Write-Host "Installed: $(Join-Path $PSScriptRoot 'Codex Limits.exe')"
        Write-Host 'Windows startup entry updated.'
    }
} else {
    dotnet build $project -c Release
}
