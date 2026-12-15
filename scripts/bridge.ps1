<#
.SYNOPSIS
  Drive Beat Saber through the AgentBridge plugin (a file queue in UserData/AgentBridge).

.EXAMPLE
  bridge.ps1 launch -Game 1.40.8 -Sandbox   # start in FPFC; the config's "protect" paths are restored at quit
  bridge.ps1 send shot                  # screenshot -> prints the PNG path
  bridge.ps1 send look path=/X distance=0.8   # close-up, square on; look home=true goes back
  bridge.ps1 send tree path=/X -Raw     # JSON instead of the readable outline
  bridge.ps1 send press text=Journal    # aim the laser at a button labeled Journal and click
  bridge.ps1 send look at=[0,1.2,4]     # values are parsed as JSON when they can be, else strings
  bridge.ps1 send key key=R seconds=0.5
  bridge.ps1 send find "text=Free Play"
  bridge.ps1 log -Grep MyMod -Lines 40
  bridge.ps1 quit                       # only closes a game this script launched; restores its sandbox
  bridge.ps1 restore [-Force]           # restore a leftover sandbox (ask the user first: it rolls the save back)
#>
param(
    [Parameter(Position = 0, Mandatory = $true)]
    [ValidateSet('launch', 'send', 'quit', 'log', 'running', 'restore')]
    [string]$Action,
    [Parameter(Position = 1, ValueFromRemainingArguments = $true)]
    [string[]]$Rest,
    [string]$Game,
    [string]$Json,
    [int]$Timeout = 0,
    [string]$Grep,
    [int]$Lines = 60,
    [switch]$Raw,      # send: print the result JSON as the plugin wrote it
    [switch]$Sandbox,  # launch: back up the config's "protect" paths and restore them at quit
    [switch]$Force     # restore: also restore a sandbox older than 6 hours
)

$ErrorActionPreference = 'Stop'
$utf8 = New-Object Text.UTF8Encoding($false)
[Console]::OutputEncoding = $utf8  # results contain UI text such as "·" and "×"
$configPath = Join-Path $PSScriptRoot 'bridge.config.json'
if (-not (Test-Path $configPath)) {
    throw "No scripts/bridge.config.json: copy scripts/bridge.config.example.json to it and set your game folders (see README, Configure)."
}
$config = [IO.File]::ReadAllText($configPath) | ConvertFrom-Json
# The game this script launched: { game, dir, pid }. Only that process is ever quit or killed.
$statePath = Join-Path $PSScriptRoot '.current-game'

# Arguments that are always strings, even when they look like JSON (text=010, text=null). key may be a JSON array.
$stringKeys = @('cmd', 'text', 'path', 'under', 'name', 'component', 'grep', 'key', 'action')

function Get-State {
    if (-not (Test-Path $statePath)) { return $null }
    try { return [IO.File]::ReadAllText($statePath) | ConvertFrom-Json } catch { return $null }
}

function Resolve-GameDir([string]$name) {
    if (-not $name) {
        $state = Get-State
        if ($state) { return $state.dir }
        $name = $config.defaultGame
    }
    $dir = $config.games.$name
    if (-not $dir) { $dir = $name }
    if (-not (Test-Path (Join-Path $dir 'Beat Saber.exe'))) { throw "No Beat Saber.exe in '$dir' (known: $($config.games.PSObject.Properties.Name -join ', '))." }
    return (Resolve-Path $dir).Path
}

function Get-GameProcesses { @(Get-Process -Name 'Beat Saber' -ErrorAction SilentlyContinue) }

# The process this script launched, if it is still running (same pid and same exe folder)
function Get-OurProcess {
    $state = Get-State
    if (-not $state) { return $null }
    $p = Get-Process -Id $state.pid -ErrorAction SilentlyContinue
    if (-not $p -or $p.ProcessName -ne 'Beat Saber') { return $null }
    try { if ($p.Path -and -not $p.Path.StartsWith($state.dir, [StringComparison]::OrdinalIgnoreCase)) { return $null } } catch { }
    return $p
}

function Get-BridgeDir([string]$dir) { Join-Path $dir 'UserData\AgentBridge' }

function Set-Enabled([string]$dir, [bool]$on) {
    $file = Join-Path $dir 'UserData\AgentBridge.json'
    $text = if ($on) { '{ "Enabled": true }' } else { '{ "Enabled": false }' }
    [IO.File]::WriteAllText($file, $text, $utf8)
}

