param([string]$OutputDirectory='')
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot -Parent
$out=if($OutputDirectory){[IO.Path]::GetFullPath($OutputDirectory)}else{Join-Path $root 'dist'}
New-Item -ItemType Directory -Force $out | Out-Null
& cmd /c "`"$root\native\build.cmd`" `"$out`""
if($LASTEXITCODE -ne 0 -or -not (Test-Path "$out\esl_menu.dll")){throw 'Native build failed'}
$csc=Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe'
$sources=@(Get-ChildItem (Join-Path $root 'src') -Filter *.cs | ForEach-Object FullName)
# RTS ARENA replay upload key (same value as the rtsarena stack's ARENA_UPLOAD_TOKEN). Never committed:
# read from $env:ARENA_UPLOAD_TOKEN (GitHub Secret) or the git-ignored arena-token.txt in the repository root.
# (ASCII only: Windows PowerShell 5.1 reads this BOM-less file as ANSI.)
$arenaToken=$env:ARENA_UPLOAD_TOKEN
$arenaTokenFile=Join-Path $root 'arena-token.txt'
if(-not $arenaToken -and (Test-Path -LiteralPath $arenaTokenFile)){$arenaToken=(Get-Content -LiteralPath $arenaTokenFile -Raw).Trim()}
if(-not $arenaToken){Write-Warning 'ARENA_UPLOAD_TOKEN / arena-token.txt not found: the site will reject replay uploads (401).'}
$obj=Join-Path $root 'obj'; New-Item -ItemType Directory -Force $obj | Out-Null
$secretFile=Join-Path $obj 'ArenaSecret.cs'
$escaped=($arenaToken -replace '\\','\\' -replace '"','\"')
Set-Content -LiteralPath $secretFile -Encoding UTF8 -Value ('namespace Esl { static class ArenaSecret { internal const string Token="'+$escaped+'"; } }')
$sources+=$secretFile
& $csc /nologo /target:winexe /platform:x86 /optimize+ /codepage:65001 /win32icon:"$root\assets\launcher.ico" `
  /reference:System.Windows.Forms.dll /reference:System.Drawing.dll /reference:System.Web.Extensions.dll `
  /reference:System.Net.Http.dll /reference:System.IO.Compression.dll /reference:System.Management.dll /reference:Microsoft.VisualBasic.dll /resource:"$out\esl_menu.dll,Esl.MenuHook" /resource:"$root\PATCHNOTES.md,Esl.PatchNotes" /resource:"$root\assets\launcher.ico,Esl.LauncherIcon" `
  /out:"$out\ESLLauncher.exe" $sources
if($LASTEXITCODE -ne 0){throw 'Compile failed'}
$hash=(Get-FileHash "$out\ESLLauncher.exe" -Algorithm SHA256).Hash.ToLowerInvariant()
"$hash  ESLLauncher.exe" | Set-Content "$out\ESLLauncher.exe.sha256" -Encoding ascii
$version=[regex]::Match((Get-Content "$root\src\AppInfo.cs" -Raw),'Version="([^"]+)"').Groups[1].Value
Write-Host "Built ESLLauncher $version -> $out ($hash)"
