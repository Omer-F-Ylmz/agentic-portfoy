param([string]$Only = '')
$root = Split-Path $PSScriptRoot -Parent
$exe = Join-Path $root 'evals\Esnaf.Eval\bin\Release\net10.0\Esnaf.Eval.dll'
$log = Join-Path $root 'evals\esnaf-eval-run.log'
$cmd = "cmd.exe /c dotnet `"$exe`" $Only > `"$log`" 2>&1"
$startup = New-CimInstance -ClassName Win32_ProcessStartup -ClientOnly -Property @{ ShowWindow = [uint16]0 }
$r = Invoke-CimMethod -ClassName Win32_Process -MethodName Create -Arguments @{ CommandLine = $cmd; CurrentDirectory = $root; ProcessStartupInformation = $startup }
"pid=$($r.ProcessId) rc=$($r.ReturnValue)"
