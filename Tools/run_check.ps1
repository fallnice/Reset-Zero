# Auto check script (P0: AI self-check loop).
# Runs six core checks in one shot, degrading gracefully when Unity is absent:
#   0. Static check    - plain-text audit of .cs/.unity/.prefab (NO Unity needed)
#   1. Compile check   - headless compile, grep "error CS" in the Unity log
#   2. Crosshair rule  - no-scene controller/view lifecycle contract
#   3. Ranged aim rule - no-scene camera/muzzle trajectory contract
#   4. Weapon sockets  - no-scene model socket and lifecycle contract
#   5. Scene audit     - load scenes and verify runtime-critical references
#
# If Unity.exe cannot be found, checks 1-5 are skipped and the script still
# reports a meaningful result for check 0 (the "no Unity installed" case).
#
# Usage:
#   powershell -ExecutionPolicy Bypass -File Tools\run_check.ps1
#   powershell -ExecutionPolicy Bypass -File Tools\run_check.ps1 -UnityPath "D:\unity\2022.3.57f1c2\Editor\Unity.exe"
#
# IMPORTANT: batchmode on a project that the Unity EDITOR has open is NOT
# supported by Unity (project lock + concurrent Library access) and may crash
# the editor. The script aborts (exit code 3) if it detects such a case.
# Re-run with -Force only if you accept the risk.
#
# Results:
#   %TEMP%\unity_static_audit.log    - plain-text audit result (always written)
#   %TEMP%\unity_compile_check.log   - Unity full log (look for "error CS")
#   %TEMP%\unity_ranged_aim_rule_audit.log - camera/muzzle trajectory contract
#   %TEMP%\unity_scene_audit.log     - per-check [PASS]/[FAIL], ends with SCENE_AUDIT_RESULT
#
# NOTE: keep this file ASCII-only. PowerShell 5.1 decodes .ps1 with the ANSI
# codepage; non-ASCII bytes in a BOM-less UTF-8 file get garbled.
#
# -IncludePersistence runs the quest persistence audit: it needs THREE sequential
# Unity processes (each stage quits and restarts the editor), because the point is
# to verify a REAL process restart, not just re-initializing in the same process.
# ~20s per stage.
#
# -IncludeTactics runs the tactics audit (Influence Map / group alert / hearing):
# also a headless PlayMode run, but it actively manipulates actors (teleport,
# kill, disable, fire a gun) to build the scenarios, so it is slower than the
# generic smoke check.

param(
    [string]$Project = "",
    [string]$UnityPath = "",
    [int]$TimeoutSeconds = 180,
    [switch]$Force,
    [switch]$IncludePlayMode,
    [switch]$IncludeTactics,
    [switch]$IncludePersistence
)

$ErrorActionPreference = 'Stop'

