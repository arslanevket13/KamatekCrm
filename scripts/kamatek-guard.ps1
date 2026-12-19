param(
    [string]$Root = (Split-Path -Parent $PSScriptRoot),
    [switch]$ShowAll,
    [int]$MaxSamples = 5
)

$ErrorActionPreference = 'Stop'
$sw = [System.Diagnostics.Stopwatch]::StartNew()

$wpfRoot = Join-Path $Root 'KamatekCRM'
$viewsRoot = Join-Path $wpfRoot 'Views'

function Get-RelPath([string]$FullPath) {
    if ($FullPath.StartsWith($Root, [System.StringComparison]::OrdinalIgnoreCase)) {
        return $FullPath.Substring($Root.Length).TrimStart('\', '/')
    }
    return $FullPath
}

function Add-Hit([System.Collections.Generic.List[string]]$List, [string]$File, [int]$Line, [string]$Detail) {
    $rel = Get-RelPath $File
    $List.Add("${rel}:${Line} | $Detail")
}

$script:ignoredTotal = 0
function Test-GuardIgnore([string]$Line, [string]$RuleId) {
    if ($Line -match "guard:ignore\s+$RuleId\b") {
        $script:ignoredTotal++
        return $true
    }
    return $false
}

# Collect files once (fast .NET IO, skip bin/obj/.git/node_modules)
$skipDirRegex = '\\(bin|obj|\.git|\.vs|node_modules|PostgresRuntime|packages)\\'

$viewXamls = @()
if (Test-Path $viewsRoot) {
    $viewXamls = [System.IO.Directory]::GetFiles($viewsRoot, '*.xaml', [System.IO.SearchOption]::AllDirectories) |
        Where-Object { $_ -notmatch $skipDirRegex }
}

$allWpfXamls = @()
if (Test-Path $wpfRoot) {
    $allWpfXamls = [System.IO.Directory]::GetFiles($wpfRoot, '*.xaml', [System.IO.SearchOption]::AllDirectories) |
        Where-Object { $_ -notmatch $skipDirRegex }
}

$allCsFiles = [System.IO.Directory]::GetFiles($Root, '*.cs', [System.IO.SearchOption]::AllDirectories) |
    Where-Object { $_ -notmatch $skipDirRegex }

# Collect global x:Key declarations from App.xaml and non-View resource XAMLs
$globalKeys = New-Object 'System.Collections.Generic.HashSet[string]' ([System.StringComparer]::Ordinal)
$keyRegex = [regex]'x:Key\s*=\s*"([^"]+)"'
foreach ($xf in $allWpfXamls) {
    if ($xf -notlike "$viewsRoot*") {
        $txt = [System.IO.File]::ReadAllText($xf)
        foreach ($m in $keyRegex.Matches($txt)) {
            [void]$globalKeys.Add($m.Groups[1].Value)
        }
    }
}

# Result buckets
$r1Hex        = New-Object System.Collections.Generic.List[string]
$r2StatBrush  = New-Object System.Collections.Generic.List[string]
$r3UndefRes   = New-Object System.Collections.Generic.List[string]
$r4ThemeKeys  = New-Object System.Collections.Generic.List[string]
$r5EmptyCatch = New-Object System.Collections.Generic.List[string]
$r6MsgBox     = New-Object System.Collections.Generic.List[string]
$r7BareTx     = New-Object System.Collections.Generic.List[string]
$r8ShowDlg    = New-Object System.Collections.Generic.List[string]
$r9AsyncClose = New-Object System.Collections.Generic.List[string]
$r10Shadow    = New-Object System.Collections.Generic.List[string]
$r11BrokenCmd  = New-Object System.Collections.Generic.List[string]
$r12UnmatchedDc = New-Object System.Collections.Generic.List[string]
$r13AncWindow  = New-Object System.Collections.Generic.List[string]
$r14DateNow    = New-Object System.Collections.Generic.List[string]
$r15DbUpdate   = New-Object System.Collections.Generic.List[string]
$r16MemAgg     = New-Object System.Collections.Generic.List[string]

# Regexes
$rxHex        = [regex]'=\s*"#([0-9A-Fa-f]{3}|[0-9A-Fa-f]{6}|[0-9A-Fa-f]{8})"'
$rxStatBrush  = [regex]'\{StaticResource\s+([A-Za-z0-9_.-]*Brush)\b'
$rxStatRes    = [regex]'\{StaticResource\s+(?:ResourceKey=)?([A-Za-z0-9_.-]+)'
$rxEmptyCatch = [regex]'catch\s*(\([^)]*\))?\s*\{\s*\}'
$rxMsgBox     = [regex]'\bMessageBox\.Show\s*\('
$rxBareTx     = [regex]'\.BeginTransaction(?:Async)?\s*\('
$rxShowDlg    = [regex]'\.ShowDialog\s*\('
$rxAsyncClose = [regex]'async\s+void\s+\w*Closing\w*\s*\([^)]*\)'
$rxShadow     = [regex]'<DropShadowEffect\b'

# --- XAML Checks (1, 2, 3, 10) ---
foreach ($xf in $viewXamls) {
    $raw = [System.IO.File]::ReadAllText($xf)
    $lines = $raw -split "`r?`n"

    # Local keys in this view
    $localKeys = New-Object 'System.Collections.Generic.HashSet[string]' ([System.StringComparer]::Ordinal)
    foreach ($m in $keyRegex.Matches($raw)) {
        [void]$localKeys.Add($m.Groups[1].Value)
    }

    $inComment = $false
    for ($i = 0; $i -lt $lines.Length; $i++) {
        $line = $lines[$i]
        $lineNo = $i + 1

        if ($inComment) {
            if ($line -match '-->') { $inComment = $false }
            continue
        }
        if ($line -match '<!--' -and $line -notmatch '-->') {
            $inComment = $true
            continue
        }
        $cleanLine = [regex]::Replace($line, '<!--.*?-->', '')

        # 1) Hardcoded #hex
        foreach ($m in $rxHex.Matches($cleanLine)) {
            Add-Hit $r1Hex $xf $lineNo $m.Value.Trim()
        }

        # 2) {StaticResource ...Brush}
        foreach ($m in $rxStatBrush.Matches($cleanLine)) {
            Add-Hit $r2StatBrush $xf $lineNo $m.Groups[1].Value
        }

        # 3) Undefined {StaticResource ...}
        foreach ($m in $rxStatRes.Matches($cleanLine)) {
            $k = $m.Groups[1].Value
            if (-not $globalKeys.Contains($k) -and -not $localKeys.Contains($k)) {
                Add-Hit $r3UndefRes $xf $lineNo $k
            }
        }

        # 10) Heuristic: DropShadowEffect on container holding TextBlock
        if ($rxShadow.IsMatch($cleanLine)) {
            $startWin = [Math]::Max(0, $i - 6)
            $endWin = [Math]::Min($lines.Length - 1, $i + 25)
            $before = ($lines[$startWin..$i] -join "`n")
            $after  = ($lines[$i..$endWin] -join "`n")
            if (($before -match '<(Border|Popup)\b') -and ($after -match '<TextBlock\b')) {
                Add-Hit $r10Shadow $xf $lineNo 'DropShadowEffect near TextBlock inside Border/Popup'
            }
        }
    }
}

# --- 4) Theme x:Key Parity ---
$themeNames = @('Theme.PremiumLight.xaml', 'Theme.MidnightDark.xaml', 'Theme.Glassmorphism.xaml')
$themeMap = @{}
foreach ($tn in $themeNames) {
    $found = $allWpfXamls | Where-Object { [System.IO.Path]::GetFileName($_) -ieq $tn } | Select-Object -First 1
    if (-not $found) {
        $r4ThemeKeys.Add("MISSING THEME FILE: $tn")
    } else {
        $txt = [System.IO.File]::ReadAllText($found)
        $set = New-Object 'System.Collections.Generic.HashSet[string]' ([System.StringComparer]::Ordinal)
        foreach ($m in $keyRegex.Matches($txt)) { [void]$set.Add($m.Groups[1].Value) }
        $themeMap[$tn] = $set
    }
}
if ($themeMap.Count -eq 3) {
    $counts = $themeMap.GetEnumerator() | ForEach-Object { "$($_.Key)=$($_.Value.Count)" }
    $uniqueCounts = ($themeMap.Values | ForEach-Object { $_.Count } | Select-Object -Unique)
    if ($uniqueCounts.Count -gt 1) {
        $r4ThemeKeys.Add("x:Key count mismatch: " + ($counts -join ', '))
    }
    # Also check symmetric key differences against PremiumLight
    $baseSet = $themeMap['Theme.PremiumLight.xaml']
    foreach ($other in @('Theme.MidnightDark.xaml', 'Theme.Glassmorphism.xaml')) {
        $otherSet = $themeMap[$other]
        foreach ($k in $baseSet) {
            if (-not $otherSet.Contains($k)) { $r4ThemeKeys.Add("Missing in ${other}: $k") }
        }
        foreach ($k in $otherSet) {
            if (-not $baseSet.Contains($k)) { $r4ThemeKeys.Add("Extra in ${other}: $k") }
        }
    }
}

# --- C# Checks (5, 6, 7, 8, 9) ---
foreach ($cf in $allCsFiles) {
    $fileName = [System.IO.Path]::GetFileName($cf)
    $isDialogSvc = ($fileName -ieq 'WpfDialogService.cs')
    $isTxExt = ($fileName -match 'DbContextTransactionExtensions')
    $isMigration = ($cf -match '\\Migrations\\')

    $raw = [System.IO.File]::ReadAllText($cf)

    # 5) Empty catch blocks (multiline)
    if (-not $isMigration) {
        foreach ($m in $rxEmptyCatch.Matches($raw)) {
            $lineNo = ($raw.Substring(0, $m.Index) -split "`n").Length
            Add-Hit $r5EmptyCatch $cf $lineNo 'Empty catch block'
        }
    }

    # 9) async void *Closing without e.Cancel = true
    foreach ($m in $rxAsyncClose.Matches($raw)) {
        $lineNo = ($raw.Substring(0, $m.Index) -split "`n").Length
        $tailLen = [Math]::Min(1200, $raw.Length - $m.Index)
        $snippet = $raw.Substring($m.Index, $tailLen)
        if ($snippet -notmatch 'e\.Cancel\s*=\s*true') {
            Add-Hit $r9AsyncClose $cf $lineNo $m.Value.Trim()
        }
    }

    # Line-by-line C# checks (6, 7, 8)
    $lines = $raw -split "`r?`n"
    for ($i = 0; $i -lt $lines.Length; $i++) {
        $line = $lines[$i]
        $trimmed = $line.TrimStart()
        if ($trimmed.StartsWith('//') -or $trimmed.StartsWith('*')) { continue }
        $lineNo = $i + 1

        # 6) MessageBox.Show outside WpfDialogService.cs
        if (-not $isDialogSvc -and $rxMsgBox.IsMatch($line) -and -not (Test-GuardIgnore $line 'G06')) {
            Add-Hit $r6MsgBox $cf $lineNo $trimmed
        }

        # 7) Bare BeginTransaction / BeginTransactionAsync
        if (-not $isTxExt -and -not $isMigration -and $rxBareTx.IsMatch($line) -and -not (Test-GuardIgnore $line 'G07')) {
            $ctxStart = [Math]::Max(0, $i - 8)
            $ctxBlock = ($lines[$ctxStart..$i] -join "`n")
            if ($ctxBlock -notmatch 'CreateExecutionStrategy') {
                Add-Hit $r7BareTx $cf $lineNo $trimmed
            }
        }

        # 8) ShowDialog outside WpfDialogService.cs (real WPF Window.ShowDialog only; exclude OS file/folder/print dialogs)
        if (-not $isDialogSvc -and $rxShowDlg.IsMatch($line) -and -not (Test-GuardIgnore $line 'G08')) {
            $isOsDialog = $false
            if ($line -match '(?:OpenFileDialog|SaveFileDialog|FolderBrowserDialog|PrintDialog|FileDialog|CommonOpenFileDialog)\b') {
                $isOsDialog = $true
            } elseif ($line -match '\b([A-Za-z_][A-Za-z0-9_]*)\.ShowDialog\s*\(') {
                $varName = $Matches[1]
                $ctxStart = [Math]::Max(0, $i - 35)
                $ctxBlock = ($lines[$ctxStart..$i] -join "`n")
                if ($ctxBlock -match "\b(?:var|OpenFileDialog|SaveFileDialog|FolderBrowserDialog|PrintDialog|FileDialog|CommonOpenFileDialog)\s+$([regex]::Escape($varName))\s*=\s*new\s+(?:[A-Za-z0-9_.]+\.)?(?:OpenFileDialog|SaveFileDialog|FolderBrowserDialog|PrintDialog|FileDialog|CommonOpenFileDialog)\b") {
                    $isOsDialog = $true
                }
            }
            if (-not $isOsDialog) {
                Add-Hit $r8ShowDlg $cf $lineNo $trimmed
            }
        }

        # 14) G14: DateTime.Now in Infrastructure/ or Services/ (excluding Migrations)
        if (-not $isMigration -and ($cf -match '\\(KamatekCrm\.Infrastructure|Services)\\') -and ($line -match '\bDateTime\.Now\b') -and -not (Test-GuardIgnore $line 'G14')) {
            Add-Hit $r14DateNow $cf $lineNo $trimmed
        }

        # 15) G15: Detached entity db.Update(...)
        if (-not $isMigration -and ($line -match '\b(?:_?context|_?db|dbContext)\.[A-Za-z0-9_.]*Update\s*\(') -and -not (Test-GuardIgnore $line 'G15')) {
            Add-Hit $r15DbUpdate $cf $lineNo $trimmed
        }

        # 16) G16: ToListAsync() followed by in-memory .Sum( / .Count( / .Skip(
        if (-not $isMigration -and ($line -match '\.ToListAsync\s*\(') -and -not (Test-GuardIgnore $line 'G16')) {
            $endIdx = [Math]::Min($lines.Length - 1, $i + 2)
            $aggBlock = ($lines[$i..$endIdx] -join ' ')
            if ($aggBlock -match '\.(?:Sum|Count|Skip)\s*\(') {
                Add-Hit $r16MemAgg $cf $lineNo $trimmed
            }
        }
    }
}

# --- 11) G11: Broken XAML Command="{Binding ...}" check across Views ---
$vmDir = Join-Path $wpfRoot 'ViewModels'
$vmCommands = @{}
$vmBaseClass = @{}
$allCommands = New-Object 'System.Collections.Generic.HashSet[string]' ([System.StringComparer]::Ordinal)

$rxCmdProp  = [regex]'\b(?:I?RelayCommand|I?AsyncRelayCommand|ICommand)(?:<[^>]+>)?\s+([A-Za-z_][A-Za-z0-9_]*)\b'
$rxRelayMtd = [regex]'\[RelayCommand(?:\([^\]]*\))?\]\s*(?:\[[^\]]+\]\s*)*(?:public|private|internal|protected)\s+(?:async\s+)?(?:(?:System\.Threading\.Tasks\.)?Task(?:<[^>]+>)?|void)\s+([A-Za-z_][A-Za-z0-9_]*)\s*\('
$rxClassDecl = [regex]'\bclass\s+([A-Za-z_][A-Za-z0-9_]*)\s*:\s*([A-Za-z0-9_.]+)'

if (Test-Path $vmDir) {
    $vmFiles = [System.IO.Directory]::GetFiles($vmDir, '*.cs', [System.IO.SearchOption]::AllDirectories) |
        Where-Object { $_ -notmatch $skipDirRegex }
    foreach ($vf in $vmFiles) {
        $vname = [System.IO.Path]::GetFileNameWithoutExtension($vf)
        $vmKey = ($vname -split '\.')[0]
        if (-not $vmCommands.ContainsKey($vmKey)) {
            $vmCommands[$vmKey] = New-Object 'System.Collections.Generic.HashSet[string]' ([System.StringComparer]::Ordinal)
        }
        $vtxt = [System.IO.File]::ReadAllText($vf)
        foreach ($cm in $rxClassDecl.Matches($vtxt)) {
            $cls = $cm.Groups[1].Value
            $baseRaw = ($cm.Groups[2].Value -split '\.')[-1]
            if ($cls -eq $vmKey -and -not $vmBaseClass.ContainsKey($vmKey)) {
                $vmBaseClass[$vmKey] = $baseRaw
            }
        }
        foreach ($m in $rxCmdProp.Matches($vtxt)) {
            $cn = $m.Groups[1].Value
            [void]$vmCommands[$vmKey].Add($cn)
            [void]$allCommands.Add($cn)
        }
        foreach ($m in $rxRelayMtd.Matches($vtxt)) {
            $mn = $m.Groups[1].Value
            if ($mn.EndsWith('Async')) { $mn = $mn.Substring(0, $mn.Length - 5) }
            $cn = "${mn}Command"
            [void]$vmCommands[$vmKey].Add($cn)
            [void]$allCommands.Add($cn)
        }
    }
}

function Test-VmHasCommand([string]$VmKey, [string]$CmdName) {
    $cur = $VmKey
    $hops = 0
    while ($cur -and $hops -lt 6) {
        if ($vmCommands.ContainsKey($cur) -and $vmCommands[$cur].Contains($CmdName)) { return $true }
        if ($vmBaseClass.ContainsKey($cur)) { $cur = $vmBaseClass[$cur] } else { break }
        $hops++
    }
    return $false
}

$rxCmdBind = [regex]'(?:^|\s)(?:Command|AddNoteCommand)\s*=\s*"\{Binding\s+([^}]+)\}"'
$rxDtOpen  = [regex]'<DataTemplate\b([^>]*)>'
$rxDtType  = [regex]'DataType\s*=\s*"\{x:Type\s+(?:[A-Za-z0-9_]+:)?([A-Za-z0-9_]+)\}"'

foreach ($xf in $viewXamls) {
    $xBase = [System.IO.Path]::GetFileNameWithoutExtension($xf)
    $stem = [regex]::Replace($xBase, '(View|Window|Modal|Control|Dialog)$', '')
    $vmKey = "${stem}ViewModel"
    $hasMatchedVm = $vmCommands.ContainsKey($vmKey)

    $xLines = [System.IO.File]::ReadAllLines($xf)
    $isUserControl = ($xLines.Length -gt 0 -and ($xLines[0..([Math]::Min(5, $xLines.Length - 1))] -join ' ') -match '<UserControl\b')
    $inCmt = $false
    $dtStack = New-Object 'System.Collections.Generic.Stack[string]'
    for ($i = 0; $i -lt $xLines.Length; $i++) {
        $xl = $xLines[$i]
        if ($inCmt) { if ($xl -match '-->') { $inCmt = $false }; continue }
        if ($xl -match '<!--' -and $xl -notmatch '-->') { $inCmt = $true; continue }
        $clean = [regex]::Replace($xl, '<!--.*?-->', '')

        foreach ($dm in $rxDtOpen.Matches($clean)) {
            $attrs = $dm.Groups[1].Value
            if ($attrs.TrimEnd().EndsWith('/')) { continue }
            $tm = $rxDtType.Match($attrs)
            if ($tm.Success) { $dtStack.Push($tm.Groups[1].Value) } else { $dtStack.Push('') }
        }

        # 13) G13: UserControl DataTemplate referencing AncestorType=Window
        if ($isUserControl -and $dtStack.Count -gt 0 -and ($clean -match 'AncestorType\s*=\s*(?:\{x:Type\s+)?Window\b') -and -not (Test-GuardIgnore $xl 'G13')) {
            Add-Hit $r13AncWindow $xf ($i + 1) $clean.Trim()
        }

        if (-not (Test-GuardIgnore $xl 'G11')) {
            foreach ($m in $rxCmdBind.Matches($clean)) {
                $expr = $m.Groups[1].Value.Trim()
                if ($expr -match 'ElementName=') { continue }
                $path = ($expr -split ',')[0].Trim()
                $path = [regex]::Replace($path, '^Path=', '').Trim()
                if ([string]::IsNullOrWhiteSpace($path)) { continue }

                $isParentDc = $false
                if ($path.StartsWith('DataContext.')) {
                    $path = $path.Substring('DataContext.'.Length)
                    $isParentDc = $true
                }
                if ($expr -match 'RelativeSource' -and -not $isParentDc) { continue }
                if ($path.Contains('.')) { continue }

                # Resolve active DataContext target (View VM vs typed DataTemplate VM vs untyped item DataTemplate)
                $targetVm = $null
                $checkGlobal = $false
                if ($dtStack.Count -gt 0 -and -not $isParentDc) {
                    $dtType = $dtStack.Peek()
                    if ([string]::IsNullOrEmpty($dtType)) {
                        # Untyped DataTemplate binds to collection item DTO/wrapper, not View VM
                        continue
                    } elseif ($vmCommands.ContainsKey($dtType)) {
                        $targetVm = $dtType
                    } else {
                        # Typed model DataTemplate (e.g., model DTO / service) -> G12 WARN instead of silent skip
                        if (-not (Test-GuardIgnore $xl 'G12')) {
                            Add-Hit $r12UnmatchedDc $xf ($i + 1) "$path (DataTemplate DataType=$dtType unmatched VM)"
                        }
                        continue
                    }
                } elseif ($hasMatchedVm) {
                    $targetVm = $vmKey
                } else {
                    if (-not (Test-GuardIgnore $xl 'G12')) {
                        Add-Hit $r12UnmatchedDc $xf ($i + 1) "$path (View $xBase has no matched $vmKey)"
                    }
                    $checkGlobal = $true
                }

                $exists = if ($checkGlobal) { $allCommands.Contains($path) } else { Test-VmHasCommand $targetVm $path }
                if (-not $exists) {
                    $vmLabel = if ($targetVm) { $targetVm } else { 'GlobalVMs' }
                    Add-Hit $r11BrokenCmd $xf ($i + 1) "$path (missing in $vmLabel)"
                }
            }
        }

        $closeCount = ([regex]::Matches($clean, '</DataTemplate>')).Count
        for ($c = 0; $c -lt $closeCount; $c++) {
            if ($dtStack.Count -gt 0) { [void]$dtStack.Pop() }
        }
    }
}

$sw.Stop()

$checks = @(
    [pscustomobject]@{ ID='G01'; Sev='CRIT'; Rule='Hardcoded #hex in Views/*.xaml';       Hits=$r1Hex }
    [pscustomobject]@{ ID='G02'; Sev='CRIT'; Rule='{StaticResource ...Brush} in Views';  Hits=$r2StatBrush }
    [pscustomobject]@{ ID='G03'; Sev='CRIT'; Rule='Undefined {StaticResource} in Views'; Hits=$r3UndefRes }
    [pscustomobject]@{ ID='G04'; Sev='CRIT'; Rule='Theme x:Key parity mismatch';         Hits=$r4ThemeKeys }
    [pscustomobject]@{ ID='G05'; Sev='CRIT'; Rule='Empty catch blocks (*.cs)';           Hits=$r5EmptyCatch }
    [pscustomobject]@{ ID='G06'; Sev='CRIT'; Rule='MessageBox.Show outside DialogSvc';   Hits=$r6MsgBox }
    [pscustomobject]@{ ID='G07'; Sev='CRIT'; Rule='Bare BeginTransaction(Async)';        Hits=$r7BareTx }
    [pscustomobject]@{ ID='G08'; Sev='WARN'; Rule='ShowDialog outside WpfDialogService'; Hits=$r8ShowDlg }
    [pscustomobject]@{ ID='G09'; Sev='CRIT'; Rule='async void *Closing w/o e.Cancel';    Hits=$r9AsyncClose }
    [pscustomobject]@{ ID='G10'; Sev='WARN'; Rule='DropShadowEffect near TextBlock';     Hits=$r10Shadow }
    [pscustomobject]@{ ID='G11'; Sev='WARN'; Rule='Broken XAML Command="{Binding ...}"';   Hits=$r11BrokenCmd }
    [pscustomobject]@{ ID='G12'; Sev='WARN'; Rule='Unmatched DataContext VM in XAML';      Hits=$r12UnmatchedDc }
    [pscustomobject]@{ ID='G13'; Sev='WARN'; Rule='UserControl DataTemplate Ancestor=Win'; Hits=$r13AncWindow }
    [pscustomobject]@{ ID='G14'; Sev='WARN'; Rule='DateTime.Now in Infra/Services';        Hits=$r14DateNow }
    [pscustomobject]@{ ID='G15'; Sev='WARN'; Rule='Detached db.Update(...) call';          Hits=$r15DbUpdate }
    [pscustomobject]@{ ID='G16'; Sev='WARN'; Rule='In-memory Sum/Count/Skip post-ToList';  Hits=$r16MemAgg }
)

Write-Host "=== KAMATEK STATIC GUARD ($($sw.ElapsedMilliseconds) ms | $($viewXamls.Count) views, $($allCsFiles.Count) .cs) ===" -ForegroundColor Cyan
$checks | Select-Object ID, Sev, @{N='Count';E={$_.Hits.Count}}, Rule | Format-Table -AutoSize

$critTotal = 0
$warnTotal = 0
foreach ($c in $checks) {
    $cnt = $c.Hits.Count
    if ($c.Sev -eq 'CRIT') { $critTotal += $cnt } else { $warnTotal += $cnt }
    if ($cnt -gt 0) {
        $color = if ($c.Sev -eq 'CRIT') { 'Red' } else { 'Yellow' }
        Write-Host "[$($c.ID) $($c.Sev)] $($c.Rule) ($cnt)" -ForegroundColor $color
        $limit = if ($ShowAll) { $cnt } else { [Math]::Min($cnt, $MaxSamples) }
        for ($k = 0; $k -lt $limit; $k++) {
            Write-Host "  - $($c.Hits[$k])"
        }
        if (-not $ShowAll -and $cnt -gt $MaxSamples) {
            Write-Host "  ... +$($cnt - $MaxSamples) more (use -ShowAll)"
        }
    }
}

Write-Host "SUMMARY: CRIT=$critTotal | WARN=$warnTotal | IGNORED=$($script:ignoredTotal) | Time=$($sw.ElapsedMilliseconds)ms" -ForegroundColor $(if ($critTotal -gt 0) { 'Red' } else { 'Green' })
# --- CodeMap auto-refresh (silent; never affects exit code) ---
try {
    $codemapScript = Join-Path $Root 'scripts\codemap.py'
    $py = Get-Command python -ErrorAction SilentlyContinue
    if ($py -and (Test-Path $codemapScript)) {
        & $py.Source $codemapScript build --quiet 2>$null | Out-Null
    }
} catch { }

if ($critTotal -gt 0) { exit 1 } else { exit 0 }
