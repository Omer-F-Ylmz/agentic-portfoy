param([int]$Rps = 50, [int]$Seconds = 30)
$env:TRBIZ_RATE_LIMIT_PER_MINUTE = '100000'
$root = Split-Path $PSScriptRoot -Parent
$bin = Join-Path $root 'src\TrBiz.Mcp\bin\Release\net10.0'
$load = Join-Path $root 'evals\TrBiz.Load\bin\Release\net10.0\TrBiz.Load.dll'
$procs = @()
try {
    foreach ($port in 5077, 5078) {
        $procs += Start-Process -WindowStyle Hidden -PassThru -WorkingDirectory $bin -FilePath dotnet -ArgumentList 'TrBiz.Mcp.dll', '--urls', "http://127.0.0.1:$port"
    }
    Start-Sleep -Seconds 5
    & dotnet $load 'http://127.0.0.1:5077/mcp,http://127.0.0.1:5078/mcp' $Rps $Seconds (Join-Path $root 'evals\load-report.md')
    "EXIT=$LASTEXITCODE"
}
finally {
    foreach ($p in $procs) { Stop-Process -Id $p.Id -Force -ErrorAction SilentlyContinue }
}
