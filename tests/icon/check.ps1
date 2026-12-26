# Checks that a built ESLLauncher.exe carries assets/launcher.ico: as the file icon, as the embedded
# resource (AppInfo.LoadIcon) and on the running launcher window.
# Run with 32-bit Windows PowerShell, because the launcher is an x86 assembly. ASCII only, like scripts/build.ps1.
param([string]$Exe='')
$ErrorActionPreference='Stop'
$root=Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
if(-not $Exe){$Exe=Join-Path $root 'dist\ESLLauncher.exe'}
$ico=Join-Path $root 'assets\launcher.ico'
Add-Type -AssemblyName System.Drawing
Add-Type -Namespace Native -Name User -MemberDefinition '[DllImport("user32.dll")] public static extern IntPtr SendMessage(IntPtr h,int m,IntPtr w,IntPtr l);'

function Compare-Icon($name,$actual) {
  if($null -eq $actual){throw "$name : no icon"}
  $a=$actual.ToBitmap(); $e=(New-Object Drawing.Icon($ico,$a.Width,$a.Height)).ToBitmap()
  if($e.Width -ne $a.Width){throw "$name : launcher.ico has no $($a.Width)px image"}
  $sum=0; $n=0
  for($y=0;$y -lt $a.Height;$y++){for($x=0;$x -lt $a.Width;$x++){
    $p=$a.GetPixel($x,$y); $q=$e.GetPixel($x,$y)
    if($q.A -lt 250){continue}   # edges are blended differently by GDI
    $sum+=[Math]::Abs($p.R-$q.R)+[Math]::Abs($p.G-$q.G)+[Math]::Abs($p.B-$q.B); $n+=3
  }}
  $diff=$sum/$n
  if($diff -gt 4){throw "$name : differs from launcher.ico (mean $diff)"}
  Write-Host "OK $name $($a.Width)px (mean difference $([Math]::Round($diff,2)))"
}

Compare-Icon 'exe file' ([Drawing.Icon]::ExtractAssociatedIcon($Exe))
$load=[Reflection.Assembly]::LoadFile($Exe).GetType('Esl.AppInfo').GetMethod('LoadIcon')
Compare-Icon 'embedded' ($load.Invoke($null,@($null)))
Compare-Icon 'tray size' ($load.Invoke($null,@([Drawing.Size](New-Object Drawing.Size(16,16)))))

$p=Start-Process $Exe -PassThru
try {
  for($i=0;$i -lt 60 -and $p.MainWindowHandle -eq [IntPtr]::Zero;$i++){Start-Sleep -Milliseconds 500; $p.Refresh(); if($p.HasExited){throw 'launcher exited'}}
  if($p.MainWindowHandle -eq [IntPtr]::Zero){throw 'launcher window did not open'}
  foreach($k in 0,1){   # ICON_SMALL (title bar), ICON_BIG (taskbar)
    $h=[Native.User]::SendMessage($p.MainWindowHandle,0x7F,[IntPtr]$k,[IntPtr]::Zero)
    if($h -eq [IntPtr]::Zero){throw "window icon $k is missing"}
    Compare-Icon "window icon $k" ([Drawing.Icon]::FromHandle($h))
  }
} finally { if(-not $p.HasExited){$p.Kill()} }
