<#
.SYNOPSIS
  Builds the installer and the portable archive of MarkText Revive into artifacts/.
.EXAMPLE
  pwsh packaging/windows/build.ps1 -Arch x64
#>
param(
  [ValidateSet('x64', 'arm64')] [string] $Arch = 'x64',
  [string] $Version = '',
  [switch] $SkipInstaller
)
$ErrorActionPreference = 'Stop'
$root = Resolve-Path (Join-Path $PSScriptRoot '../..')
$artifacts = Join-Path $root 'artifacts'
$app = Join-Path $artifacts "app-$Arch"
if (-not $Version) { $Version = ([xml](Get-Content (Join-Path $root 'Directory.Build.props'))).Project.PropertyGroup.Version }
if (Test-Path $app) { Remove-Item $app -Recurse -Force }

dotnet publish (Join-Path $root 'src/MarkText.Revive/MarkText.Revive.csproj') -c Release -r "win-$Arch" --self-contained true `
  -p:PublishSingleFile=true -p:PublishReadyToRun=true -p:DebugType=none -p:Version=$Version -o $app
if ($LASTEXITCODE -ne 0) { throw 'dotnet publish failed' }

# Portable: the folder next to the program keeps settings and recovery files together with it.
$portable = Join-Path $artifacts "portable-$Arch"
if (Test-Path $portable) { Remove-Item $portable -Recurse -Force }
$inner = Join-Path $portable 'MarkText Revive'
New-Item -ItemType Directory -Path (Join-Path $inner 'marktext-user-data') -Force | Out-Null
Copy-Item (Join-Path $app '*') $inner -Recurse
Set-Content (Join-Path $inner 'marktext-user-data/README.txt') "MarkText Revive keeps its settings here. Delete this folder to use %APPDATA%\MarkText Revive instead."
$zip = Join-Path $artifacts "MarkText-Revive-Portable-$Arch.zip"
if (Test-Path $zip) { Remove-Item $zip }
Compress-Archive -Path $inner -DestinationPath $zip -CompressionLevel Optimal
Remove-Item $portable -Recurse -Force
Write-Host "Portable: $zip ($([math]::Round((Get-Item $zip).Length / 1MB, 1)) MB)"
if ($SkipInstaller) { return }

# The uninstaller removes exactly the files that were installed, never a whole folder, so it needs their list.
$lists = Join-Path $artifacts "nsis-$Arch"
New-Item -ItemType Directory -Path $lists -Force | Out-Null
$install = [System.Collections.Generic.List[string]]::new()
$uninstall = [System.Collections.Generic.List[string]]::new()
$folders = [System.Collections.Generic.HashSet[string]]::new()
$last = $null
foreach ($file in Get-ChildItem $app -Recurse -File | Sort-Object DirectoryName, Name) {
  $relative = [System.IO.Path]::GetRelativePath($app, $file.FullName).Replace('/', '\')
  $folder = [System.IO.Path]::GetDirectoryName($relative.Replace('\', [System.IO.Path]::DirectorySeparatorChar)).Replace('/', '\')
  if ($folder -ne $last) {
    $install.Add("SetOutPath `"`$INSTDIR$(if ($folder) { "\$folder" })`"")
    $last = $folder
  }
  $install.Add("File `"$($file.FullName)`"")
  $uninstall.Add("Delete `"`$INSTDIR\$relative`"")
  for ($f = $folder; $f; $f = if ($f.Contains('\')) { $f.Substring(0, $f.LastIndexOf('\')) } else { '' }) { [void]$folders.Add($f) }
}
foreach ($folder in $folders | Sort-Object Length -Descending) { $uninstall.Add("RMDir `"`$INSTDIR\$folder`"") }
Set-Content (Join-Path $lists 'install.nsh') $install -Encoding utf8BOM
Set-Content (Join-Path $lists 'uninstall.nsh') $uninstall -Encoding utf8BOM

$makensis = (Get-Command makensis -ErrorAction SilentlyContinue)?.Source
if (-not $makensis) { $makensis = Join-Path ${env:ProgramFiles(x86)} 'NSIS/makensis.exe' }
$output = Join-Path $artifacts "MarkText-Revive-Setup-$Arch.exe"
$script = Join-Path $PSScriptRoot 'installer.nsi'
$options = @("-V2", "-DVERSION=$Version", "-DARCH=$Arch", "-DFILES=$lists", "-DOUTPUT=$output")
if ($IsWindows) { $options = $options | ForEach-Object { $_ -replace '^-', '/' } }
& $makensis @options $script
if ($LASTEXITCODE -ne 0) { throw 'makensis failed' }
Write-Host "Installer: $output ($([math]::Round((Get-Item $output).Length / 1MB, 1)) MB)"
