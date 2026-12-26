param([switch]$RunTests)
$ErrorActionPreference = 'Stop'
$project = Join-Path $PSScriptRoot 'src\KeyboardCommander\KeyboardCommander.csproj'
$out = Join-Path $PSScriptRoot 'outputs\KeyboardCommander-1.0.0-release'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
dotnet build $project -c Debug --nologo
if ($LASTEXITCODE) { throw 'Не удалось собрать Debug.' }
if ($RunTests) {
 $tests = Join-Path $PSScriptRoot 'tests\KeyboardCommander.Tests\KeyboardCommander.Tests.csproj'
 $testData = Join-Path $PSScriptRoot ('work\tests-' + [guid]::NewGuid().ToString('N'))
 dotnet run --project $tests -c Debug -- $testData
 if ($LASTEXITCODE) { throw 'Тесты завершились с ошибкой.' }
}
dotnet publish $project -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:PublishTrimmed=false -o $out --nologo
if ($LASTEXITCODE) { throw 'Не удалось собрать автономный Release.' }
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'README.md'),(Join-Path $PSScriptRoot 'LICENSE') -Destination $out -Force
$packages = if ($env:NUGET_PACKAGES) { $env:NUGET_PACKAGES } else { Join-Path $env:USERPROFILE '.nuget\packages' }
$notices = foreach ($pack in @('microsoft.netcore.app.runtime.win-x64','microsoft.windowsdesktop.app.runtime.win-x64')) {
 $packRoot = Join-Path $packages $pack
 if (Test-Path -LiteralPath $packRoot) {
  $version = Get-ChildItem -LiteralPath $packRoot -Directory | Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1
  foreach ($name in @('LICENSE','LICENSE.TXT','THIRD-PARTY-NOTICES.TXT')) {
   $file = Join-Path $version.FullName $name
   if (Test-Path -LiteralPath $file) { "`n--- $pack / $name ---`n"; [IO.File]::ReadAllText($file) }
  }
 }
}
if ($notices) { $notices | Set-Content -LiteralPath (Join-Path $out 'THIRD-PARTY-NOTICES.txt') -Encoding UTF8 }
Get-ChildItem -LiteralPath $out -File | Where-Object Name -ne 'SHA256SUMS.txt' | ForEach-Object { '{0}  {1}' -f (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant(), $_.Name } | Set-Content -LiteralPath (Join-Path $out 'SHA256SUMS.txt') -Encoding ascii
Write-Output "Готово: $out"