function Show-LogTail([string]$dir, [int]$n, [string]$pattern) {
    $log = Join-Path $dir 'Logs\_latest.log'
    if (-not (Test-Path $log)) { Write-Output "(no log at $log)"; return }
    # The game sometimes holds the log without sharing it for a moment: retry, then ask the game itself
    $all = $null
    for ($try = 0; $try -lt 5 -and $null -eq $all; $try++) {
        try {
            $stream = [IO.File]::Open($log, 'Open', 'Read', 'ReadWrite, Delete')
            try { $all = (New-Object IO.StreamReader($stream, $utf8)).ReadToEnd() -split "`r?`n" } finally { $stream.Dispose() }
        }
        catch [IO.IOException] { Start-Sleep -Milliseconds 200 }
    }
    if ($null -eq $all) {
        if (Get-OurProcess) {
            $body = '{"cmd":"log","lines":' + $n + $(if ($pattern) { ',"grep":' + (ConvertTo-Json $pattern -Compress) } else { '' }) + '}'
            ((Send-Command $dir $body 30) | ConvertFrom-Json).lines
            return
        }
        throw "The log at $log is locked."
    }
    if ($pattern) { $all = $all | Where-Object { $_ -match $pattern } }
    $all | Select-Object -Last $n
}

# --- Sandbox: back up the config's "protect" paths (relative to the game folder) and put them back after the game exits
$sandboxRoot = Join-Path $PSScriptRoot '.sandbox'

$sandboxStaging = "$sandboxRoot.tmp"
$pendingSandboxMessage = "A sandbox from an earlier session was never restored (scripts/.sandbox). Restoring it rolls the save back to that session's start: ask the user, then run 'bridge.ps1 restore' (add -Force if it is older than 6 hours)."

# Written to a staging folder and renamed at the end, so .sandbox only ever holds a complete backup
function Save-Sandbox([string]$dir) {
    if (Test-Path $sandboxRoot) { throw $pendingSandboxMessage }
    if (-not $config.protect) { throw 'bridge.config.json has no "protect" list for -Sandbox.' }
    if (Test-Path $sandboxStaging) { Remove-Item $sandboxStaging -Recurse -Force }  # an earlier failed backup
    New-Item -ItemType Directory -Force $sandboxStaging | Out-Null
    try {
        $manifest = @()
        foreach ($rel in $config.protect) {
            $src = Join-Path $dir $rel
            $existed = Test-Path $src
            if ($existed) {
                $dst = Join-Path $sandboxStaging $rel
                New-Item -ItemType Directory -Force (Split-Path $dst) | Out-Null
                Copy-Item $src $dst -Recurse -Force
            }
            $manifest += [ordered]@{ path = $rel; existed = $existed }
        }
        $info = [ordered]@{ dir = $dir; created = (Get-Date).ToString('o'); items = $manifest }
        [IO.File]::WriteAllText((Join-Path $sandboxStaging 'manifest.json'), ($info | ConvertTo-Json -Depth 4), $utf8)
        Rename-Item $sandboxStaging (Split-Path $sandboxRoot -Leaf)
    }
    catch {
        Remove-Item $sandboxStaging -Recurse -Force -ErrorAction SilentlyContinue
        throw "Sandbox backup failed, so the game was not launched: $($_.Exception.Message)"
    }
    Write-Output "Sandbox: backed up $(@($manifest | Where-Object { $_.existed }).Count) of $($manifest.Count) protected paths."
}

# $Manual: called by 'restore' or a quit with no session, where the backup may be old: refuse old ones without -Force
function Restore-Sandbox([bool]$Manual = $false) {
    if (-not (Test-Path $sandboxRoot)) { return }
    $manifestPath = Join-Path $sandboxRoot 'manifest.json'
    if (-not (Test-Path $manifestPath)) {
        # Can't happen with the staging rename, but never guess: the live save was not touched
        throw "scripts/.sandbox has no manifest, so it can't be restored safely. The live save is untouched; inspect and delete the folder by hand."
    }
    if (Get-GameProcesses) { throw 'Beat Saber is running: close it before restoring the sandbox.' }
    $info = [IO.File]::ReadAllText($manifestPath) | ConvertFrom-Json
    if ($Manual -and $info.created) {
        $age = (Get-Date) - [DateTime]::Parse($info.created)
        if ($age.TotalHours -gt 6 -and -not $Force) {
            throw "The sandbox is $([int]$age.TotalHours) h old: restoring it would undo everything played since $($info.created). Ask the user, then run 'bridge.ps1 restore -Force'."
        }
    }
    # Check every backup first: nothing is touched unless all of it is there
    foreach ($item in $info.items) {
        if ($item.existed -and -not (Test-Path (Join-Path $sandboxRoot $item.path))) {
            throw "The backup of $($item.path) is missing from scripts/.sandbox: nothing restored, the live save is untouched."
        }
    }
    foreach ($item in $info.items) {
        $target = Join-Path $info.dir $item.path
        $aside = "$target.agentbridge-old"
        if (Test-Path $aside) { Remove-Item $aside -Recurse -Force }
        # Set the live copy aside instead of deleting it, and put it back if the copy fails
        if (Test-Path $target) { Move-Item $target $aside }
        try {
            if ($item.existed) { Copy-Item (Join-Path $sandboxRoot $item.path) $target -Recurse -Force }
        }
        catch {
            if (Test-Path $target) { Remove-Item $target -Recurse -Force -ErrorAction SilentlyContinue }
            if (Test-Path $aside) { Move-Item $aside $target }
            throw "Restoring $($item.path) failed ($($_.Exception.Message)); it was left as the session ended. scripts/.sandbox is kept."
        }
        if (Test-Path $aside) { Remove-Item $aside -Recurse -Force }
    }
    Remove-Item $sandboxRoot -Recurse -Force
    Write-Output "Sandbox: restored $(@($info.items).Count) protected paths in $($info.dir)."
}

