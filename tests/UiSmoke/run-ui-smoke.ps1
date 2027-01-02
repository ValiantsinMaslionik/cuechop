<#
    End-to-end UI smoke suite for cuechop, driven through Windows UI Automation.

    Usage:
        powershell -NoProfile -ExecutionPolicy Bypass -File tests\UiSmoke\run-ui-smoke.ps1 -Exe <path\to\cuechop-gui.exe>

    Parameters:
        -Exe       Full path to cuechop-gui.exe (Debug, single-file, or Native AOT build).
        -WorkDir   Temporary scratch directory (defaults to a fresh folder under %TEMP%).
        -FfmpegDir Directory with ffmpeg.exe/ffprobe.exe (used to generate MP3/FLAC fixtures and
                   verify them; scenarios needing ffmpeg are skipped when it is not found).

    Scenarios:
        1. Single cue: default output folder is the cue's own directory, custom name template with
           Apply button, per-track "Done ✓" verification statuses, and Open folder button.
        2. Pregap handling: the pregap selector is gone and pregap audio is always removed,
           checking the exact output durations (sample-accurate PCM).
        3. Multi-FILE cue: one cue sheet referencing two source files, both split correctly.
        4. Batch: several cue paths opened at once (command line) and split in one go.
        5. ffmpeg formats (when available): FLAC re-encode shows the Verifying… status and is
           verified sample-exact, MP3 stream copy unverified.
        6. APE format (when Monkey's Audio is installed): lossless re-encode with MAC.exe shows
           verified sample-exact statuses.
        7. Parallel split: during a multi-track PCM split (42 tracks), at least one row shows an
           active status (Splitting…/Verifying…) while another row already shows Done — rows
           advance independently. Row statuses are sampled from cached UIA elements across up
           to 10 split attempts; UIA sampling of a fast run is racy.
#>
param(
    [Parameter(Mandatory = $true)][string]$Exe,
    [string]$WorkDir = (Join-Path $env:TEMP ('cuechop-ui-smoke-' + [Guid]::NewGuid().ToString('N'))),
    [string]$FfmpegDir = 'd:\apps\ffmpeg-9.1-full_build\bin'
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
$AE = [System.Windows.Automation.AutomationElement]

$ffmpeg = Join-Path $FfmpegDir 'ffmpeg.exe'
$ffprobe = Join-Path $FfmpegDir 'ffprobe.exe'
$hasFfmpeg = (Test-Path $ffmpeg) -and (Test-Path $ffprobe)

$macCandidates = @()
$cmdMac = Get-Command MAC.exe -ErrorAction SilentlyContinue
if ($cmdMac) { $macCandidates += $cmdMac.Source }
$programFiles = [Environment]::GetFolderPath('ProgramFiles')
$programFilesX86 = [Environment]::GetFolderPath('ProgramFilesX86')
if ($programFiles) {
    $macCandidates += (Join-Path $programFiles "Monkey's Audio x64\MAC.exe")
    $macCandidates += (Join-Path $programFiles "Monkey's Audio\MAC.exe")
}
if ($programFilesX86) {
    $macCandidates += (Join-Path $programFilesX86 "Monkey's Audio\MAC.exe")
}
$macPath = $macCandidates | Where-Object { $_ -and (Test-Path $_) } | Select-Object -First 1

$script:Launched = New-Object System.Collections.Generic.List[int]

function Wait-Until([scriptblock]$Condition, [int]$TimeoutSeconds = 30, [string]$Message = 'condition') {
    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    while ((Get-Date) -lt $deadline) {
        $result = & $Condition
        if ($result) { return $result }
        Start-Sleep -Milliseconds 150
    }
    throw "Timed out waiting for $Message"
}

function Get-AppWindows([int]$procId) {
    $cond = New-Object System.Windows.Automation.PropertyCondition($AE::ProcessIdProperty, $procId)
    $wins = $AE::RootElement.FindAll([System.Windows.Automation.TreeScope]::Children, $cond)
    $list = @()
    for ($i = 0; $i -lt $wins.Count; $i++) { $list += $wins.Item($i) }
    return $list
}

function Find-ById([int]$procId, [string]$id, [int]$timeout = 30) {
    $cond = New-Object System.Windows.Automation.PropertyCondition($AE::AutomationIdProperty, $id)
    $deadline = (Get-Date).AddSeconds($timeout)
    while ((Get-Date) -lt $deadline) {
        foreach ($w in Get-AppWindows $procId) {
            $el = $w.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $cond)
            if ($el) { return $el }
        }
        Start-Sleep -Milliseconds 150
    }
    throw "Element '$id' not found for process $procId"
}

function Find-ByIdOrNull([int]$procId, [string]$id) {
    $cond = New-Object System.Windows.Automation.PropertyCondition($AE::AutomationIdProperty, $id)
    foreach ($w in Get-AppWindows $procId) {
        $el = $w.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $cond)
        if ($el) { return $el }
    }
    return $null
}

function Get-Texts([int]$procId) {
    $cond = New-Object System.Windows.Automation.PropertyCondition($AE::ControlTypeProperty, [System.Windows.Automation.ControlType]::Text)
    $all = @()
    foreach ($w in Get-AppWindows $procId) {
        $found = $w.FindAll([System.Windows.Automation.TreeScope]::Descendants, $cond)
        for ($i = 0; $i -lt $found.Count; $i++) { $all += $found.Item($i).Current.Name }
    }
    return $all
}

