# Run only against an isolated, loopback-only Mihomo instance.
[CmdletBinding()]
param([string]$Kernel = $env:MYVPN_MIHOMO)
$ErrorActionPreference = 'Stop'
if (!$Kernel) { $Kernel = Join-Path $env:ProgramFiles 'Clash Verge\verge-mihomo.exe' }
$Kernel = (Resolve-Path -LiteralPath $Kernel).Path
$root = Split-Path -Parent $PSScriptRoot
$dll = Join-Path $root 'src\bin\Release\net6.0-windows\win-x64\MyVPN.dll'
if (!(Test-Path -LiteralPath $dll)) { throw 'Build the project in Release mode first.' }
if (Get-NetTCPConnection -State Listen -LocalPort 27671 -ErrorAction SilentlyContinue) {
    throw 'Port 27671 is busy.'
}
$lab = Join-Path ([IO.Path]::GetTempPath()) ('MyVPN-lab-' + [guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory((Join-Path $lab 'profiles')) | Out-Null
foreach ($file in 'clash-verge.yaml', 'profiles.yaml', 'myvpn.sandbox') {
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot $file) -Destination $lab
}
$previousKernel = $env:MYVPN_MIHOMO
$previousLab = $env:MYVPN_TEST_DIR
$previousBrowserTest = $env:MYVPN_BROWSER_TEST
$server = $null
try {
    $env:MYVPN_MIHOMO = $Kernel
    $env:MYVPN_TEST_DIR = $lab
    $env:MYVPN_BROWSER_TEST = '0'
    $cfg = Join-Path $lab 'clash-verge.yaml'
    $arguments = @('-d', ('"' + $lab + '"'), '-f', ('"' + $cfg + '"'), '-ext-ctl-pipe', '\\.\pipe\myvpn-test-260129')
    $server = Start-Process -FilePath $Kernel -ArgumentList $arguments -WindowStyle Hidden -PassThru
    for ($i = 0; $i -lt 30; $i++) {
        if ($server.HasExited) { throw 'The test kernel stopped unexpectedly.' }
        $listener = Get-NetTCPConnection -State Listen -LocalPort 27671 -OwningProcess $server.Id -ErrorAction SilentlyContinue
        if ($listener) { break }
        Start-Sleep -Milliseconds 200
    }
    if (!$listener -or $listener.LocalAddress -ne '127.0.0.1') { throw 'Expected a loopback-only test listener.' }
    $log = Join-Path $lab 'result.log'
    dotnet $dll --sandbox $log
    $exit = $LASTEXITCODE
    Get-Content -LiteralPath $log -Encoding UTF8
    if ($exit -ne 0) { throw "Sandbox failed with code $exit." }
} finally {
    if ($server -and !$server.HasExited) { Stop-Process -InputObject $server }
    $env:MYVPN_MIHOMO = $previousKernel
    $env:MYVPN_TEST_DIR = $previousLab
    $env:MYVPN_BROWSER_TEST = $previousBrowserTest
    Write-Output "Test directory: $lab"
}