# --- Readable results: one line per object for find / tree, the essentials for the rest (-Raw for the JSON)
function Format-Node($n, [int]$depth, [bool]$withPath) {
    $label = if ($withPath -and $n.path) { $n.path } elseif ($n.name) { $n.name } else { $n.path }
    $line = ('  ' * $depth) + $label
    if ($n.size) { $line += " [$($n.size[0])x$($n.size[1])]" }
    if ($n.text) {
        $t = ($n.text -replace "`r?`n", ' / ')
        if ($t.Length -gt 80) { $t = $t.Substring(0, 77) + '...' }
        $line += ' "' + $t + '"'
    }
    $flags = @()
    if ($n.active -eq $false) { $flags += 'off' }
    if ($n.hidden) { $flags += 'hidden' }
    if ($n.blocked) { $flags += 'blocked' }
    if ($n.interactable -eq $false) { $flags += 'disabled' }
    if ($n.textProblems) { $flags += $n.textProblems }
    if ($n.more) { $flags += "+$($n.more) more" }
    if ($flags) { $line += ' {' + ($flags -join '; ') + '}' }
    $line
    if ($n.clickable) { ('  ' * $depth) + "  -> clicks $($n.clickable)" }
    foreach ($c in $n.children) { Format-Node $c ($depth + 1) $false }
}

function Format-Result([string]$json) {
    if ($Raw) { return $json }
    $o = $json | ConvertFrom-Json
    if (-not $o.ok) { return "error: $(if ($o.error) { $o.error } else { '(no message)' })" }
    switch ($o.cmd) {
        'shot' { return "png: $($o.png)  ($($o.size[0])x$($o.size[1]), scale $($o.scale))" }
        'tree' {
            if ($o.roots) { return $o.roots | ForEach-Object { "$($_.path)  ($($_.scene), $($_.children) children$(if (-not $_.active) { ', off' }))" } }
            $out = @(Format-Node $o.tree 0 $false)
            if ($o.truncated) { $out += '(truncated: raise limit=)' }
            return $out
        }
        'find' {
            $out = @("$($o.count) found" + $(if ($o.count -gt @($o.matches).Count) { " (showing $(@($o.matches).Count))" } else { '' }))
            foreach ($m in $o.matches) { $out += Format-Node $m 0 $true }
            return $out
        }
        'log' { return $o.lines }
        default {
            # Everything except the bookkeeping fields, compact
            $rest = [ordered]@{}
            foreach ($p in $o.PSObject.Properties) { if ($p.Name -notin @('id', 'cmd', 'ok', 'frame')) { $rest[$p.Name] = $p.Value } }
            if ($rest.Count -eq 0) { return 'ok' }
            # PowerShell 5.1 escapes ' < > & as \u00XX: put them back for reading
            $text = ($rest | ConvertTo-Json -Depth 6 -Compress) -replace '\\u0027', "'" -replace '\\u003c', '<' -replace '\\u003e', '>' -replace '\\u0026', '&'
            return 'ok  ' + $text
        }
    }
}

