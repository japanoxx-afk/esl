param([string]$OutputDirectory='')
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot -Parent
$out=if($OutputDirectory){[IO.Path]::GetFullPath($OutputDirectory)}else{Join-Path $root 'dist'}
New-Item -ItemType Directory -Force $out | Out-Null
& cmd /c "`"$root\native\build.cmd`" `"$out`""
if($LASTEXITCODE -ne 0 -or -not (Test-Path "$out\esl_menu.dll")){throw 'Native build failed'}
$csc=Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe'
$sources=Get-ChildItem (Join-Path $root 'src') -Filter *.cs | ForEach-Object FullName
& $csc /nologo /target:winexe /platform:x86 /optimize+ /codepage:65001 `
  /reference:System.Windows.Forms.dll /reference:System.Drawing.dll /reference:System.Web.Extensions.dll `
  /reference:System.Net.Http.dll /reference:Microsoft.VisualBasic.dll /resource:"$out\esl_menu.dll,Esl.MenuHook" /resource:"$root\PATCHNOTES.md,Esl.PatchNotes" `
  /out:"$out\ESLLauncher.exe" $sources
if($LASTEXITCODE -ne 0){throw 'Compile failed'}
$hash=(Get-FileHash "$out\ESLLauncher.exe" -Algorithm SHA256).Hash.ToLowerInvariant()
"$hash  ESLLauncher.exe" | Set-Content "$out\ESLLauncher.exe.sha256" -Encoding ascii
$version=[regex]::Match((Get-Content "$root\src\AppInfo.cs" -Raw),'Version="([^"]+)"').Groups[1].Value
Write-Host "Built ESLLauncher $version -> $out ($hash)"
