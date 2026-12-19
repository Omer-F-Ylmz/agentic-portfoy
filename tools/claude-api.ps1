<#
Runs `claude -p` billed to the Claude Console API credit (ANTHROPIC_API_KEY from the Windows user environment),
not to the interactive subscription. The key is read at run time and never written anywhere.
Usage: powershell -File tools/claude-api.ps1 -Prompt <file> -Out <file> [-Model opus] [-Tools "Read,Grep,Glob"]
#>
param(
    [Parameter(Mandatory)] [string]$Prompt,
    [Parameter(Mandatory)] [string]$Out,
    [string]$Model = 'opus',
    [string]$Tools = 'Read,Grep,Glob'
)
$key = [Environment]::GetEnvironmentVariable('ANTHROPIC_API_KEY', 'User')
if (-not $key) { Write-Error 'ANTHROPIC_API_KEY kullanıcı ortamında yok'; exit 2 }
$env:ANTHROPIC_API_KEY = $key
Remove-Item Env:CLAUDE_CODE_OAUTH_TOKEN -ErrorAction SilentlyContinue
$json = Get-Content -Raw -Encoding UTF8 $Prompt | claude -p --model $Model --allowedTools $Tools --output-format json
$exit = $LASTEXITCODE
$r = $json | ConvertFrom-Json
[IO.File]::WriteAllText($Out, [string]$r.result, (New-Object Text.UTF8Encoding($false)))
"exit=$exit cost_usd=$($r.total_cost_usd) turns=$($r.num_turns) error=$($r.is_error) subtype=$($r.subtype) cred_expiry=$($r.credential_expires_at)"
