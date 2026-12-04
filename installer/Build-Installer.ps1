param(
    [string]$OutputDirectory = (Join-Path (Split-Path $PSScriptRoot -Parent) '..\entregas\Portal_NFSe_Local_Instalador')
)
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path $PSScriptRoot -Parent
$stageRoot = Join-Path $env:TEMP ('PortalNfseBuild-' + [guid]::NewGuid().ToString('N'))
$publish = Join-Path $stageRoot 'publish'
$archive = Join-Path $stageRoot 'PortalNfsePayload.zip'
$setupPath = Join-Path $OutputDirectory 'Instalar_Portal_NFSe.exe'
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$source = Join-Path $PSScriptRoot 'Installer.cs'
$icon = Join-Path $PSScriptRoot 'PortalNfse.ico'

try {
    if (-not (Test-Path -LiteralPath $icon)) { & (Join-Path $PSScriptRoot 'Create-AppIcon.ps1') }
    New-Item -ItemType Directory -Path $OutputDirectory -Force | Out-Null
    & dotnet publish (Join-Path $projectRoot 'NfsePainel.csproj') -c Release -r win-x64 --self-contained true -o $publish
    if ($LASTEXITCODE -ne 0) { throw 'A publicação autônoma do painel falhou.' }
    if (-not (Test-Path -LiteralPath (Join-Path $publish 'NfsePainel.exe'))) { throw 'O executável do painel não foi publicado.' }
    if (-not (Test-Path -LiteralPath (Join-Path $publish 'wwwroot\index.html'))) { throw 'A interface HTML não foi publicada.' }
    Compress-Archive -Path (Join-Path $publish '*') -DestinationPath $archive -CompressionLevel Optimal

    $uninstaller = Join-Path $stageRoot 'Uninstall.exe'
    & $csc /nologo /target:winexe /define:UNINSTALLER "/out:$uninstaller" "/win32icon:$icon" /reference:System.Windows.Forms.dll /reference:System.Drawing.dll $source
    if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath $uninstaller)) { throw 'Não foi possível compilar o módulo de desinstalação.' }

    & $csc /nologo /target:winexe "/out:$setupPath" "/win32icon:$icon" /reference:System.Windows.Forms.dll /reference:System.Drawing.dll /reference:System.IO.Compression.dll /reference:System.IO.Compression.FileSystem.dll "/resource:$archive,PortalNfsePayload.zip" "/resource:$uninstaller,PortalNfseUninstaller.exe" $source
    if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath $setupPath)) { throw 'Não foi possível compilar o instalador.' }
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'README.txt') -Destination (Join-Path $OutputDirectory 'LEIA-ME.txt') -Force
    $hash = (Get-FileHash -LiteralPath $setupPath -Algorithm SHA256).Hash
    $sizeMb = [math]::Round((Get-Item -LiteralPath $setupPath).Length / 1MB, 1)
    Write-Output "Instalador: $setupPath ($sizeMb MB)"
    Write-Output "SHA256: $hash"
}
finally {
    if (Test-Path -LiteralPath $stageRoot) { Remove-Item -LiteralPath $stageRoot -Recurse -Force }
}
