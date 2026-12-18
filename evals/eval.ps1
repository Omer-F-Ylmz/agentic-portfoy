param([string]$Cases = '')
$root = Split-Path $PSScriptRoot -Parent
$exe = Join-Path $root 'evals\TrBiz.Eval\bin\Debug\net10.0\TrBiz.Eval.dll'
if (-not $Cases) { $Cases = Join-Path $root 'evals\TrBiz.Eval\cases.jsonl' }
$report = Join-Path $root 'evals\eval-report.md'
$log = Join-Path $root 'evals\eval-run.log'
$cmd = "cmd.exe /c dotnet `"$exe`" `"$Cases`" `"$report`" > `"$log`" 2>&1"
$startup = New-CimInstance -ClassName Win32_ProcessStartup -ClientOnly -Property @{ ShowWindow = [uint16]0 }
$r = Invoke-CimMethod -ClassName Win32_Process -MethodName Create -Arguments @{ CommandLine = $cmd; CurrentDirectory = $root; ProcessStartupInformation = $startup }
"pid=$($r.ProcessId) rc=$($r.ReturnValue)"
