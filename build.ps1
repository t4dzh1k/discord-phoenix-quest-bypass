param([switch]$Test)
$ErrorActionPreference = 'Stop'
Set-Location -LiteralPath $PSScriptRoot
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path -LiteralPath $compiler)) { throw '.NET Framework 4.8 is required.' }
New-Item -ItemType Directory -Path 'build','dist' -Force | Out-Null
$common = @('/nologo','/optimize+','/codepage:65001','/r:System.dll','/r:System.Core.dll','/r:System.Drawing.dll','/r:System.Windows.Forms.dll','/r:System.Web.Extensions.dll','/r:System.Net.Http.dll')
& $compiler @common '/target:winexe' '/platform:anycpu' '/out:build\GameWindow.exe' 'src\GameWindow.cs'
if ($LASTEXITCODE -ne 0) { throw 'Game window compilation failed.' }
$sources = @('src\Core.cs','src\QuestWatcher.cs','src\NativeSession.cs','src\GameCatalog.cs','src\ActivityPrivacy.cs','src\Program.cs','src\TrayApplication.cs')
& $compiler @common '/resource:build\GameWindow.exe,GameWindow.exe' '/resource:logo.png,logo.png' '/resource:working.png,working.png' '/target:winexe' '/platform:x64' '/win32manifest:src\app.manifest' '/out:dist\PhoenixQuestHelper.exe' @sources
if ($LASTEXITCODE -ne 0) { throw 'Application compilation failed. Close the old helper if it is still running.' }
if ($Test) {
    & $compiler @common '/target:exe' '/platform:x64' '/main:PhoenixQuest.Tests' '/out:build\Tests.exe' @sources 'tests\Tests.cs'
    if ($LASTEXITCODE -ne 0) { throw 'Test compilation failed.' }
    & '.\build\Tests.exe'
    if ($LASTEXITCODE -ne 0) { throw 'Tests failed.' }
    $smokeReport = Join-Path $PSScriptRoot 'build\smoke-result.txt'
    if (Test-Path -LiteralPath $smokeReport) { Remove-Item -LiteralPath $smokeReport }
    $smokeProcess = Start-Process -FilePath (Join-Path $PSScriptRoot 'dist\PhoenixQuestHelper.exe') -ArgumentList ('--smoke-test "' + $smokeReport + '"') -WindowStyle Hidden -PassThru
    if (-not $smokeProcess.WaitForExit(15000)) { $smokeProcess.Kill(); throw 'Tray smoke test timed out.' }
    if (-not (Test-Path -LiteralPath $smokeReport)) { throw 'No smoke test result.' }
    $smokeResult = Get-Content -LiteralPath $smokeReport -Raw
    Write-Output $smokeResult
    if (-not $smokeResult.StartsWith('PASS:')) { throw 'Tray smoke test failed.' }
}
Copy-Item -LiteralPath 'README.md' -Destination 'dist\README.md' -Force
Copy-Item -LiteralPath 'LICENSE' -Destination 'dist\LICENSE.txt' -Force
$hash = Get-FileHash -LiteralPath 'dist\PhoenixQuestHelper.exe' -Algorithm SHA256
[IO.File]::WriteAllText((Join-Path $PSScriptRoot 'dist\PhoenixQuestHelper.exe.sha256'), $hash.Hash.ToLowerInvariant() + '  PhoenixQuestHelper.exe' + [Environment]::NewLine)
Compress-Archive -LiteralPath 'dist\PhoenixQuestHelper.exe','dist\README.md','dist\LICENSE.txt','dist\PhoenixQuestHelper.exe.sha256' -DestinationPath 'dist\PhoenixQuestHelper-windows-x64.zip' -Force
Write-Output 'Built dist\PhoenixQuestHelper.exe (no third-party downloads or browser dependencies)'