# "k=v" -> JSON: numbers (no leading zeros), true/false, [..], {..} parse as JSON; everything else is a string
function ConvertTo-Command([string]$name, [string[]]$pairs) {
    $parts = @('"cmd":' + (ConvertTo-Json $name -Compress))
    foreach ($p in $pairs) {
        $i = $p.IndexOf('=')
        if ($i -lt 1) { throw "Arguments are key=value, got '$p'." }
        $k = $p.Substring(0, $i); $v = $p.Substring($i + 1)
        # Git Bash rewrites a leading "/Wrapper/..." into "C:/Program Files/Git/Wrapper/...": undo it for object paths.
        # (Setting MSYS_NO_PATHCONV=1 avoids the rewrite altogether.)
        if ($k -in @('path', 'under') -and $v -match '^[A-Za-z]:[/\\].*?[/\\]Git([/\\].*)$') { $v = $Matches[1] -replace '\\', '/' }
        $isJson = $false
        $jsonLike = if ($k -in $stringKeys) { $k -eq 'key' -and $v.StartsWith('[') }
                    else { $v -match '^(-?(0|[1-9]\d*)(\.\d+)?|true|false|\[.*\]|\{.*\})$' }
        if ($jsonLike) { try { $null = ConvertFrom-Json $v; $isJson = $true } catch { } }
        $value = if ($isJson) { $v } else { ConvertTo-Json $v -Compress }
        $parts += (ConvertTo-Json $k -Compress) + ':' + $value
    }
    return '{' + ($parts -join ',') + '}'
}

# Long waits need a longer script timeout than the default
function Get-SendTimeout([string]$body) {
    if ($Timeout -gt 0) { return $Timeout }
    $t = 60
    try {
        $o = $body | ConvertFrom-Json
        foreach ($f in @('seconds', 'timeout')) { if ($o.$f -is [ValueType]) { $t = [Math]::Max($t, [int][Math]::Ceiling([double]$o.$f) + 20) } }
    } catch { }
    return $t
}

function Send-Command([string]$dir, [string]$body, [int]$timeoutSec) {
    $bridge = Get-BridgeDir $dir
    $cmdDir = Join-Path $bridge 'cmd'; $outDir = Join-Path $bridge 'out'
    $proc = Get-OurProcess
    if (-not $proc) { throw 'No Beat Saber launched by this script is running (bridge.ps1 launch first).' }
    $id = (Get-Date -Format 'yyyyMMdd-HHmmss-fff') + '-' + (Get-Random -Maximum 9999).ToString('0000')
    $tmp = Join-Path $cmdDir "$id.tmp"
    [IO.File]::WriteAllText($tmp, $body, $utf8)
    Move-Item $tmp (Join-Path $cmdDir "$id.json")
    $resultPath = Join-Path $outDir "$id.json"
    $deadline = (Get-Date).AddSeconds($timeoutSec)
    while (-not (Test-Path $resultPath)) {
        if ((Get-Date) -gt $deadline) { throw "No result for $id after $timeoutSec s (is the game frozen or still loading?)." }
        if ($proc.HasExited) { throw 'Beat Saber exited before answering.' }
        Start-Sleep -Milliseconds 100
    }
    Start-Sleep -Milliseconds 20
    $count = @(Get-ChildItem $outDir -File -ErrorAction SilentlyContinue).Count
    if ($count -gt 200) { Write-Warning "$count files in $outDir (cleared at the next launch)." }
    return [IO.File]::ReadAllText($resultPath, $utf8)
}

