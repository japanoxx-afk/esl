param([string]$OutputDirectory='')
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot -Parent
$out=if($OutputDirectory){[IO.Path]::GetFullPath($OutputDirectory)}else{Join-Path $root 'dist'}
New-Item -ItemType Directory -Force $out | Out-Null
& cmd /c "`"$root\native\build.cmd`" `"$out`""
if($LASTEXITCODE -ne 0 -or -not (Test-Path "$out\esl_menu.dll")){throw 'Native build failed'}
$csc=Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe'
$sources=@(Get-ChildItem (Join-Path $root 'src') -Filter *.cs | ForEach-Object FullName)
# 전적 사이트 업로드 키 (rtsarena 스택의 ARENA_UPLOAD_TOKEN 과 같은 값). 저장소에는 넣지 않습니다:
# $env:ARENA_UPLOAD_TOKEN (GitHub Secret) 또는 이 폴더 옆의 arena-token.txt(.gitignore) 에서 읽습니다.
$arenaToken=$env:ARENA_UPLOAD_TOKEN
$arenaTokenFile=Join-Path $root 'arena-token.txt'
if(-not $arenaToken -and (Test-Path -LiteralPath $arenaTokenFile)){$arenaToken=(Get-Content -LiteralPath $arenaTokenFile -Raw).Trim()}
if(-not $arenaToken){Write-Warning 'ARENA_UPLOAD_TOKEN / arena-token.txt 없음: 전적 사이트가 리플레이 업로드를 거절(401)할 수 있습니다.'}
$obj=Join-Path $root 'obj'; New-Item -ItemType Directory -Force $obj | Out-Null
$secretFile=Join-Path $obj 'ArenaSecret.cs'
$escaped=($arenaToken -replace '\\','\\' -replace '"','\"')
Set-Content -LiteralPath $secretFile -Encoding UTF8 -Value ('namespace Esl { static class ArenaSecret { internal const string Token="'+$escaped+'"; } }')
$sources+=$secretFile
& $csc /nologo /target:winexe /platform:x86 /optimize+ /codepage:65001 `
  /reference:System.Windows.Forms.dll /reference:System.Drawing.dll /reference:System.Web.Extensions.dll `
  /reference:System.Net.Http.dll /reference:Microsoft.VisualBasic.dll /resource:"$out\esl_menu.dll,Esl.MenuHook" /resource:"$root\PATCHNOTES.md,Esl.PatchNotes" `
  /out:"$out\ESLLauncher.exe" $sources
if($LASTEXITCODE -ne 0){throw 'Compile failed'}
$hash=(Get-FileHash "$out\ESLLauncher.exe" -Algorithm SHA256).Hash.ToLowerInvariant()
"$hash  ESLLauncher.exe" | Set-Content "$out\ESLLauncher.exe.sha256" -Encoding ascii
$version=[regex]::Match((Get-Content "$root\src\AppInfo.cs" -Raw),'Version="([^"]+)"').Groups[1].Value
Write-Host "Built ESLLauncher $version -> $out ($hash)"