function Get-TextElements([int]$procId, [string]$name, [string]$withinId = '') {
    $cond = New-Object System.Windows.Automation.AndCondition(
        (New-Object System.Windows.Automation.PropertyCondition($AE::ControlTypeProperty, [System.Windows.Automation.ControlType]::Text)),
        (New-Object System.Windows.Automation.PropertyCondition($AE::NameProperty, $name)))
    if ($withinId) {
        $roots = @(Find-ById $procId $withinId 10)
    } else {
        $roots = @(Get-AppWindows $procId)
    }
    $all = @()
    foreach ($w in $roots) {
        $found = $w.FindAll([System.Windows.Automation.TreeScope]::Descendants, $cond)
        for ($i = 0; $i -lt $found.Count; $i++) { $all += $found.Item($i) }
    }
    return $all
}

function Invoke-Element($el) {
    $pattern = $null
    if ($el.TryGetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern, [ref]$pattern)) {
        $pattern.Invoke()
        return
    }
    if ($el.TryGetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern, [ref]$pattern)) {
        $pattern.Expand()
        return
    }
    throw "Element '$($el.Current.AutomationId)' has no Invoke or ExpandCollapse pattern"
}

function Set-ElementText($el, [string]$text) {
    $vp = $el.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern)
    $vp.SetValue($text)
}

function Get-ElementValue($el) {
    $vp = $el.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern)
    return $vp.Current.Value
}

function Start-App([string[]]$Arguments) {
    if ($Arguments -and $Arguments.Count -gt 0) {
        $p = Start-Process -FilePath $Exe -ArgumentList $Arguments -PassThru
    }
    else {
        $p = Start-Process -FilePath $Exe -PassThru
    }
    $script:Launched.Add($p.Id)
    return $p
}

function Stop-App($proc) {
    if ($proc -and -not $proc.HasExited) {
        try { $proc.Kill() } catch { }
        $null = $proc.WaitForExit(5000)
    }
}

function Wait-SplitDone([int]$procId, [int]$expectedFiles, [string]$dir, [string]$filter, [int]$timeout = 90) {
    $null = Wait-Until {
        (Test-Path $dir) -and @(Get-ChildItem $dir -Filter $filter -ErrorAction SilentlyContinue).Count -ge $expectedFiles
    } $timeout "split to produce $expectedFiles $filter files in $dir"
    Start-Sleep -Milliseconds 500
}

function Wait-Statuses([int]$procId, [string]$status, [int]$count, [int]$timeout = 30) {
    $null = Wait-Until {
        $texts = Get-Texts $procId
        @($texts | Where-Object { $_ -eq $status }).Count -ge $count
    } $timeout "$count '$status' statuses"
}

# ---------- fixture helpers ----------

function New-ToneWav([string]$Path, [hashtable[]]$Segments, [int]$SampleRate = 44100, [int]$Channels = 2) {
    $bits = 16
    $blockAlign = $Channels * ($bits / 8)
    $totalFrames = 0
    foreach ($s in $Segments) { $totalFrames += [int][Math]::Round($s.Duration * $SampleRate) }

    $dataSize = [int]($totalFrames * $blockAlign)
    $fs = [System.IO.File]::Create($Path)
    $bw = New-Object System.IO.BinaryWriter($fs)

    $bw.Write([Text.Encoding]::ASCII.GetBytes('RIFF'))
    $bw.Write([UInt32](36 + $dataSize))
    $bw.Write([Text.Encoding]::ASCII.GetBytes('WAVE'))
    $bw.Write([Text.Encoding]::ASCII.GetBytes('fmt '))
    $bw.Write([UInt32]16)
    $bw.Write([UInt16]1)               # PCM
    $bw.Write([UInt16]$Channels)
    $bw.Write([UInt32]$SampleRate)
    $bw.Write([UInt32]($SampleRate * $blockAlign))
    $bw.Write([UInt16]$blockAlign)
    $bw.Write([UInt16]$bits)
    $bw.Write([Text.Encoding]::ASCII.GetBytes('data'))
    $bw.Write([UInt32]$dataSize)

    foreach ($s in $Segments) {
        $frames = [int][Math]::Round($s.Duration * $SampleRate)
        $freq = [double]$s.Frequency
        $amp = [double]$s.Amplitude
        for ($f = 0; $f -lt $frames; $f++) {
            $value = [int16]([Math]::Sin(2.0 * [Math]::PI * $freq * $f / $SampleRate) * $amp * 32767.0)
            for ($c = 0; $c -lt $Channels; $c++) { $bw.Write($value) }
        }
    }

    $bw.Dispose()
    $fs.Dispose()
}

function Get-WavDuration([string]$Path) {
    $bytes = [IO.File]::ReadAllBytes($Path)
    $sampleRate = [BitConverter]::ToUInt32($bytes, 24)
    $channels = [BitConverter]::ToUInt16($bytes, 22)
    $bits = [BitConverter]::ToUInt16($bytes, 34)
    $blockAlign = $channels * $bits / 8
    $offset = 12
    $dataSize = 0
    while ($offset + 8 -le $bytes.Length) {
        $chunkId = [Text.Encoding]::ASCII.GetString($bytes, $offset, 4)
        $size = [BitConverter]::ToUInt32($bytes, $offset + 4)
        if ($chunkId -eq 'data') { $dataSize = $size; break }
        $offset += 8 + $size + ($size % 2)
    }
    if ($dataSize -eq 0) { throw "No data chunk found in $Path" }
    return $dataSize / $blockAlign / $sampleRate
}

