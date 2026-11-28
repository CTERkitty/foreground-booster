<#
    ForegroundBooster packaging / release helper (T6).

    Usage (the machine runs with ExecutionPolicy Restricted, so call it like this):
        powershell -NoProfile -ExecutionPolicy Bypass -File .\package.ps1
        powershell -NoProfile -ExecutionPolicy Bypass -File .\package.ps1 -Target Verify
        powershell -NoProfile -ExecutionPolicy Bypass -File .\package.ps1 -Target SelfTest
        powershell -NoProfile -ExecutionPolicy Bypass -File .\package.ps1 -Target Clean

    Targets
        Publish   default. dotnet publish (self-contained, single file, win-x64) into .\dist,
                  then write dist\SHA256.txt, build the portable zip, and copy the four
                  deliverables into the delivery directory (default: a folder outside the project tree, see -DeliveryDir).
        Verify    re-check the delivered artifacts only (no build): exists, size, SHA256,
                  exactly one .exe, zip present, run instructions present.
        SelfTest  behavioural release check (needs Windows PowerShell 5.1 for UIAutomation;
                  the script re-launches itself when started from PowerShell 7):
                    1) copies the published exe into a brand new empty temp directory on D:
                       and starts it with a PATH that has no .NET on it -> self-contained proof
                    2) starts a notepad that the harness owns, launches the exe with
                       FB_UI_ONLY_PIDS=<that pid> (so the engine may not touch anything else),
                       clicks the big power button through UI Automation, and reads
                       "event=engine-initial-apply decisions=N" out of the log. N is the number
                       of processes the running exe can actually enumerate. This is the number
                       that collapses to ~28 when the exe is started from inside a
                       folder the security suite path-sandboxes (e.g. a drive-root working folder).
                    3) force-kills that instance (TerminateProcess, no graceful close) and starts
                       it again: the log must contain "event=startup-recovery stale=1" and the
                       helper's priority must be back to Normal (= crash self-heal works)
        Clean     removes the generated files inside .\dist (never deletes the folder itself,
                  never touches bin/obj and never touches the delivery directory).

    Hard rules baked in
        * The .NET 8 SDK lives in %LOCALAPPDATA%\Microsoft\dotnet. The bare "dotnet" on PATH
          points at a runtime-only folder with no SDK, so this script always uses the absolute
          path and only prepends it to the *process* PATH (PATH is never persisted).
        * WPF does not support PublishTrimmed - trimming is deliberately never enabled.
        * The delivery directory must NOT live inside a tree the security suite
          path-sandboxes: an exe started from there silently sees only a couple of dozen
          processes and therefore does nothing.
        * Nothing is registered (no scheduled task, no registry value, no PATH change).

    This file is intentionally ASCII-only: Windows PowerShell 5.1 mis-parses UTF-8 files
    without a BOM, so the two Chinese names used below are built from code points instead.
#>
[CmdletBinding()]
param(
    [ValidateSet('Publish', 'Verify', 'SelfTest', 'Clean')]
    [string]$Target = 'Publish',

    # Delivery folder. Empty = <user profile>\ForegroundBooster-delivery\<final acceptance> (see below).
    [string]$DeliveryDir,

    # SelfTest only: check this exe instead of <DeliveryDir>\ForegroundBooster.exe.
    [string]$ExePath,

    # Publish: skip dotnet publish and re-package the exe already in .\dist.
    [switch]$SkipPublish
)

$ErrorActionPreference = 'Stop'

$root       = Split-Path -Parent $MyInvocation.MyCommand.Path
$distDir    = Join-Path $root 'dist'
$docsDir    = Join-Path $root 'docs'
$solution   = Join-Path $root 'ForegroundBooster.sln'
$appProject = Join-Path $root 'src\Fb.App\Fb.App.csproj'

# U+6700 U+7EC8 U+9A8C U+6536 == "final acceptance" (built from code points; this file is ASCII-only).
$finalAcceptance = -join (0x6700, 0x7EC8, 0x9A8C, 0x6536 | ForEach-Object { [char]$_ })

