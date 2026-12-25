# 만든 앱이 켜지는지 본다 — 창 제목이 나올 때까지 기다린 뒤 화면을 찍는다. 꺼지거나 창이 없으면 실패.
#   사용: tools/packaging/check-starts.ps1 -Exe <실행 파일> -Shot <그림.png>
param([Parameter(Mandatory)][string]$Exe, [Parameter(Mandatory)][string]$Shot)
$ErrorActionPreference = 'Stop'
New-Item -ItemType Directory -Force (Split-Path $Shot) | Out-Null
$app = Start-Process -FilePath $Exe -PassThru
for ($i = 0; $i -lt 60 -and -not $app.HasExited -and -not $app.MainWindowTitle; $i++) { Start-Sleep 1; $app.Refresh() }
Start-Sleep 8 # 첫 화면이 그려지고, 켜진 직후의 오류로 꺼지는 것까지
$app.Refresh()

Add-Type -AssemblyName System.Windows.Forms, System.Drawing
$screen = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds
$image = New-Object System.Drawing.Bitmap $screen.Width, $screen.Height
[System.Drawing.Graphics]::FromImage($image).CopyFromScreen($screen.Location, [System.Drawing.Point]::Empty, $screen.Size)
$image.Save((Join-Path (Get-Location) $Shot))

if ($app.HasExited) { throw "$Exe 가 켜지다 꺼졌습니다(종료 코드 $($app.ExitCode))" }
if (-not $app.MainWindowTitle) { $app.Kill(); throw "$Exe 의 창이 뜨지 않았습니다" }
Write-Host "켜짐: $($app.MainWindowTitle)"
$app.Kill()