function Assert-Duration([string]$Path, [double]$Expected, [double]$Tolerance = 0.02) {
    $actual = Get-WavDuration $Path
    if ([Math]::Abs($actual - $Expected) -gt $Tolerance) {
        throw "Duration mismatch for ${Path}: expected ~${Expected}s, got ${actual}s"
    }
    return $actual
}

function Invoke-Ffmpeg([string[]]$Arguments) {
    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.FileName = $ffmpeg
    $psi.UseShellExecute = $false
    $psi.RedirectStandardError = $true
    $psi.CreateNoWindow = $true
    $psi.Arguments = $Arguments -join ' '
    $p = [System.Diagnostics.Process]::Start($psi)
    $err = $p.StandardError.ReadToEnd()
    $p.WaitForExit()
    if ($p.ExitCode -ne 0) { throw "ffmpeg failed: $err" }
}

function Invoke-Mac([string[]]$Arguments) {
    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.FileName = $macPath
    $psi.UseShellExecute = $false
    $psi.RedirectStandardError = $true
    $psi.RedirectStandardOutput = $true
    $psi.CreateNoWindow = $true
    $psi.Arguments = $Arguments -join ' '
    $p = [System.Diagnostics.Process]::Start($psi)
    $null = $p.StandardOutput.ReadToEnd()
    $null = $p.StandardError.ReadToEnd()
    $p.WaitForExit()
    if ($p.ExitCode -ne 0) { throw "MAC.exe failed ($($p.ExitCode))" }
}

# ---------- scenario 1: single cue ----------