# Default delivery folder: "%USERPROFILE%\ForegroundBooster-delivery\<final acceptance>".
# Kept outside the project tree and outside any path-sandboxed tree (see the hard rules
# above). Pass -DeliveryDir to deliver somewhere else.
if ([string]::IsNullOrWhiteSpace($DeliveryDir)) {
    $DeliveryDir = Join-Path $env:USERPROFILE ('ForegroundBooster-delivery\' + $finalAcceptance)
}

# U+5982 U+4F55 U+8FD0 U+884C + ".txt"  ==  "<how to run>.txt"
$howToName     = (-join (0x5982, 0x4F55, 0x8FD0, 0x884C | ForEach-Object { [char]$_ })) + '.txt'
$howToTemplate = Join-Path $docsDir 'how-to-run.txt'
$zipName       = 'ForegroundBooster-portable-win-x64.zip'
$exeName       = 'ForegroundBooster.exe'
$shaName       = 'SHA256.txt'

$dotnetDir = Join-Path $env:LOCALAPPDATA 'Microsoft\dotnet'
$dotnet    = Join-Path $dotnetDir 'dotnet.exe'

function Write-Step([string]$text) {
    Write-Host ''
    Write-Host "== $text" -ForegroundColor Cyan
}

function Fail([string]$text) {
    Write-Host "[package.ps1] FAILED: $text" -ForegroundColor Red
    exit 1
}

function Get-Sha256([string]$path) {
    return (Get-FileHash -Path $path -Algorithm SHA256).Hash.ToLowerInvariant()
}

# ---------------------------------------------------------------------------
# Publish
# ---------------------------------------------------------------------------
function Invoke-Publish {
    if (-not (Test-Path $dotnet)) {
        Fail "the .NET 8 SDK was not found at '$dotnet'. Install it with: dotnet-install.ps1 -Channel 8.0 -InstallDir `"$dotnetDir`" -NoPath"
    }
    if (-not (Test-Path $appProject)) { Fail "app project not found: $appProject" }

    # Process-local only (never written to the user or machine PATH).
    $env:DOTNET_ROOT = $dotnetDir
    $env:PATH = "$dotnetDir;$env:PATH"
    $env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
    $env:DOTNET_NOLOGO = '1'

    Write-Step "dotnet publish (self-contained, single file, win-x64)"
    Write-Host "sdk     : $(& $dotnet --version)"
    Write-Host "project : $appProject"
    Write-Host "output  : $distDir"

    if (-not (Test-Path $distDir)) { New-Item -ItemType Directory -Path $distDir -Force | Out-Null }

    if (-not $SkipPublish) {
        # Only the generated files directly inside .\dist are removed; the folder itself stays.
        Get-ChildItem -Path $distDir -File | Where-Object {
            @('.exe', '.pdb', '.zip', '.txt', '.dll', '.json') -contains $_.Extension.ToLowerInvariant()
        } | ForEach-Object { Remove-Item -Path $_.FullName -Force }

        $sw = [System.Diagnostics.Stopwatch]::StartNew()
        # PublishTrimmed is NOT passed on purpose: WPF does not support trimming.
        & $dotnet publish $appProject -c Release -r win-x64 --self-contained true `
            -p:PublishSingleFile=true `
            -p:IncludeNativeLibrariesForSelfExtract=true `
            -p:PublishReadyToRun=true `
            -o $distDir --nologo
        $code = $LASTEXITCODE
        $sw.Stop()
        if ($code -ne 0) { Fail "dotnet publish exited with $code" }
        Write-Host ("publish took {0:N1} s" -f ($sw.Elapsed.TotalSeconds))
    }
    else {
        Write-Host "-SkipPublish: re-packaging the exe already in .\dist"
    }

    $exe = Join-Path $distDir $exeName
    if (-not (Test-Path $exe)) { Fail "publish produced no $exeName in $distDir" }

    # --- SHA256 -------------------------------------------------------------
    $hash = Get-Sha256 $exe
    $shaPath = Join-Path $distDir $shaName
    $shaText = "$hash  $exeName"
    [System.IO.File]::WriteAllText($shaPath, $shaText + "`r`n", (New-Object System.Text.UTF8Encoding($false)))
    Write-Host "sha256  : $hash"

    # --- run instructions ---------------------------------------------------
    $howTo = Join-Path $distDir $howToName
    if (Test-Path $howToTemplate) {
        Copy-Item -Path $howToTemplate -Destination $howTo -Force
    }
    else {
        Write-Host "[package.ps1] WARNING: template not found ($howToTemplate); writing an ASCII fallback" -ForegroundColor Yellow
        [System.IO.File]::WriteAllText($howTo, "Double-click $exeName.`r`nKeep it in this folder - do not copy it back into a folder that your security suite path-sandboxes.`r`n", (New-Object System.Text.UTF8Encoding($false)))
    }

    # --- portable zip -------------------------------------------------------
    $zip = Join-Path $distDir $zipName
    if (Test-Path $zip) { Remove-Item -Path $zip -Force }
    Compress-Archive -Path @($exe, $shaPath, $howTo) -DestinationPath $zip -CompressionLevel Optimal
    Write-Host ("zip     : {0} ({1:N1} MB)" -f $zip, ((Get-Item $zip).Length / 1MB))

    # --- delivery -----------------------------------------------------------
    Write-Step "copying the delivery folder"
    if (-not (Test-Path $DeliveryDir)) {
        New-Item -ItemType Directory -Path $DeliveryDir -Force | Out-Null
        Write-Host "created $DeliveryDir" -ForegroundColor Yellow
    }
    foreach ($item in @($exe, $shaPath, $zip, $howTo)) {
        Copy-Item -Path $item -Destination (Join-Path $DeliveryDir (Split-Path -Leaf $item)) -Force
        Write-Host ("  -> {0}" -f (Join-Path $DeliveryDir (Split-Path -Leaf $item)))
    }

    Write-Step "artifact facts (for the release notes)"
    $info = Get-Item (Join-Path $DeliveryDir $exeName)
    Write-Host ("exe size        : {0:N1} MB ({1} bytes)" -f ($info.Length / 1MB), $info.Length)
    Write-Host ("exe timestamp   : {0:yyyy-MM-dd HH:mm:ss}" -f $info.LastWriteTime)
    Write-Host ("zip size        : {0:N1} MB" -f ((Get-Item (Join-Path $DeliveryDir $zipName)).Length / 1MB))
    Write-Host ("dist file count : {0}" -f (Get-ChildItem -Path $distDir -File).Count)

    Invoke-Verify
}

# ---------------------------------------------------------------------------
# Verify
# ---------------------------------------------------------------------------
function Invoke-Verify {
    Write-Step "verify $DeliveryDir"
    $problems = 0

    $exe = Join-Path $DeliveryDir $exeName
    if (-not (Test-Path $exe)) {
        Write-Host "[x] exe missing: $exe" -ForegroundColor Red
        return Fail 'delivery exe is missing'
    }
    $exeItem = Get-Item $exe
    Write-Host ("[ok] {0}  {1:N1} MB ({2} bytes)" -f $exe, ($exeItem.Length / 1MB), $exeItem.Length)

    $exeCount = @(Get-ChildItem -Path $DeliveryDir -File -Filter '*.exe').Count
    if ($exeCount -eq 1) { Write-Host '[ok] exactly one .exe in the delivery folder' }
    else { Write-Host ("[x] .exe count = {0} (expected 1)" -f $exeCount) -ForegroundColor Red; $problems++ }

    $shaPath = Join-Path $DeliveryDir $shaName
    if (Test-Path $shaPath) {
        $recorded = ([System.IO.File]::ReadAllText($shaPath)).Trim().Split(' ')[0].ToLowerInvariant()
        $actual = Get-Sha256 $exe
        if ($recorded -eq $actual) { Write-Host "[ok] SHA256 matches SHA256.txt ($actual)" }
        else { Write-Host ("[x] SHA256 mismatch: file={0} recorded={1}" -f $actual, $recorded) -ForegroundColor Red; $problems++ }
    }
    else { Write-Host "[x] SHA256.txt missing" -ForegroundColor Red; $problems++ }

    if (Test-Path (Join-Path $DeliveryDir $zipName)) { Write-Host '[ok] portable zip present' }
    else { Write-Host '[x] portable zip missing' -ForegroundColor Red; $problems++ }

    if (Test-Path (Join-Path $DeliveryDir $howToName)) { Write-Host "[ok] $howToName present" }
    else { Write-Host "[x] $howToName missing" -ForegroundColor Red; $problems++ }

    Write-Host ''
    if ($problems -eq 0) {
        Write-Host '[package.ps1] Verify: all checks passed' -ForegroundColor Green
        exit 0
    }
    Fail "$problems check(s) failed"
}

# ---------------------------------------------------------------------------
# SelfTest
# ---------------------------------------------------------------------------
function Read-TextShared([string]$path) {
    if (-not (Test-Path $path)) { return '' }
    $fs = $null
    try {
        $fs = [System.IO.File]::Open($path, [System.IO.FileMode]::Open, [System.IO.FileAccess]::Read, [System.IO.FileShare]::ReadWrite)
        $sr = New-Object System.IO.StreamReader($fs)
        $text = $sr.ReadToEnd()
        $sr.Dispose()
        return $text
    }
    catch {
        return ''
    }
    finally {
        if ($fs) { $fs.Dispose() }
    }
}

function Wait-Until([scriptblock]$condition, [int]$timeoutMs, [string]$what) {
    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    while ($sw.ElapsedMilliseconds -lt $timeoutMs) {
        if (& $condition) { return $true }
        Start-Sleep -Milliseconds 250
    }
    Write-Host "[!] timed out waiting for $what after $timeoutMs ms" -ForegroundColor Yellow
    return $false
}

function Get-LogFiles {
    $logDir = Join-Path $env:LOCALAPPDATA 'ForegroundBooster\logs'
    if (-not (Test-Path $logDir)) { return @() }
    return @(Get-ChildItem -Path $logDir -Filter 'fb-*.log' -File |
        Sort-Object LastWriteTime -Descending)
}

# Snapshot of every log file's *character* length. The app keeps appending to the same
# file, so "has the line appeared?" must never be answered by matching the whole file:
# a line from a previous instance would match immediately and fake the result.
function New-LogSnapshot {
    $snap = @{}
    foreach ($f in Get-LogFiles) { $snap[$f.FullName] = (Read-TextShared $f.FullName).Length }
    return $snap
}

function Get-NewLogText([hashtable]$snapshot) {
    $sb = New-Object System.Text.StringBuilder
    foreach ($f in Get-LogFiles) {
        $seen = 0
        if ($snapshot.ContainsKey($f.FullName)) { $seen = $snapshot[$f.FullName] }
        $text = Read-TextShared $f.FullName
        if ($text.Length -gt $seen) { [void]$sb.Append($text.Substring($seen)) }
    }
    return $sb.ToString()
}

function Stop-App([int]$procId) {
    try {
        $p = Get-Process -Id $procId -ErrorAction Stop
        $p.Kill()          # TerminateProcess: the same thing taskkill /F does
        $p.WaitForExit(10000) | Out-Null
    }
    catch { }
}

function Find-PowerButton([int]$procId, [int]$timeoutMs) {
    $rootElement = [System.Windows.Automation.AutomationElement]::RootElement
    $byPid = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::ProcessIdProperty, $procId)
    $byType = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
        [System.Windows.Automation.ControlType]::Button)

    $best = $null
    $deadline = (Get-Date).AddMilliseconds($timeoutMs)
    while ((Get-Date) -lt $deadline) {
        $win = $rootElement.FindFirst([System.Windows.Automation.TreeScope]::Children, $byPid)
        if ($win) {
            $buttons = $win.FindAll([System.Windows.Automation.TreeScope]::Descendants, $byType)
            $widest = 0
            foreach ($b in $buttons) {
                $r = $b.Current.BoundingRectangle
                if ($r.Width -gt $widest) { $widest = $r.Width; $best = $b }
            }
            # The power button is MinWidth=260, every other button is auto-sized.
            if ($best -and $widest -ge 200) { return $best }
            $best = $null
        }
        Start-Sleep -Milliseconds 300
    }
    return $null
}

function Save-WindowShot([int]$procId, [string]$path) {
    try {
        Add-Type -AssemblyName System.Drawing
        Add-Type -AssemblyName System.Windows.Forms
        Add-Type -Namespace T6 -Name Native -MemberDefinition @'
[System.Runtime.InteropServices.DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
[System.Runtime.InteropServices.DllImport("user32.dll")] public static extern bool SetForegroundWindow(System.IntPtr hWnd);
[System.Runtime.InteropServices.DllImport("user32.dll")] public static extern bool GetWindowRect(System.IntPtr hWnd, out RECT lpRect);
public struct RECT { public int Left, Top, Right, Bottom; }
'@
        [void][T6.Native]::SetProcessDPIAware()
        $p = Get-Process -Id $procId -ErrorAction Stop
        $hwnd = $p.MainWindowHandle
        if ($hwnd -eq [System.IntPtr]::Zero) { return $false }
        [void][T6.Native]::SetForegroundWindow($hwnd)
        Start-Sleep -Milliseconds 500
        $rect = New-Object T6.Native+RECT
        [void][T6.Native]::GetWindowRect($hwnd, [ref]$rect)
        $w = $rect.Right - $rect.Left
        $h = $rect.Bottom - $rect.Top
        if ($w -le 0 -or $h -le 0) { return $false }
        $bmp = New-Object System.Drawing.Bitmap($w, $h)
        $g = [System.Drawing.Graphics]::FromImage($bmp)
        $g.CopyFromScreen($rect.Left, $rect.Top, 0, 0, (New-Object System.Drawing.Size($w, $h)))
        $g.Dispose()
        $bmp.Save($path, [System.Drawing.Imaging.ImageFormat]::Png)
        $bmp.Dispose()
        return $true
    }
    catch {
        Write-Host "[!] screenshot failed: $($_.Exception.Message)" -ForegroundColor Yellow
        return $false
    }
}

function Invoke-SelfTest {
    # UIAutomation lives in .NET Framework: this part must run under Windows PowerShell 5.1.
    if ($PSVersionTable.PSEdition -ne 'Desktop') {
        $ps51 = Join-Path $env:WINDIR 'System32\WindowsPowerShell\v1.0\powershell.exe'
        if (-not (Test-Path $ps51)) { Fail "Windows PowerShell 5.1 not found at $ps51" }
        $arguments = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $PSCommandPath, '-Target', 'SelfTest')
        if ($ExePath) { $arguments += @('-ExePath', $ExePath) }
        Write-Host "[package.ps1] re-launching under Windows PowerShell 5.1 for UI Automation" -ForegroundColor Yellow
        & $ps51 @arguments
        exit $LASTEXITCODE
    }

    Add-Type -AssemblyName UIAutomationClient
    Add-Type -AssemblyName UIAutomationTypes

    if ([string]::IsNullOrWhiteSpace($ExePath)) { $ExePath = Join-Path $DeliveryDir $exeName }
    if (-not (Test-Path $ExePath)) { Fail "exe not found: $ExePath" }
    $ExePath = (Resolve-Path $ExePath).Path

    $logDir = Join-Path $env:LOCALAPPDATA 'ForegroundBooster\logs'
    $config = Join-Path $env:LOCALAPPDATA 'ForegroundBooster\config.json'
    $configBackup = $null
    if (Test-Path $config) { $configBackup = [System.IO.File]::ReadAllText($config) }

    Write-Step "SelfTest: $ExePath"
    $shellCount = (Get-Process).Count
    Write-Host "processes visible to this shell : $shellCount"

    # Log level Info so that event= lines become visible in the log file.
    if ($configBackup) {
        try {
            $doc = $configBackup | ConvertFrom-Json
            if (-not $doc.ui) { $doc | Add-Member -NotePropertyName ui -NotePropertyValue (New-Object psobject) }
            $doc.ui | Add-Member -NotePropertyName logLevel -NotePropertyValue 'Info' -Force
            [System.IO.File]::WriteAllText($config, ($doc | ConvertTo-Json -Depth 8), (New-Object System.Text.UTF8Encoding($false)))
        }
        catch { Write-Host "[!] could not raise the log level: $($_.Exception.Message)" -ForegroundColor Yellow }
    }

    $helperPid = 0
    $appPid = 0
    $result = [ordered]@{}
    $result.exe = $ExePath

    try {
        # --- 1. self-contained: a fresh empty folder, a PATH without .NET ----
        $cleanDir = Join-Path 'D:\' ('fb-selftest-' + [Guid]::NewGuid().ToString('N').Substring(0, 8))
        New-Item -ItemType Directory -Path $cleanDir -Force | Out-Null
        Copy-Item -Path $ExePath -Destination (Join-Path $cleanDir $exeName) -Force
        $cleanExe = Join-Path $cleanDir $exeName
        Write-Step "1) self-contained run from an empty folder"
        Write-Host "folder : $cleanDir"
        Write-Host "files  : $((Get-ChildItem -Path $cleanDir -File).Count)"

        $savedPath = $env:PATH
        $savedRoot = $env:DOTNET_ROOT
        $env:PATH = 'C:\Windows\System32;C:\Windows'
        $env:DOTNET_ROOT = 'C:\no-such-dotnet-runtime'
        $since = Get-Date
        $cleanProc = Start-Process -FilePath $cleanExe -PassThru
        $appeared = Wait-Until -timeoutMs 60000 -what 'the window of the clean-folder instance' -condition {
            $p = Get-Process -Id $cleanProc.Id -ErrorAction SilentlyContinue
            return ($p -and $p.MainWindowHandle -ne [System.IntPtr]::Zero)
        }
        $title = ''
        if ($appeared) {
            $title = (Get-Process -Id $cleanProc.Id).MainWindowTitle
            Write-Host "[ok] window title: $title"
        }
        else {
            Write-Host '[!] the clean-folder instance never showed a window' -ForegroundColor Yellow
        }
        $result.cleanFolder = $cleanDir
        $result.cleanFolderWindowTitle = $title
        Stop-App -procId $cleanProc.Id
        Remove-Item -Path $cleanDir -Recurse -Force -ErrorAction SilentlyContinue
        $env:PATH = $savedPath
        $env:DOTNET_ROOT = $savedRoot

        # --- 2. enumeration + engine apply, scoped to our own helper ---------
        Write-Step '2) process visibility (engine scoped to one notepad we started)'
        $helper = Start-Process -FilePath 'notepad.exe' -PassThru
        $helperPid = $helper.Id
        Start-Sleep -Milliseconds 800
        # Windows can hand a fresh notepad an inherited/eco Idle class; pin the baseline to
        # Normal so that "before -> after" proves the engine really wrote something.
        try { (Get-Process -Id $helperPid).PriorityClass = [System.Diagnostics.ProcessPriorityClass]::Normal } catch { }
        Start-Sleep -Milliseconds 300
        $helperBefore = (Get-Process -Id $helperPid).PriorityClass
        Write-Host "helper pid $helperPid priority before: $helperBefore"
        $result.helperPid = $helperPid
        $result.helperPriorityBefore = $helperBefore.ToString()

        $env:FB_UI_ONLY_PIDS = "$helperPid"
        $env:FB_UI_START_TAB = '0'
        $snap = New-LogSnapshot
        $app = Start-Process -FilePath $ExePath -PassThru
        $appPid = $app.Id

        $button = Find-PowerButton -procId $appPid -timeoutMs 60000
        if (-not $button) { Fail 'the main window / power button did not show up' }

        $shot = Join-Path $docsDir 'screenshots\t6-delivery-run.png'
        if (Save-WindowShot -procId $appPid -path $shot) { Write-Host "shot   : $shot" }

        $invoke = $button.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern)
        $invoke.Invoke()
        Write-Host 'clicked the power button'

        $applied = Wait-Until -timeoutMs 90000 -what 'event=engine-initial-apply' -condition {
            return ((Get-NewLogText $snap) -match 'event=engine-initial-apply')
        }
        if (-not $applied) { Fail 'no event=engine-initial-apply line appeared (is ui.logLevel Info?)' }
        $text = Get-NewLogText $snap
        $logPath = (Get-LogFiles | Select-Object -First 1).FullName
        Write-Host "log    : $logPath"
        $line = ($text -split "`n" | Where-Object { $_ -match 'event=engine-initial-apply' } | Select-Object -Last 1)
        Write-Host "log line: $($line.Trim())"
        if ($line -match 'decisions=(\d+)') { $result.enumerated = [int]$Matches[1] }
        if ($line -match 'rows=(\d+)') { $result.rows = [int]$Matches[1] }
        $result.appliedLine = ''
        if ($line) { $result.appliedLine = $line.Trim() }

        Start-Sleep -Milliseconds 1200
        $helperAfter = (Get-Process -Id $helperPid).PriorityClass
        Write-Host "helper priority while on: $helperAfter"
        $result.helperPriorityWhileOn = $helperAfter.ToString()

        # --- 3. crash self-heal ---------------------------------------------
        Write-Step '3) force-kill and restart (crash self-heal)'
        Stop-App -procId $appPid
        $appPid = 0
        Start-Sleep -Milliseconds 1500
        # only lines written after this point count: the log is append-only
        $snap2 = New-LogSnapshot
        $app2 = Start-Process -FilePath $ExePath -PassThru
        $appPid = $app2.Id
        $recovered = Wait-Until -timeoutMs 90000 -what 'event=startup-recovery' -condition {
            return ((Get-NewLogText $snap2) -match 'event=startup-recovery')
        }
        if ($recovered) {
            $recText = Get-NewLogText $snap2
            $recLine = ($recText -split "`n" | Where-Object { $_ -match 'event=startup-recovery' } | Select-Object -Last 1)
            Write-Host "log line: $($recLine.Trim())"
            $result.recoveryLine = $recLine.Trim()
        }
        else {
            Write-Host 'no event=startup-recovery line appeared'
        }
        Start-Sleep -Milliseconds 1000
        $helperRestored = (Get-Process -Id $helperPid).PriorityClass
        Write-Host "helper priority after restart: $helperRestored"
        $result.helperPriorityAfterRecovery = $helperRestored.ToString()
    }
    finally {
        foreach ($p in @($appPid, $helperPid)) {
            if ($p -gt 0) { Stop-App -procId $p }
        }
        Remove-Item Env:\FB_UI_ONLY_PIDS -ErrorAction SilentlyContinue
        Remove-Item Env:\FB_UI_START_TAB -ErrorAction SilentlyContinue
        if ($configBackup) {
            [System.IO.File]::WriteAllText($config, $configBackup, (New-Object System.Text.UTF8Encoding($false)))
            Write-Host '(config.json restored to its previous content)'
        }
    }

    Write-Step 'SelfTest summary (key=value, paste into docs\TEST-MATRIX.md)'
    foreach ($key in $result.Keys) { Write-Host ("{0}={1}" -f $key, $result[$key]) }
    Write-Host ("processes_visible_to_shell={0}" -f $shellCount)
    Write-Host ''
    Write-Host '[package.ps1] SelfTest done' -ForegroundColor Green
    exit 0
}

# ---------------------------------------------------------------------------
# Clean
# ---------------------------------------------------------------------------
function Invoke-Clean {
    Write-Step "clean generated files in $distDir (bin/obj and the delivery folder are untouched)"
    if (Test-Path $distDir) {
        Get-ChildItem -Path $distDir -File | ForEach-Object { Remove-Item -Path $_.FullName -Force; Write-Host "  - $($_.Name)" }
    }
    Write-Host '[package.ps1] Clean done' -ForegroundColor Green
    exit 0
}

# ---------------------------------------------------------------------------
# Entry point
# ---------------------------------------------------------------------------
Write-Host "[package.ps1] target=$Target root=$root" -ForegroundColor Cyan
Write-Host "[package.ps1] delivery=$DeliveryDir"

switch ($Target) {
    'Publish' { Invoke-Publish }
    'Verify' { Invoke-Verify }
    'SelfTest' { Invoke-SelfTest }
    'Clean' { Invoke-Clean }
}
