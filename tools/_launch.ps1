param([string]$Log, [string]$Command)
$bat = Join-Path $PSScriptRoot ("_job-" + $Log + ".cmd")
"@echo off`r`ncd /d `"%~dp0..`"`r`n$Command > `"tools\$Log`" 2>&1`r`necho EXIT %ERRORLEVEL% >> `"tools\$Log`"`r`n" | Set-Content -Path $bat -Encoding Default
$startup = New-CimInstance -ClassName Win32_ProcessStartup -ClientOnly -Property @{ ShowWindow = [uint16]0 }
$r = Invoke-CimMethod -ClassName Win32_Process -MethodName Create -Arguments @{
    CommandLine = "cmd /c `"$bat`""
    ProcessStartupInformation = $startup
}
"pid $($r.ProcessId) rv $($r.ReturnValue)"