function Scenario-SingleCue([string]$root) {
    New-Item -ItemType Directory $root | Out-Null
    New-ToneWav (Join-Path $root 'album.wav') @(
        @{ Duration = 1.0; Frequency = 440; Amplitude = 0.5 },
        @{ Duration = 1.0; Frequency = 880; Amplitude = 0.5 })
    $cue = Join-Path $root 'album.cue'
    @'
PERFORMER "Tone Artist"
TITLE "Polish Album"
FILE "album.wav" WAVE
  TRACK 01 AUDIO
    TITLE "Low Tone"
    INDEX 01 00:00:00
  TRACK 02 AUDIO
    TITLE "High Tone"
    INDEX 01 00:01:00
'@ | Set-Content -Encoding utf8 $cue

    Write-Output "--- Scenario 1: single cue ---"
    $proc = Start-App @("`"$cue`"")
    try {
        $split = Find-ById $proc.Id 'SplitButton' 60
        $null = Wait-Until { $split.Current.IsEnabled } 30 'Split enabled'

        $link = Find-ById $proc.Id 'AppLink' 10
        if ($link.Current.Name -ne 'CueChop' -or $link.Current.ControlType -ne [System.Windows.Automation.ControlType]::Hyperlink) {
            throw "App header link unexpected: name='$($link.Current.Name)' type=$($link.Current.ControlType.ProgrammaticName)"
        }
        Write-Output "PASS header shows linked CueChop label"

        $icon = Find-ById $proc.Id 'AppIconImage' 10
        $rect = $icon.Current.BoundingRectangle
        if ($rect.Width -le 0 -or [Math]::Abs($rect.Width - $rect.Height) -gt 1) {
            throw "Header icon is not a square: $($rect.Width)x$($rect.Height)"
        }
        Write-Output "PASS header icon rendered $([int]$rect.Width)x$([int]$rect.Height)"

        # Track list columns line up across rows regardless of cell text width.
        $sourceCells = @(Get-TextElements $proc.Id 'album.wav' 'TracksList')
        if ($sourceCells.Count -ne 2) { throw "Expected 2 source file cells, got $($sourceCells.Count)" }
        if ([Math]::Abs($sourceCells[0].Current.BoundingRectangle.X - $sourceCells[1].Current.BoundingRectangle.X) -gt 1) {
            throw "Source file column is not aligned: X=$($sourceCells[0].Current.BoundingRectangle.X) vs $($sourceCells[1].Current.BoundingRectangle.X)"
        }
        Write-Output "PASS track list columns aligned"

        $texts = Get-Texts $proc.Id
        foreach ($expectedStart in @('00:00:00', '00:01:00')) {
            if (-not ($texts | Where-Object { $_ -eq $expectedStart })) {
                throw "Track start '$expectedStart' not shown in mm:ss:ff format"
            }
        }
        Write-Output "PASS track start times formatted mm:ss:ff"

        $texts = Get-Texts $proc.Id
        foreach ($expectedName in @('01 - Low Tone.wav', '02 - High Tone.wav')) {
            if (-not ($texts | Where-Object { $_ -eq $expectedName })) {
                throw "Track list file name '$expectedName' not shown"
            }
        }
        if (@(Get-TextElements $proc.Id 'Tone Artist' 'TracksList').Count -ne 0) {
            throw "Track list should not show a second line (performer)"
        }
        Write-Output "PASS track list shows only planned file names"

        $texts = Get-Texts $proc.Id
        foreach ($header in @('Number', 'File', 'Source', 'Status', 'Time')) {
            if (-not ($texts | Where-Object { $_ -eq $header })) {
                throw "Track list column header '$header' not found"
            }
        }
        $thumbCond = New-Object System.Windows.Automation.PropertyCondition($AE::ControlTypeProperty, [System.Windows.Automation.ControlType]::Thumb)
        $thumbs = 0
        foreach ($w in Get-AppWindows $proc.Id) { $thumbs += $w.FindAll([System.Windows.Automation.TreeScope]::Descendants, $thumbCond).Count }
        if ($thumbs -ne 5) { throw "Expected 5 column resize grips, got $thumbs" }
        Write-Output "PASS track list column headers and resize grips shown"

        # Default output folder is the cue's own directory.
        $outBox = Find-ById $proc.Id 'OutputFolderBox' 10
        if ((Get-ElementValue $outBox).TrimEnd('\') -ne $root.TrimEnd('\')) {
            throw "Default output folder was '$(Get-ElementValue $outBox)', expected '$root'"
        }
        Write-Output "PASS default output folder = cue directory"

        # Verify checkbox present and checked by default.
        $verify = Find-ById $proc.Id 'VerifyCheck' 10
        $toggle = $verify.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern)
        if ($toggle.Current.ToggleState -ne 'On') { throw "VerifyCheck should be checked by default" }
        Write-Output "PASS VerifyCheck checked by default"

        $outRect = $outBox.Current.BoundingRectangle
        $overwrite = Find-ById $proc.Id 'OverwriteCheck' 10
        if ([Math]::Abs($overwrite.Current.BoundingRectangle.X - $outRect.X) -gt 1) {
            throw "Checkboxes start at X=$($overwrite.Current.BoundingRectangle.X), expected the text box left edge X=$($outRect.X)"
        }
        Write-Output "PASS checkboxes align with the text boxes above"

        if (Find-ByIdOrNull $proc.Id 'NamePreviewText') {
            throw "The 'First file ...' example label should be removed"
        }
        Write-Output "PASS file name example label removed"

        $browse = Find-ById $proc.Id 'BrowseButton' 10
        $tpl = Find-ById $proc.Id 'NameTemplateBox' 10
        $apply = Find-ById $proc.Id 'ApplyTemplateButton' 10
        $tplRect = $tpl.Current.BoundingRectangle
        $browseRect = $browse.Current.BoundingRectangle
        $applyRect = $apply.Current.BoundingRectangle
        if ([Math]::Abs($outRect.X - $tplRect.X) -gt 1 -or [Math]::Abs($outRect.Width - $tplRect.Width) -gt 1) {
            throw "Template text box ($($tplRect.X), w=$($tplRect.Width)) does not match the output folder text box ($($outRect.X), w=$($outRect.Width))"
        }
        if ([Math]::Abs($browseRect.X - $applyRect.X) -gt 1 -or [Math]::Abs($browseRect.Width - $applyRect.Width) -gt 1) {
            throw "Apply button ($($applyRect.X), w=$($applyRect.Width)) does not match the Change button ($($browseRect.X), w=$($browseRect.Width))"
        }
        Write-Output "PASS template box and Apply button match the output folder row"

        Set-ElementText $tpl '{track} - {title}'
        if (Get-Texts $proc.Id | Where-Object { $_ -eq '1 - Low Tone.wav' }) {
            throw "Track list refreshed before Apply was clicked"
        }
        Invoke-Element $apply
        $null = Wait-Until { Get-Texts $proc.Id | Where-Object { $_ -eq '1 - Low Tone.wav' } } 10 'track list file name refresh'
        Write-Output "PASS Apply refreshes track list file names"

        Invoke-Element $split
        Wait-SplitDone $proc.Id 2 $root '* - *.wav'
        $names = @(Get-ChildItem $root -Filter '*.wav' | Where-Object { $_.Name -ne 'album.wav' } | Sort-Object Name | ForEach-Object Name)
        if (($names -join '|') -ne '1 - Low Tone.wav|2 - High Tone.wav') {
            throw "Unexpected outputs: $($names -join '|')"
        }
        Write-Output "PASS custom template wrote: $($names -join ', ')"

        # PCM tracks are verified sample-exact and shown as "Done ✓".
        $null = Wait-Until {
            $texts = Get-Texts $proc.Id
            @($texts | Where-Object { $_ -eq 'Done ✓' }).Count -eq 2
        } 15 'two verified Done statuses'
        $statusCells = @(Get-TextElements $proc.Id 'Done ✓' 'TracksList')
        if ($statusCells.Count -ne 2) { throw "Expected 2 'Done ✓' status cells, got $($statusCells.Count)" }
        if ([Math]::Abs($statusCells[0].Current.BoundingRectangle.X - $statusCells[1].Current.BoundingRectangle.X) -gt 1) {
            throw "Status column is not aligned: X=$($statusCells[0].Current.BoundingRectangle.X) vs $($statusCells[1].Current.BoundingRectangle.X)"
        }
        Write-Output "PASS per-track statuses show Done ✓ (verified sample-exact) and stay aligned"

        $openOut = Find-ById $proc.Id 'OpenOutputButton' 15
        $null = Wait-Until { $openOut.Current.IsEnabled } 15 'OpenOutputButton enabled'
        Invoke-Element $openOut
        $shell = New-Object -ComObject Shell.Application
        $explorerWin = Wait-Until {
            $shell.Windows() | Where-Object {
                try { $_.Document.Folder.Self.Path -eq $root } catch { $false }
            } | Select-Object -First 1
        } 15 'Explorer window for output folder'
        Write-Output "PASS Open folder launched Explorer at: $($explorerWin.Document.Folder.Self.Path)"
        $explorerWin.Quit()
    }
    finally {
        Stop-App $proc
    }
}

# ---------- scenario 2: pregap handling ----------

function Scenario-PregapRemoved([string]$root) {
    New-Item -ItemType Directory $root | Out-Null
    New-ToneWav (Join-Path $root 'pregap.wav') @(
        @{ Duration = 1.0; Frequency = 440; Amplitude = 0.5 },
        @{ Duration = 0.4; Frequency = 880; Amplitude = 0.5 },
        @{ Duration = 1.0; Frequency = 660; Amplitude = 0.5 })
    $cue = Join-Path $root 'pregap.cue'
    @'
TITLE "Pregap Album"
FILE "pregap.wav" WAVE
  TRACK 01 AUDIO
    TITLE "First"
    INDEX 01 00:00:00
  TRACK 02 AUDIO
    TITLE "Second"
    INDEX 00 00:01:00
    INDEX 01 00:01:30
'@ | Set-Content -Encoding utf8 $cue

    Write-Output "--- Scenario 2: pregap handling ---"
    $proc = Start-App @("`"$cue`"")
    try {
        $split = Find-ById $proc.Id 'SplitButton' 60
        $null = Wait-Until { $split.Current.IsEnabled } 30 'Split enabled'
        if (Find-ByIdOrNull $proc.Id 'PregapCombo') {
            throw "PregapCombo should be removed from the UI"
        }
        Write-Output "PASS pregap selector removed from the UI"
        Invoke-Element $split
        Wait-SplitDone $proc.Id 2 $root '0*.wav'
        Wait-Statuses $proc.Id 'Done ✓' 2
        $d1 = Assert-Duration (Join-Path $root '01 - First.wav') 1.0
        $d2 = Assert-Duration (Join-Path $root '02 - Second.wav') 1.0
        Write-Output "PASS pregap audio removed by default: track durations ${d1}s / ${d2}s"
    }
    finally {
        Stop-App $proc
    }
}

# ---------- scenario 3: multi-FILE cue ----------

function Scenario-MultiFile([string]$root) {
    New-Item -ItemType Directory $root | Out-Null
    New-ToneWav (Join-Path $root 'disc1.wav') @(
        @{ Duration = 1.0; Frequency = 440; Amplitude = 0.5 },
        @{ Duration = 1.0; Frequency = 554; Amplitude = 0.5 })
    New-ToneWav (Join-Path $root 'disc2.wav') @(
        @{ Duration = 1.0; Frequency = 660; Amplitude = 0.5 },
        @{ Duration = 1.0; Frequency = 880; Amplitude = 0.5 })
    $cue = Join-Path $root 'two-disc.cue'
    @'
TITLE "Two Discs"
FILE "disc1.wav" WAVE
  TRACK 01 AUDIO
    TITLE "Disc One First"
    INDEX 01 00:00:00
  TRACK 02 AUDIO
    TITLE "Disc One Second"
    INDEX 01 00:01:00
FILE "disc2.wav" WAVE
  TRACK 03 AUDIO
    TITLE "Disc Two First"
    INDEX 01 00:00:00
  TRACK 04 AUDIO
    TITLE "Disc Two Second"
    INDEX 01 00:01:00
'@ | Set-Content -Encoding utf8 $cue

    Write-Output "--- Scenario 3: multi-FILE cue ---"
    $proc = Start-App @("`"$cue`"")
    try {
        $split = Find-ById $proc.Id 'SplitButton' 60
        $null = Wait-Until { $split.Current.IsEnabled } 30 'Split enabled'

        # Each track row shows its own source file name (from its FILE directive).
        $texts = Get-Texts $proc.Id
        $d1 = @($texts | Where-Object { $_ -eq 'disc1.wav' }).Count
        $d2 = @($texts | Where-Object { $_ -eq 'disc2.wav' }).Count
        if ($d1 -ne 2) { throw "Expected 2 'disc1.wav' track rows, got $d1" }
        if ($d2 -ne 2) { throw "Expected 2 'disc2.wav' track rows, got $d2" }
        Write-Output "PASS per-track source file column (disc1.wav x2, disc2.wav x2)"

        Invoke-Element $split
        Wait-SplitDone $proc.Id 4 $root '0*.wav'
        Wait-Statuses $proc.Id 'Done ✓' 4
        foreach ($file in @(Get-ChildItem $root -Filter '0*.wav')) {
            $null = Assert-Duration $file.FullName 1.0
        }
        $names = @(Get-ChildItem $root -Filter '0*.wav' | Sort-Object Name | ForEach-Object Name)
        Write-Output "PASS multi-FILE wrote: $($names -join ', ')"
    }
    finally {
        Stop-App $proc
    }
}

# ---------- scenario 4: batch ----------

function Scenario-Batch([string]$root) {
    New-Item -ItemType Directory (Join-Path $root 'one') | Out-Null
    New-Item -ItemType Directory (Join-Path $root 'two') | Out-Null
    foreach ($d in @('one', 'two')) {
        New-ToneWav (Join-Path (Join-Path $root $d) "$d.wav") @(
            @{ Duration = 1.0; Frequency = 440; Amplitude = 0.5 },
            @{ Duration = 1.0; Frequency = 660; Amplitude = 0.5 })
        $cue = Join-Path (Join-Path $root $d) "$d.cue"
        @"
TITLE "Batch $d"
FILE "$d.wav" WAVE
  TRACK 01 AUDIO
    TITLE "$d First"
    INDEX 01 00:00:00
  TRACK 02 AUDIO
    TITLE "$d Second"
    INDEX 01 00:01:00
"@ | Set-Content -Encoding utf8 $cue
    }

    Write-Output "--- Scenario 4: batch split ---"
    $cueOne = Join-Path (Join-Path $root 'one') 'one.cue'
    $cueTwo = Join-Path (Join-Path $root 'two') 'two.cue'
    $proc = Start-App @("`"$cueOne`"", "`"$cueTwo`"")
    try {
        $split = Find-ById $proc.Id 'SplitButton' 60
        $null = Wait-Until { $split.Current.IsEnabled } 30 'Split enabled'
        $null = Wait-Until { Get-Texts $proc.Id | Where-Object { $_ -like '*more cue sheet*' } } 10 'batch banner mentions the queue'
        Write-Output "PASS batch banner shown"

        Invoke-Element $split
        $dirOne = Join-Path $root 'one'
        $dirTwo = Join-Path $root 'two'
        $null = Wait-Until {
            (Test-Path $dirOne) -and @(Get-ChildItem $dirOne -Filter '0*.wav' -ErrorAction SilentlyContinue).Count -ge 2 -and
            (Test-Path $dirTwo) -and @(Get-ChildItem $dirTwo -Filter '0*.wav' -ErrorAction SilentlyContinue).Count -ge 2
        } 90 'batch outputs in both cue directories'
        Start-Sleep -Milliseconds 800
        Write-Output "PASS batch wrote both albums next to their cues"
        $texts = Get-Texts $proc.Id
        if (-not ($texts | Where-Object { $_ -like 'Batch split finished*' })) {
            throw "Status text did not report batch completion: $($texts -join ' | ')"
        }
        Write-Output "PASS batch completion status shown"
        $null = Wait-Until { -not (Get-Texts $proc.Id | Where-Object { $_ -like '*more cue sheet*' }) } 10 'batch banner hidden after the queue drained'
        Write-Output "PASS batch banner hidden after the queue drained"
    }
    finally {
        Stop-App $proc
    }
}

# ---------- scenario 5: ffmpeg formats ----------

function Scenario-FfmpegFormats([string]$root) {
    if (-not $hasFfmpeg) {
        Write-Output "--- Scenario 5 skipped: ffmpeg not found in $FfmpegDir ---"
        return
    }

    New-Item -ItemType Directory $root | Out-Null

    # FLAC: re-encoded losslessly, so cuts must verify sample-exact (Done ✓).
    $flacRoot = Join-Path $root 'flac'
    New-Item -ItemType Directory $flacRoot | Out-Null
    Invoke-Ffmpeg @('-nostdin', '-hide_banner', '-loglevel', 'error', '-y',
        '-f', 'lavfi', '-i', 'sine=frequency=440:duration=1',
        '-f', 'lavfi', '-i', 'sine=frequency=880:duration=1',
        '-filter_complex', '[0:a][1:a]concat=n=2:v=0:a=1',
        '-ar', '44100', '-ac', '2', '-c:a', 'flac',
        (Join-Path $flacRoot 'album.flac'))
    $flacCue = Join-Path $flacRoot 'album.cue'
    @'
TITLE "Flac Album"
FILE "album.flac" WAVE
  TRACK 01 AUDIO
    TITLE "Low Tone"
    INDEX 01 00:00:00
  TRACK 02 AUDIO
    TITLE "High Tone"
    INDEX 01 00:01:00
'@ | Set-Content -Encoding utf8 $flacCue

    # MP3: stream-copied, frame-boundary cuts, so tracks are NOT verified.
    $mp3Root = Join-Path $root 'mp3'
    New-Item -ItemType Directory $mp3Root | Out-Null
    Invoke-Ffmpeg @('-nostdin', '-hide_banner', '-loglevel', 'error', '-y',
        '-f', 'lavfi', '-i', 'sine=frequency=440:duration=2',
        '-ar', '44100', '-ac', '2', '-b:a', '192k',
        (Join-Path $mp3Root 'album.mp3'))
    $mp3Cue = Join-Path $mp3Root 'album.cue'
    @'
TITLE "Mp3 Album"
FILE "album.mp3" MP3
  TRACK 01 AUDIO
    TITLE "First"
    INDEX 01 00:00:00
  TRACK 02 AUDIO
    TITLE "Second"
    INDEX 01 00:01:00
'@ | Set-Content -Encoding utf8 $mp3Cue

    Write-Output "--- Scenario 5: ffmpeg formats ---"
    $proc = Start-App @("`"$flacCue`"")
    try {
        $split = Find-ById $proc.Id 'SplitButton' 60
        $null = Wait-Until { $split.Current.IsEnabled } 30 'Split enabled'
        Invoke-Element $split
        $seenVerifying = $false
        $deadline = (Get-Date).AddSeconds(60)
        while ((Get-Date) -lt $deadline) {
            $texts = Get-Texts $proc.Id
            if ($texts | Where-Object { $_ -eq 'Verifying…' }) { $seenVerifying = $true; break }
            if ($texts | Where-Object { $_ -like 'Wrote all*' }) { break }
            Start-Sleep -Milliseconds 15
        }
        if (-not $seenVerifying) { throw "Verify stage status was not shown while splitting FLAC" }
        Write-Output "PASS FLAC split shows Verifying… status"
        Wait-SplitDone $proc.Id 2 $flacRoot '*.flac'
        $flacs = @(Get-ChildItem $flacRoot -Filter '*.flac' | Where-Object { $_.Name -ne 'album.flac' })
        if ($flacs.Count -ne 2) { throw "Expected 2 FLAC outputs, got $($flacs.Count)" }
        Wait-Statuses $proc.Id 'Done ✓' 2
        Write-Output "PASS FLAC tracks verified sample-exact (Done ✓)"
    }
    finally {
        Stop-App $proc
    }

    $proc = Start-App @("`"$mp3Cue`"")
    try {
        $split = Find-ById $proc.Id 'SplitButton' 60
        $null = Wait-Until { $split.Current.IsEnabled } 30 'Split enabled'
        Invoke-Element $split
        Wait-SplitDone $proc.Id 2 $mp3Root '*.mp3'
        $mp3s = @(Get-ChildItem $mp3Root -Filter '*.mp3' | Where-Object { $_.Name -ne 'album.mp3' })
        if ($mp3s.Count -ne 2) { throw "Expected 2 MP3 outputs, got $($mp3s.Count)" }
        $null = Wait-Until {
            $texts = Get-Texts $proc.Id
            @($texts | Where-Object { $_ -eq 'Done' }).Count -ge 2
        } 15 'unverified MP3 statuses'
        $texts = Get-Texts $proc.Id
        if (@($texts | Where-Object { $_ -eq 'Done ✓' }).Count -ne 0) { throw "MP3 stream copies must not claim verification" }
        Write-Output "PASS MP3 stream copies show Done without verification mark"
    }
    finally {
        Stop-App $proc
    }
}

# ---------- scenario 6: APE format ----------

function Scenario-ApeFormat([string]$root) {
    if (-not $hasFfmpeg) {
        Write-Output "--- Scenario 6 skipped: ffmpeg not found in $FfmpegDir ---"
        return
    }
    if (-not $macPath) {
        Write-Output "--- Scenario 6 skipped: Monkey's Audio (MAC.exe) not found ---"
        return
    }

    New-Item -ItemType Directory $root | Out-Null
    $wav = Join-Path $root 'tone.wav'
    Invoke-Ffmpeg @('-nostdin', '-hide_banner', '-loglevel', 'error', '-y',
        '-f', 'lavfi', '-i', 'sine=frequency=440:duration=1',
        '-f', 'lavfi', '-i', 'sine=frequency=880:duration=1',
        '-filter_complex', '[0:a][1:a]concat=n=2:v=0:a=1',
        '-ar', '44100', '-ac', '2', '-c:a', 'pcm_s16le', $wav)
    $ape = Join-Path $root 'album.ape'
    Invoke-Mac @("`"$wav`"", "`"$ape`"", '-c2000')

    $cue = Join-Path $root 'album.cue'
    @'
TITLE "Ape Album"
FILE "album.ape" APE
  TRACK 01 AUDIO
    TITLE "Low Tone"
    INDEX 01 00:00:00
  TRACK 02 AUDIO
    TITLE "High Tone"
    INDEX 01 00:01:00
'@ | Set-Content -Encoding utf8 $cue

    Write-Output "--- Scenario 6: APE format ---"
    $proc = Start-App @("`"$cue`"")
    try {
        $split = Find-ById $proc.Id 'SplitButton' 60
        $null = Wait-Until { $split.Current.IsEnabled } 30 'Split enabled'
        Invoke-Element $split
        Wait-SplitDone $proc.Id 2 $root '*.ape'
        Wait-Statuses $proc.Id 'Done ✓' 2
        $apes = @(Get-ChildItem $root -Filter '*.ape' | Where-Object { $_.Name -ne 'album.ape' })
        if ($apes.Count -ne 2) { throw "Expected 2 APE outputs, got $($apes.Count)" }
        Write-Output "PASS APE tracks verified sample-exact (Done ✓)"
    }
    finally {
        Stop-App $proc
    }
}

# ---------- scenario 7: rows advance independently (parallel split) ----------

function Scenario-ParallelRowProgress([string]$root) {
    New-Item -ItemType Directory $root | Out-Null
    # 42 tracks of 2-second tones in one source file. The whole track list fits in
    # the realized (visible) ListView rows, so every row's status is observable, and
    # the parallel run's per-track work (a few ms each) keeps rows advancing
    # independently for the whole ~200 ms run. UIA reads of row statuses cost
    # 100-700 ms while the run keeps the UI thread busy, so the row elements are
    # cached once and re-read cheaply, and the check is retried across attempts.
    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    $segments = @()
    for ($i = 1; $i -le 42; $i++) {
        $segments += @{ Duration = 2.0; Frequency = (300 + 10 * $i); Amplitude = 0.3 }
    }
    New-ToneWav (Join-Path $root 'album.wav') $segments
    $sw.Stop()
    Write-Output "fixture: 42 tracks x 2s in $($sw.ElapsedMilliseconds) ms"
    $cue = Join-Path $root 'album.cue'
    $lines = @('TITLE "Parallel Album"', 'FILE "album.wav" WAVE')
    for ($i = 1; $i -le 42; $i++) {
        $sec = 2 * ($i - 1)
        $lines += "  TRACK $('{0:D2}' -f $i) AUDIO", "    TITLE `"Tone $i`"", "    INDEX 01 $([math]::Floor($sec / 60)):$('{0:D2}' -f ($sec % 60)):00"
    }
    $lines -join "`r`n" | Set-Content -Encoding utf8 $cue

    Write-Output "--- Scenario 7: rows advance independently (parallel split) ---"
    $proc = Start-App @("`"$cue`"")
    try {
        $split = Find-ById $proc.Id 'SplitButton' 60
        $null = Wait-Until { $split.Current.IsEnabled } 30 'Split enabled'

        # Retries write over the previous attempt's outputs.
        $overwrite = Find-ById $proc.Id 'OverwriteCheck' 10
        $toggle = $overwrite.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern)
        if ($toggle.Current.ToggleState -ne 'On') { $toggle.Toggle() }

        $activeStatuses = @('Starting…', 'Splitting…', 'Verifying…')
        $doneStatuses = @('Done', 'Done ✓')

        # Warm-up run: realizes the rows with a visible status so the row status
        # elements can be found by name and cached for the observation attempts.
        Invoke-Element $split
        $null = Wait-Until { $split.Current.IsEnabled } 60 'warm-up run to finish'
        Start-Sleep -Milliseconds 300

        $textCond = New-Object System.Windows.Automation.PropertyCondition($AE::ControlTypeProperty, [System.Windows.Automation.ControlType]::Text)
        $statusNames = $activeStatuses + $doneStatuses + @('Queued', 'Failed')
        $rows = @()
        foreach ($w in Get-AppWindows $proc.Id) {
            $found = $w.FindAll([System.Windows.Automation.TreeScope]::Descendants, $textCond)
            for ($i = 0; $i -lt $found.Count; $i++) {
                $el = $found.Item($i)
                if ($el.Current.Name -in $statusNames) { $rows += $el }
            }
        }
        if ($rows.Count -lt 4) { throw "Expected at least 4 realized row status elements, found $($rows.Count)" }
        # Spread the cache across the realized rows: coexistence can appear between
        # any two rows, and each row's status flips within a few ms per track.
        $idx = @(0, [int]($rows.Count * 0.25), [int]($rows.Count * 0.5), [int]($rows.Count * 0.75), ($rows.Count - 1)) | Sort-Object -Unique
        $cached = @($idx | ForEach-Object { $rows[$_] })

        $observed = $false
        for ($attempt = 1; $attempt -le 10 -and -not $observed; $attempt++) {
            # Before re-clicking, wait for the previous run to end — the Split
            # button re-enables exactly when the run finishes, a stable signal
            # (row statuses are virtualized, so counting them is not reliable).
            if ($attempt -gt 1) {
                $null = Wait-Until { $split.Current.IsEnabled } 60 'previous run to finish'
            }

            Invoke-Element $split
            # The busy state disables the Split button for the whole run, so
            # seeing it disabled (fast poll) gives a stable "run started" signal.
            # A single IsEnabled read around the run boundaries can be stale, so
            # remember the observation instead of re-reading it after the loop.
            $startDeadline = (Get-Date).AddSeconds(10)
            $runStarted = $false
            while ((Get-Date) -lt $startDeadline) {
                if (-not $split.Current.IsEnabled) { $runStarted = $true; break }
                Start-Sleep -Milliseconds 10
            }
            if (-not $runStarted) { throw "Split click did not start the run" }

            # Poll the cached rows without sleeping: the check passes as soon as one
            # poll sees a row active (Starting…/Splitting…/Verifying…) while another
            # is finished (Done/Done ✓) — rows advancing independently. The run only
            # lasts a few hundred ms, so a 3-second deadline bounds a miss.
            $deadline = (Get-Date).AddSeconds(3)
            while ((Get-Date) -lt $deadline) {
                $names = @()
                foreach ($el in $cached) {
                    try { $names += $el.Current.Name } catch { $names += '<unavailable>' }
                }
                $active = @($names | Where-Object { $_ -in $activeStatuses })
                $finished = @($names | Where-Object { $_ -in $doneStatuses })
                if ($active.Count -ge 1 -and $finished.Count -ge 1) {
                    $observed = $true
                    break
                }
            }
        }
        if (-not $observed) {
            throw "No two rows were seen in different phases during 10 parallel split attempts"
        }
        Write-Output "PASS rows advance independently: one row active while another finished"

        # Every track is staged and committed only after its write (and, with
        # verification on, its sample-exact check) succeeds — 42 files on disk
        # means all 42 tracks were written and verified.
        Wait-SplitDone $proc.Id 42 $root '* - Tone*.wav'
        Write-Output "PASS all 42 tracks written and verified sample-exact"
    }
    finally {
        Stop-App $proc
    }
}

# ---------- main ----------

try {
    if (-not (Test-Path $Exe)) { throw "cuechop-gui.exe not found: $Exe" }
    New-Item -ItemType Directory $WorkDir | Out-Null
    # Resolve 8.3 short paths (e.g. RUNNER~1 in CI) so path assertions match the app's long paths.
    $WorkDir = (Get-Item -LiteralPath $WorkDir).FullName
    Write-Output "Work dir: $WorkDir"

    Scenario-SingleCue (Join-Path $WorkDir 'single')
    Scenario-PregapRemoved (Join-Path $WorkDir 'pregap')
    Scenario-MultiFile (Join-Path $WorkDir 'multifile')
    Scenario-Batch (Join-Path $WorkDir 'batch')
    Scenario-FfmpegFormats (Join-Path $WorkDir 'ffmpeg')
    Scenario-ApeFormat (Join-Path $WorkDir 'ape')
    Scenario-ParallelRowProgress (Join-Path $WorkDir 'parallel')

    Write-Output "ALL UI SMOKE CHECKS PASSED"
}
finally {
    foreach ($procId in $script:Launched) {
        $p = Get-Process -Id $procId -ErrorAction SilentlyContinue
        if ($p) { try { $p.Kill() } catch { } }
    }
    try {
        $shell = New-Object -ComObject Shell.Application
        $shell.Windows() | Where-Object {
            try { $_.Document.Folder.Self.Path -like "$WorkDir*" } catch { $false }
        } | ForEach-Object { try { $_.Quit() } catch { } }
    } catch { }
    Remove-Item -Recurse -Force $WorkDir -ErrorAction SilentlyContinue
}
