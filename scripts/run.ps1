# Builds ClaudeSync if the installed copy is stale, then runs it. Must work on Windows PowerShell 5.1.
# Usage: run.ps1 <verb> [args]          run and wait
#        run.ps1 -Detached <verb>       start hidden and return at once
param([switch]$Detached, [Parameter(ValueFromRemainingArguments = $true)][string[]]$Rest)

try {
    [Console]::OutputEncoding = [System.Text.Encoding]::UTF8
    $claude = if ($env:CLAUDE_CONFIG_DIR) { $env:CLAUDE_CONFIG_DIR } else { Join-Path $env:USERPROFILE '.claude' }
    $home2 = Join-Path $claude 'claude-sync'
    $bin = Join-Path $home2 'bin'
    $dll = Join-Path $bin 'ClaudeSync.dll'
    $stamp = Join-Path $bin 'version.txt'
    New-Item -ItemType Directory -Force -Path $home2 | Out-Null

    # Only hooks pipe JSON to stdin; reading it elsewhere could block forever.
    if (($Detached -or $Rest[0] -eq 'hook') -and [Console]::IsInputRedirected) {
        $id = ([Console]::In.ReadToEnd() | ConvertFrom-Json).session_id
        if ($id) { $Rest += '--current', $id }
    }

    $root = Split-Path $PSScriptRoot -Parent
    $version = (Get-Content -Raw (Join-Path $root '.claude-plugin\plugin.json') | ConvertFrom-Json).version
    if (-not (Test-Path $dll) -or (Get-Content -Raw -ErrorAction SilentlyContinue $stamp) -ne $version) {
        # Build output must not reach stdout: a SessionStart hook's stdout goes into Claude's context.
        & dotnet publish (Join-Path $root 'src\ClaudeSync') -c Release -o $bin --nologo *> (Join-Path $home2 'build.log')
        if ($LASTEXITCODE -ne 0) { throw 'build failed, see build.log' }
        Set-Content -Path $stamp -Value $version -NoNewline
    }

    if ($Detached) {
        Start-Process dotnet -ArgumentList (@("`"$dll`"") + $Rest) -WindowStyle Hidden
    } else {
        & dotnet $dll @Rest
    }
} catch {
    try { Add-Content -Path (Join-Path $home2 'log.txt') -Value "$(Get-Date -Format o) launcher: $_" } catch {}
}
exit 0