switch ($Action) {
    'running' {
        $ours = Get-OurProcess
        $all = Get-GameProcesses
        if ($ours) { Write-Output "launched by the bridge: pid $($ours.Id) in $((Get-State).dir)" }
        $others = @($all | Where-Object { -not $ours -or $_.Id -ne $ours.Id })
        foreach ($p in $others) { Write-Output "NOT launched by the bridge (leave it alone; ask the user to close it): pid $($p.Id)" }
        if ($all.Count -eq 0) { Write-Output 'not running' }
    }

    'launch' {
        $running = Get-GameProcesses
        if ($running.Count -gt 0) {
            if (Get-OurProcess) { throw 'A bridge-launched Beat Saber is still running: bridge.ps1 quit first.' }
            throw 'Beat Saber is running, but not from this script (the user may be playing): ask the user to close it.'
        }
        $dir = Resolve-GameDir $Game
        if (-not (Test-Path (Join-Path $dir 'Plugins\AgentBridge.dll'))) { throw "AgentBridge.dll is not in $dir\Plugins (build BSAgentBridge first)." }
        if (Test-Path $sandboxRoot) { throw $pendingSandboxMessage }
        if ($Sandbox) { Save-Sandbox $dir }
        $proc = $null
        # From here on, any failure closes the game we started, disables the bridge and restores the sandbox
        try {
            $bridge = Get-BridgeDir $dir
            if (Test-Path $bridge) { Remove-Item $bridge -Recurse -Force }
            New-Item -ItemType Directory -Force (Join-Path $bridge 'cmd') | Out-Null
            New-Item -ItemType Directory -Force (Join-Path $bridge 'out') | Out-Null
            # One launch only: the plugin resets this to false as soon as it reads it
            Set-Enabled $dir $true

            # Launch like BSManager does for a Steam instance: Steam must be running
            if (-not (Get-Process steam -ErrorAction SilentlyContinue)) { Write-Warning 'Steam is not running; the game may fail to start.' }
            $env:SteamAppId = '620980'; $env:SteamGameId = '620980'; $env:SteamOverlayGameId = '620980'
            $proc = Start-Process -FilePath (Join-Path $dir 'Beat Saber.exe') -ArgumentList @('fpfc', '--no-yeet') -WorkingDirectory $dir -PassThru
            $state = [ordered]@{ game = $(if ($Game) { $Game } else { $config.defaultGame }); dir = $dir; pid = $proc.Id }
            [IO.File]::WriteAllText($statePath, ($state | ConvertTo-Json -Compress), $utf8)
            Write-Output "Started Beat Saber (pid $($proc.Id)) in $dir; waiting for the main menu..."

            $wait = if ($Timeout -gt 0) { $Timeout } else { 240 }
            $ready = Join-Path $bridge 'out\ready.json'
            $deadline = (Get-Date).AddSeconds($wait)
            while (-not (Test-Path $ready)) {
                if ($proc.HasExited) { throw 'The game exited during startup.' }
                if ((Get-Date) -gt $deadline) { throw "Not ready after $wait s." }
                Start-Sleep -Milliseconds 500
            }
        }
        catch {
            $why = $_.Exception.Message
            Write-Output "Launch failed: $why"
            if ($proc) {
                Write-Output 'Log tail:'
                try { Show-LogTail $dir 40 $null } catch { Write-Output "(log unreadable: $($_.Exception.Message))" }
                if (-not $proc.HasExited) { Stop-Process -Id $proc.Id -Force; $null = $proc.WaitForExit(15000) }
            }
            try { Set-Enabled $dir $false } catch { }
            Remove-Item $statePath -ErrorAction SilentlyContinue
            try { Restore-Sandbox } catch { Write-Output "Sandbox NOT restored: $($_.Exception.Message)" }
            exit 1
        }
        $r = [IO.File]::ReadAllText($ready, $utf8) | ConvertFrom-Json
        Write-Output "ready  (frame $($r.frame), fpfc $($r.fpfc), scenes $($r.scenes -join ', '))$(if ($Sandbox) { '  [sandboxed: restored at quit]' })"
    }

    'restore' {
        if (-not (Test-Path $sandboxRoot)) { Write-Output 'No sandbox to restore.'; break }
        Restore-Sandbox $true
    }

    'send' {
        $dir = Resolve-GameDir $Game
        if ($Json) {
            $body = if (Test-Path $Json) { [IO.File]::ReadAllText((Resolve-Path $Json).Path, $utf8) } else { $Json }
        }
        else {
            if (-not $Rest -or $Rest.Count -eq 0) { throw 'send <command> [key=value ...]' }
            $body = ConvertTo-Command $Rest[0] ($Rest | Select-Object -Skip 1)
        }
        $res = Send-Command $dir $body (Get-SendTimeout $body)
        Format-Result $res
        if (-not ($res | ConvertFrom-Json).ok) { exit 1 }
    }

    'quit' {
        $state = Get-State
        $p = Get-OurProcess
        if (-not $state) {
            Write-Output 'Nothing to quit: no game was launched by this script.'
            if (Test-Path $sandboxRoot) { Write-Output $pendingSandboxMessage }
            break
        }
        if ($p) {
            try { $null = Send-Command $state.dir '{"cmd":"quit"}' 15 } catch { Write-Output "quit command: $($_.Exception.Message)" }
            # Only ever our own process
            if (-not $p.WaitForExit(30000)) {
                Write-Output 'Still running after 30 s; killing the bridge-launched game.'
                Stop-Process -Id $p.Id -Force
                $null = $p.WaitForExit(15000)
            }
        }
        Set-Enabled $state.dir $false
        Remove-Item $statePath -ErrorAction SilentlyContinue
        Write-Output 'Beat Saber closed; AgentBridge disabled.'
        Restore-Sandbox
    }

    'log' {
        $dir = Resolve-GameDir $Game
        Show-LogTail $dir $Lines $Grep
    }
}
