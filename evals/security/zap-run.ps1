param([switch]$Detach)
$here = $PSScriptRoot
$root = Split-Path (Split-Path $here -Parent) -Parent
if ($Detach) {
    $self = Join-Path $here 'zap-run.ps1'
    $cmd = "powershell.exe -NoProfile -ExecutionPolicy Bypass -File `"$self`""
    $startup = New-CimInstance -ClassName Win32_ProcessStartup -ClientOnly -Property @{ ShowWindow = [uint16]0 }
    $r = Invoke-CimMethod -ClassName Win32_Process -MethodName Create -Arguments @{ CommandLine = $cmd; CurrentDirectory = $root; ProcessStartupInformation = $startup }
    "pid=$($r.ProcessId) rc=$($r.ReturnValue)"
    return
}
$log = Join-Path $here 'zap-run.log'
$zapHome = Join-Path (Split-Path $root -Parent) 'araclar\zap'
$java = 'C:\Program Files\Amazon Corretto\jdk21.0.13_0\bin\java.exe'
$jar = Join-Path $zapHome 'ZAP_2.17.1\zap-2.17.1.jar'
$work = Join-Path $zapHome 'calisma-trbiz'
$plan = Join-Path $here 'zap-plan.runtime.yaml'
(Get-Content (Join-Path $here 'zap-plan.yaml') -Raw).Replace('REPORT_DIR', ($here -replace '\\', '/')) | Set-Content -Encoding UTF8 $plan
$env:TRBIZ_RATE_LIMIT_PER_MINUTE = '1000000'
$bin = Join-Path $root 'src\TrBiz.Mcp\bin\Release\net10.0'
$srv = Start-Process -WindowStyle Hidden -PassThru -WorkingDirectory $bin -FilePath dotnet -ArgumentList 'TrBiz.Mcp.dll', '--urls', 'http://127.0.0.1:5079'
try {
    Start-Sleep -Seconds 5
    "start $(Get-Date -Format s)" | Set-Content $log
    & $java -Xmx1g -jar $jar -cmd -dir $work -autorun $plan *>> $log
    "end $(Get-Date -Format s) exit=$LASTEXITCODE" | Add-Content $log
}
finally {
    Stop-Process -Id $srv.Id -Force -ErrorAction SilentlyContinue
    Remove-Item $plan -ErrorAction SilentlyContinue
}
