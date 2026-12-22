<#
Runs `claude -p` read-only on a prompt file and writes the answer to a file.
Billing: by default the logged-in Claude subscription (weekly quota); an API key in the environment is hidden from the
child process so that it is not used by accident. With -Api the run is billed to ANTHROPIC_API_KEY from the Windows user
environment instead. The key is read at run time and never written anywhere.
Only the listed tools are allowed, no MCP servers and no user settings are loaded.
Usage: powershell -File tools/claude-run.ps1 -Prompt <file> -Out <file> [-Model opus] [-Tools "Read,Grep,Glob"] [-Effort xhigh] [-Api]
#>
param(
    [Parameter(Mandatory)] [string]$Prompt,
    [Parameter(Mandatory)] [string]$Out,
    [string]$Model = 'opus',
    [string]$Tools = 'Read,Grep,Glob',
    [ValidateSet('low', 'medium', 'high', 'xhigh', 'max')] [string]$Effort = 'xhigh',
    [switch]$Api
)
Remove-Item Env:ANTHROPIC_API_KEY, Env:ANTHROPIC_AUTH_TOKEN -ErrorAction SilentlyContinue
if ($Api) {
    $key = [Environment]::GetEnvironmentVariable('ANTHROPIC_API_KEY', 'User')
    if (-not $key) { Write-Error 'ANTHROPIC_API_KEY kullanıcı ortamında yok'; exit 2 }
    $env:ANTHROPIC_API_KEY = $key
    Remove-Item Env:CLAUDE_CODE_OAUTH_TOKEN -ErrorAction SilentlyContinue
}
$utf8 = New-Object Text.UTF8Encoding($false)
[Console]::OutputEncoding = $utf8
$OutputEncoding = $utf8
$raw = Get-Content -Raw -Encoding UTF8 $Prompt |
    claude -p --model $Model --effort $Effort --allowedTools $Tools --disallowedTools 'Bash,Edit,Write,WebFetch,WebSearch' --strict-mcp-config --setting-sources project --output-format json
$exit = $LASTEXITCODE
$json = [string]($raw -join "`n")
try { $r = $json | ConvertFrom-Json } catch { [IO.File]::WriteAllText("$Out.raw", $json, $utf8); "exit=$exit cevap JSON değil, $Out.raw dosyasına yazıldı"; exit 1 }
[IO.File]::WriteAllText($Out, [string]$r.result, $utf8)
"exit=$exit billing=$(if ($Api) { 'api' } else { 'subscription' }) list_price_usd=$($r.total_cost_usd) turns=$($r.num_turns) error=$($r.is_error) subtype=$($r.subtype)"
exit $exit