if (-not $Project) {
    $Project = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
}
$Project = $Project.TrimEnd('\', '/')

function Get-UnityExe {
    if ($UnityPath -and (Test-Path $UnityPath)) { return $UnityPath }
    if ($env:UNITY_PATH -and (Test-Path $env:UNITY_PATH)) { return $env:UNITY_PATH }

    $version = ''
    $pv = Join-Path $Project 'ProjectSettings\ProjectVersion.txt'
    if (Test-Path $pv) {
        $line = Get-Content $pv -TotalCount 1
        if ($line -match 'm_EditorVersion:\s*(\S+)') { $version = $Matches[1] }
    }

    if ($version) {
        $candidates = @(
            (Join-Path 'D:\unity' "$version\Editor\Unity.exe"),
            (Join-Path $env:ProgramFiles "Unity\Hub\Editor\$version\Editor\Unity.exe"),
            (Join-Path ${env:ProgramFiles(x86)} "Unity\Hub\Editor\$version\Editor\Unity.exe"),
            (Join-Path $env:ProgramFiles 'Unity\Editor\Unity.exe')
        )
        foreach ($c in $candidates) {
            if (Test-Path $c) { return $c }
        }
    }
    throw "Unity.exe not found. Pass -UnityPath or set env var UNITY_PATH."
}

function Invoke-UnityBatch {
    param([string]$LogPath, [string]$ExecuteMethod, [switch]$NoQuit)
    $argList = @('-batchmode', '-nographics')
    if (-not $NoQuit) { $argList += '-quit' }
    $argList += @('-projectPath', ('"{0}"' -f $Project),
                  '-logFile', ('"{0}"' -f $LogPath))
    if ($ExecuteMethod) {
        $argList += @('-executeMethod', $ExecuteMethod)
    }
    $p = Start-Process -FilePath $Unity -ArgumentList $argList -PassThru -WindowStyle Hidden
    if (-not $p.WaitForExit($TimeoutSeconds * 1000)) {
        Stop-Process -Id $p.Id -Force -ErrorAction SilentlyContinue
        throw "Unity batch mode timed out after $TimeoutSeconds s. Check $LogPath"
    }
    return $p.ExitCode
}

# Retry once if Unity crashed during startup (seen on some machines: first
# batchmode launch crashes at ~16KB into the log, second launch succeeds).
function Invoke-UnityBatchWithRetry {
    param([string]$LogPath, [string]$ExecuteMethod)
    $code = -1
    for ($attempt = 1; $attempt -le 2; $attempt++) {
        $code = Invoke-UnityBatch -LogPath $LogPath -ExecuteMethod $ExecuteMethod
        $crashed = [bool](Select-String -Path $LogPath -Pattern 'crash has been intercepted' -Quiet -ErrorAction SilentlyContinue)
        if (-not $crashed) { return $code }
        Write-Host "[AutoCheck] Unity crashed during batch run (attempt $attempt/2). Retrying after 5s..."
        Start-Sleep -Seconds 5
    }
    return $code
}

# Returns $true if ANY Unity process (e.g. an open editor) already has THIS
# project loaded. Checked by matching the project path in the process command
# line, so it ignores editors opened on other projects.
function Test-ProjectOpenedByEditor {
    $pattern = [regex]::Escape($Project) -replace '\\\\', '[\\/]'
    $hits = @(Get-CimInstance Win32_Process -Filter "Name='Unity.exe'" -ErrorAction SilentlyContinue |
        Where-Object { $_.CommandLine -match $pattern })
    return ($hits.Count -gt 0)
}

# ---------- Step 0: Static check (always runs, no Unity needed) ----------
Write-Host '[0/5] Static check (no Unity required) ...'
$staticScript = Join-Path $PSScriptRoot 'static_check.ps1'
$staticLog = Join-Path $env:TEMP 'unity_static_audit.log'
if (Test-Path $staticLog) { Remove-Item $staticLog -Force }

& powershell -NoProfile -ExecutionPolicy Bypass -File $staticScript -Project $Project
$staticExit = $LASTEXITCODE

if (Test-Path $staticLog) {
    Get-Content $staticLog -Encoding UTF8 | ForEach-Object { Write-Host ("  " + $_) }
}
$staticPass = ($staticExit -eq 0)

# ---------- Locate Unity (optional; degrade gracefully if absent) ----------
$Unity = $null
try {
    $Unity = Get-UnityExe
} catch {
    Write-Host '[AutoCheck] Unity.exe not found -> Unity-based checks skipped.'
    Write-Host '           Set UNITY_PATH (or pass -UnityPath) to enable them.'
}
if ($Unity) { Write-Host "[AutoCheck] Unity: $Unity" }

$compilePass = $null   # $null = skipped
$crosshairPass = $null # $null = skipped
$rangedAimPass = $null # $null = skipped
$weaponSocketPass = $null # $null = skipped
$auditPass = $null     # $null = skipped
$playPass = $null      # $null = skipped (only runs with -IncludePlayMode)
$tacticsPass = $null   # $null = skipped (only runs with -IncludeTactics)
$persistencePass = $null   # $null = skipped (only runs with -IncludePersistence)

if ($Unity) {
    # Refuse to run while the editor has this project open: concurrent batchmode
    # on the same project is unsupported by Unity and may crash the editor.
    if ((Test-ProjectOpenedByEditor) -and -not $Force) {
        Write-Host '[AutoCheck] STOP: the Unity editor already has this project open.'
        Write-Host '       Running batchmode on the same project is NOT supported'
        Write-Host '       and may crash the editor / corrupt Library caches.'
        Write-Host '       Save your work, close the editor, then re-run.'
        Write-Host '       (Use -Force to override - NOT recommended.)'
        exit 3
    }

    # ---------- Step 1: Compile check ----------
    Write-Host '[1/6] Compile check (takes 1-2 min) ...'
    $compileLog = Join-Path $env:TEMP 'unity_compile_check.log'
    if (Test-Path $compileLog) { Remove-Item $compileLog -Force }
    $compileExit = Invoke-UnityBatchWithRetry -LogPath $compileLog

    $errors = @(Select-String -Path $compileLog -Pattern 'error CS' -ErrorAction SilentlyContinue)
    $warnings = @(Select-String -Path $compileLog -Pattern 'warning CS' -ErrorAction SilentlyContinue)
    $exitedOk = [bool](Select-String -Path $compileLog -Pattern 'Exiting batchmode successfully now!' -Quiet -ErrorAction SilentlyContinue)

    if ($errors.Count -gt 0) {
        Write-Host "[FAIL] Compile errors: $($errors.Count)"
        $errors | Select-Object -First 10 | ForEach-Object { Write-Host ("  " + $_.Line.Trim()) }
        $compilePass = $false
    } elseif ($compileExit -ne 0 -and -not $exitedOk) {
        Write-Host "[FAIL] Unity batch exited abnormally (code=$compileExit), full log: $compileLog"
        $compilePass = $false
    } else {
        Write-Host "[PASS] Compile OK (warnings: $($warnings.Count)), full log: $compileLog"
        $compilePass = $true
    }

    # ---------- Step 2: Crosshair rule audit ----------
    Write-Host '[2/6] Crosshair rule audit ...'
    $crosshairLog = Join-Path $env:TEMP 'unity_crosshair_rule_audit.log'
    $crosshairRunLog = Join-Path $env:TEMP 'unity_crosshair_rule_run.log'
    if (Test-Path $crosshairLog) { Remove-Item $crosshairLog -Force }
    if (Test-Path $crosshairRunLog) { Remove-Item $crosshairRunLog -Force }

    try {
        $null = Invoke-UnityBatch -LogPath $crosshairRunLog -ExecuteMethod 'EditorTools.CrosshairRuleCheck.RunFromCommandLine' -NoQuit
    } catch {
        Write-Host "[WARN] Crosshair rule run did not finish cleanly: $($_.Exception.Message)"
    }

    if (Test-Path $crosshairLog) {
        Get-Content $crosshairLog | ForEach-Object { Write-Host ("  " + $_) }
        $crosshairPass = [bool](Select-String -Path $crosshairLog -Pattern 'CROSSHAIR_RULE_AUDIT_RESULT: PASS' -Quiet)
    } else {
        Write-Host "[FAIL] Crosshair rule log not generated: $crosshairLog"
        Write-Host "       Unity run log: $crosshairRunLog"
        $crosshairPass = $false
    }

    # ---------- Step 3: Ranged aim rule audit ----------
    Write-Host '[3/6] Ranged aim rule audit ...'
    $rangedAimLog = Join-Path $env:TEMP 'unity_ranged_aim_rule_audit.log'
    $rangedAimRunLog = Join-Path $env:TEMP 'unity_ranged_aim_rule_run.log'
    if (Test-Path $rangedAimLog) { Remove-Item $rangedAimLog -Force }
    if (Test-Path $rangedAimRunLog) { Remove-Item $rangedAimRunLog -Force }

    try {
        $null = Invoke-UnityBatch -LogPath $rangedAimRunLog -ExecuteMethod 'EditorTools.RangedAimRuleCheck.RunFromCommandLine' -NoQuit
    } catch {
        Write-Host "[WARN] Ranged aim rule run did not finish cleanly: $($_.Exception.Message)"
    }

    if (Test-Path $rangedAimLog) {
        Get-Content $rangedAimLog | ForEach-Object { Write-Host ("  " + $_) }
        $rangedAimPass = [bool](Select-String -Path $rangedAimLog -Pattern 'RANGED_AIM_RULE_AUDIT_RESULT: PASS' -Quiet)
    } else {
        Write-Host "[FAIL] Ranged aim rule log not generated: $rangedAimLog"
        Write-Host "       Unity run log: $rangedAimRunLog"
        $rangedAimPass = $false
    }

    # ---------- Step 4: Weapon socket rule audit ----------
    Write-Host '[4/6] Weapon socket rule audit ...'
    $weaponSocketLog = Join-Path $env:TEMP 'unity_weapon_socket_rule_audit.log'
    $weaponSocketRunLog = Join-Path $env:TEMP 'unity_weapon_socket_rule_run.log'
    if (Test-Path $weaponSocketLog) { Remove-Item $weaponSocketLog -Force }
    if (Test-Path $weaponSocketRunLog) { Remove-Item $weaponSocketRunLog -Force }

    try {
        $null = Invoke-UnityBatch -LogPath $weaponSocketRunLog -ExecuteMethod 'EditorTools.WeaponSocketRuleCheck.RunFromCommandLine' -NoQuit
    } catch {
        Write-Host "[WARN] Weapon socket rule run did not finish cleanly: $($_.Exception.Message)"
    }

    if (Test-Path $weaponSocketLog) {
        Get-Content $weaponSocketLog | ForEach-Object { Write-Host ("  " + $_) }
        $weaponSocketPass = [bool](Select-String -Path $weaponSocketLog -Pattern 'WEAPON_SOCKET_RULE_AUDIT_RESULT: PASS' -Quiet)
    } else {
        Write-Host "[FAIL] Weapon socket rule log not generated: $weaponSocketLog"
        Write-Host "       Unity run log: $weaponSocketRunLog"
        $weaponSocketPass = $false
    }

    # ---------- Step 5: Scene audit ----------
    Write-Host '[5/6] Scene audit ...'
    $auditLog = Join-Path $env:TEMP 'unity_scene_audit.log'
    $auditRunLog = Join-Path $env:TEMP 'unity_scene_audit_run.log'
    if (Test-Path $auditLog) { Remove-Item $auditLog -Force }
    if (Test-Path $auditRunLog) { Remove-Item $auditRunLog -Force }

    $null = Invoke-UnityBatchWithRetry -LogPath $auditRunLog -ExecuteMethod 'EditorTools.SceneAudit.RunFromCommandLine'

    if (Test-Path $auditLog) {
        Get-Content $auditLog | ForEach-Object { Write-Host ("  " + $_) }
        $auditPass = [bool](Select-String -Path $auditLog -Pattern 'SCENE_AUDIT_RESULT: PASS' -Quiet)
    } else {
        Write-Host "[FAIL] Scene audit log not generated: $auditLog"
        Write-Host "       Unity run log: $auditRunLog"
        $auditPass = $false
    }

    # ---------- Optional: PlayMode smoke ----------
    # Runs the scene headless in PlayMode and samples runtime behaviour.
    # NOTE: launched WITHOUT -quit - the entry method calls EditorApplication.Exit()
    # itself once sampling is done (otherwise Unity would quit immediately).
    if ($IncludePlayMode) {
        Write-Host '[3/4] PlayMode smoke (headless, takes 2-4 min) ...'
        $pmLog = Join-Path $env:TEMP 'unity_playmode_audit.log'
        $pmRunLog = Join-Path $env:TEMP 'unity_playmode_run.log'
        if (Test-Path $pmLog) { Remove-Item $pmLog -Force }
        if (Test-Path $pmRunLog) { Remove-Item $pmRunLog -Force }

        try {
            $null = Invoke-UnityBatch -LogPath $pmRunLog -ExecuteMethod 'EditorTools.PlayModeSmokeCheck.RunFromCommandLine' -NoQuit
        } catch {
            Write-Host "[WARN] PlayMode run did not finish cleanly: $($_.Exception.Message)"
        }

        if (Test-Path $pmLog) {
            Get-Content $pmLog | ForEach-Object { Write-Host ("  " + $_) }
            $playPass = [bool](Select-String -Path $pmLog -Pattern 'PLAYMODE_AUDIT_RESULT: PASS' -Quiet)
        } else {
            Write-Host "[FAIL] PlayMode result log not generated: $pmLog"
            Write-Host "       Unity run log: $pmRunLog"
            $playPass = $false
        }
    }

    # ---------- Step 4: Tactics audit (Influence Map / group alert / hearing) ----------
    if ($IncludeTactics) {
        Write-Host '[4/5] Tactics audit (headless, takes 2-4 min) ...'
        $tcLog = Join-Path $env:TEMP 'unity_tactics_audit.log'
        $tcRunLog = Join-Path $env:TEMP 'unity_tactics_run.log'
        if (Test-Path $tcLog) { Remove-Item $tcLog -Force }
        if (Test-Path $tcRunLog) { Remove-Item $tcRunLog -Force }

        try {
            $null = Invoke-UnityBatch -LogPath $tcRunLog -ExecuteMethod 'EditorTools.PlayModeTacticsCheck.RunFromCommandLine' -NoQuit
        } catch {
            Write-Host "[WARN] Tactics run did not finish cleanly: $($_.Exception.Message)"
        }

        if (Test-Path $tcLog) {
            Get-Content $tcLog | ForEach-Object { Write-Host ("  " + $_) }
            $tacticsPass = [bool](Select-String -Path $tcLog -Pattern 'TACTICS_AUDIT_RESULT: PASS' -Quiet)
        } else {
            Write-Host "[FAIL] Tactics result log not generated: $tcLog"
            Write-Host "       Unity run log: $tcRunLog"
            $tacticsPass = $false
        }
    }

    # ---------- Step 5: Quest persistence across real Unity restarts ----------
    if ($IncludePersistence) {
        Write-Host '[5/5] Quest persistence (3 sequential Unity processes, ~1 min) ...'
        $qpLog = Join-Path $env:TEMP 'unity_quest_persistence_audit.log'
        $qpState = Join-Path $env:TEMP 'unity_quest_persistence_state.txt'
        if (Test-Path $qpLog) { Remove-Item $qpLog -Force }
        if (Test-Path $qpState) { Remove-Item $qpState -Force }

        try {
            for ($stage = 1; $stage -le 3; $stage++) {
                Write-Host "       stage $stage/3 ..."
                $qpRunLog = Join-Path $env:TEMP "unity_quest_persistence_run_$stage.log"
                $null = Invoke-UnityBatch -LogPath $qpRunLog -ExecuteMethod 'EditorTools.QuestPersistenceCheck.RunFromCommandLine' -NoQuit
            }
        } catch {
            Write-Host "[WARN] Quest persistence run did not finish cleanly: $($_.Exception.Message)"
        }

        if (Test-Path $qpLog) {
            Get-Content $qpLog | ForEach-Object { Write-Host ("  " + $_) }
            $persistencePass = [bool](Select-String -Path $qpLog -Pattern 'QUEST_PERSISTENCE_RESULT: PASS' -Quiet)
        } else {
            Write-Host "[FAIL] Quest persistence result log not generated: $qpLog"
            $persistencePass = $false
        }
    }
}

# ---------- Summary ----------
Write-Host ''
Write-Host ("[AutoCheck] Static  : " + $(if ($staticPass) { 'PASS' } else { 'FAIL' }))
Write-Host ("[AutoCheck] Compile : " + $(if ($null -eq $compilePass) { 'SKIPPED' } elseif ($compilePass) { 'PASS' } else { 'FAIL' }))
Write-Host ("[AutoCheck] Crosshair: " + $(if ($null -eq $crosshairPass) { 'SKIPPED' } elseif ($crosshairPass) { 'PASS' } else { 'FAIL' }))
Write-Host ("[AutoCheck] RangedAim: " + $(if ($null -eq $rangedAimPass) { 'SKIPPED' } elseif ($rangedAimPass) { 'PASS' } else { 'FAIL' }))
Write-Host ("[AutoCheck] Socket  : " + $(if ($null -eq $weaponSocketPass) { 'SKIPPED' } elseif ($weaponSocketPass) { 'PASS' } else { 'FAIL' }))
Write-Host ("[AutoCheck] Scene   : " + $(if ($null -eq $auditPass) { 'SKIPPED' } elseif ($auditPass) { 'PASS' } else { 'FAIL' }))
if ($IncludePlayMode) {
    Write-Host ("[AutoCheck] PlayMode: " + $(if ($null -eq $playPass) { 'SKIPPED' } elseif ($playPass) { 'PASS' } else { 'FAIL' }))
}

if ($IncludeTactics) {
    Write-Host ("[AutoCheck] Tactics : " + $(if ($null -eq $tacticsPass) { 'SKIPPED' } elseif ($tacticsPass) { 'PASS' } else { 'FAIL' }))
}

if ($IncludePersistence) {
    Write-Host ("[AutoCheck] Persist : " + $(if ($null -eq $persistencePass) { 'SKIPPED' } elseif ($persistencePass) { 'PASS' } else { 'FAIL' }))
}

$overallPass = ($staticPass) -and
               ($null -eq $compilePass -or $compilePass) -and
               ($null -eq $crosshairPass -or $crosshairPass) -and
               ($null -eq $rangedAimPass -or $rangedAimPass) -and
               ($null -eq $weaponSocketPass -or $weaponSocketPass) -and
               ($null -eq $auditPass -or $auditPass) -and
               ($null -eq $playPass -or $playPass) -and
               ($null -eq $tacticsPass -or $tacticsPass) -and
               ($null -eq $persistencePass -or $persistencePass)

if ($overallPass) {
    Write-Host 'AUTO CHECK: ALL PASS'
    exit 0
} else {
    Write-Host 'AUTO CHECK: FAIL'
    exit 1
}
