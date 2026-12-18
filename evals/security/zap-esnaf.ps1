param([switch]$Detach)
$here = $PSScriptRoot
$root = Split-Path (Split-Path $here -Parent) -Parent
if ($Detach) {
    $self = Join-Path $here 'zap-esnaf.ps1'
    $cmd = "powershell.exe -NoProfile -ExecutionPolicy Bypass -File `"$self`""
    $startup = New-CimInstance -ClassName Win32_ProcessStartup -ClientOnly -Property @{ ShowWindow = [uint16]0 }
    $r = Invoke-CimMethod -ClassName Win32_Process -MethodName Create -Arguments @{ CommandLine = $cmd; CurrentDirectory = $root; ProcessStartupInformation = $startup }
    "pid=$($r.ProcessId) rc=$($r.ReturnValue)"
    return
}
$log = Join-Path $here 'zap-esnaf-run.log'
$zapHome = Join-Path (Split-Path $root -Parent) 'araclar\zap'
$java = 'C:\Program Files\Amazon Corretto\jdk21.0.13_0\bin\java.exe'
$jar = Join-Path $zapHome 'ZAP_2.17.1\zap-2.17.1.jar'
$work = Join-Path $zapHome 'calisma-esnaf'
$plan = Join-Path $here 'zap-esnaf-plan.runtime.yaml'
(Get-Content (Join-Path $here 'zap-esnaf-plan.yaml') -Raw).Replace('REPORT_DIR', ($here -replace '\\', '/')) | Set-Content -Encoding UTF8 $plan
$data = Join-Path $env:TEMP ('esnaf-zap-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Force -Path $data | Out-Null
$env:ESNAF_DB = Join-Path $data 'esnaf.db'
$env:ESNAF_KNOWLEDGE_DB = Join-Path $data 'knowledge.db'
$env:ESNAF_SEED_DOCS = Join-Path $root 'samples\demo-kuafor'
$env:ESNAF_LLM = 'offline'
$env:ESNAF_CHAT_PER_MINUTE = '100000'
$env:ASPNETCORE_ENVIRONMENT = 'Production'
$web = Join-Path $root 'src\Esnaf.Web'
$dll = Join-Path $web 'bin\Release\net10.0\Esnaf.Web.dll'
$srv = Start-Process -WindowStyle Hidden -PassThru -WorkingDirectory $web -FilePath dotnet -ArgumentList "`"$dll`"", '--urls', 'http://127.0.0.1:5091'
try {
    Start-Sleep -Seconds 25
    "start $(Get-Date -Format s)" | Set-Content $log
    & $java -Xmx1g -jar $jar -cmd -dir $work -autorun $plan *>> $log
    "end $(Get-Date -Format s) exit=$LASTEXITCODE" | Add-Content $log
}
finally {
    Stop-Process -Id $srv.Id -Force -ErrorAction SilentlyContinue
    Remove-Item $plan -ErrorAction SilentlyContinue
    Remove-Item $data -Recurse -Force -ErrorAction SilentlyContinue
}
