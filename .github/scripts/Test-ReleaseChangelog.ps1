# Shared by release preparation and CI. Dot-source to use the pure candidate/validation helpers.
[CmdletBinding()]
param([string]$Tag, [string]$ChangelogPath = 'CHANGELOG.md')

function Get-ReleaseHeadingDate([string]$Tag) {
    if ($Tag -cnotmatch '\Av1\.0\.([0-9]{6})-([1-9][0-9]*)\z') { throw "Invalid version tag: $Tag" }
    $stamp = $Matches[1]
    $number = 0
    if (-not [int]::TryParse($Matches[2], [Globalization.NumberStyles]::None,
        [Globalization.CultureInfo]::InvariantCulture, [ref]$number)) { throw "Release sequence exceeds Int32: $Tag" }
    $date = [datetime]::ParseExact("20$stamp", 'yyyyMMdd', [Globalization.CultureInfo]::InvariantCulture)
    return $date.ToString('yyyy-MM-dd', [Globalization.CultureInfo]::InvariantCulture)
}

function Get-NextReleaseTag([datetime]$Date, [string[]]$Tags) {
    $dayPrefix = 'v1.0.' + $Date.ToString('yyMMdd', [Globalization.CultureInfo]::InvariantCulture)
    $prefix = $dayPrefix + '-'
    $max = 0
    foreach ($item in $Tags) {
        if ($item.StartsWith($dayPrefix, [StringComparison]::Ordinal)) {
            $null = Get-ReleaseHeadingDate $item
            $max = [Math]::Max($max, [int]$item.Substring($prefix.Length))
        }
    }
    if ($max -eq [int]::MaxValue) { throw "No remaining sequence for $prefix" }
    return $prefix + ($max + 1).ToString([Globalization.CultureInfo]::InvariantCulture)
}

function Get-RemoteReleaseCandidate([string]$Remote) {
    $refs = @(git -c credential.interactive=false ls-remote --tags --refs $Remote 'refs/tags/v*')
    if ($LASTEXITCODE -ne 0) { throw 'Cannot refresh public release tags.' }
    $names = @(foreach ($row in $refs) {
        if ($row -cnotmatch '\A[0-9a-f]+\trefs/tags/(v.+)\z') { throw 'Malformed remote tag advertisement.' }
        $Matches[1]
    })
    return Get-NextReleaseTag (Get-Date) $names
}

function Assert-RemoteTaggedHead([string]$Remote, [string]$Head, [string[]]$LocalTags) {
    if ($Head -cnotmatch '\A(?:[0-9a-f]{40}|[0-9a-f]{64})\z' -or -not $LocalTags.Count) {
        throw 'No version-tagged HEAD to verify.'
    }
    # Include peeled refs: an annotated tag's object ID is not its target commit.
    $rows = @(git -c credential.interactive=false ls-remote --tags $Remote 'refs/tags/v*')
    if ($LASTEXITCODE -ne 0) { throw 'Cannot confirm previously published tags.' }
    $refs = [Collections.Generic.Dictionary[string,string]]::new([StringComparer]::Ordinal)
    foreach ($row in $rows) {
        if ($row -cnotmatch '\A([0-9a-f]{40}|[0-9a-f]{64})\t(refs/tags/v.+)\z') {
            throw 'Malformed remote tag advertisement.'
        }
        if ($refs.ContainsKey($Matches[2])) { throw 'Duplicate remote tag advertisement.' }
        $refs.Add($Matches[2], $Matches[1])
    }
    foreach ($tag in $LocalTags) {
        $null = Get-ReleaseHeadingDate $tag
        $ref = "refs/tags/$tag"
        $peeled = $ref + '^{}'
        if (-not $refs.ContainsKey($ref)) { throw "Local tag $tag is not published. Inspect the remote; do not retag." }
        $localObject = git rev-parse --verify $ref
        if ($LASTEXITCODE -ne 0 -or $refs[$ref] -cne $localObject) {
            throw "Local and public tag objects differ for $tag. Inspect the remote."
        }
        $target = if ($refs.ContainsKey($peeled)) { $refs[$peeled] } else { $refs[$ref] }
        if ($target -cne $Head) { throw "Public tag $tag does not identify prepared HEAD. Inspect the remote." }
    }
}

# Raw HTML visibility and image rendering are not reliable changelog text evidence.
function Test-VisibleReleaseBullet([string]$Text) {
    if ($Text -match '<(?:/?[A-Za-z][A-Za-z0-9-]*(?:\s|/?>)|[!?])' -or $Text.Contains('![')) {
        return $false
    }
    # A link-reference definition has no display text, even with a destination or title.
    if ($Text -match '^[ \t]*\[(?:\\.|[^\[\]\\])+\]:') { return $false }
    # Count link display labels, never their non-visible targets or reference identifiers.
    $visible = $Text -replace '\[([^\[\]]*)\]\((?:\\.|[^()\\]|\((?:\\.|[^()\\])*\))*\)', '$1'
    $visible = $visible -replace '\[([^\[\]]*)\]\[[^\[\]]*\]', '$1'
    $visible = [Net.WebUtility]::HtmlDecode($visible)
    # Unknown named entities and invisible spacing/control/format characters alone do not prove text.
    $visible = $visible -replace '&[A-Za-z][A-Za-z0-9]+;', ''
    $visible = $visible -replace '[\s\p{Cc}\p{Cf}\x60*_~\[\]()#]', ''
    return -not [string]::IsNullOrWhiteSpace($visible)
}

function Assert-FrozenReleaseTag([string]$Frozen, [string]$Current) {
    $null = Get-ReleaseHeadingDate $Frozen
    if ($Frozen -cne $Current) { throw "Release candidate changed: prepared $Frozen, current $Current. Prepare again." }
}

function Get-ReleaseGitBlob([string]$Root, [string]$Object) {
    if ($Object -cnotmatch '\A(?:HEAD|[0-9a-f]{40,64})?:(?:CHANGELOG\.md|\.github/scripts/Test-ReleaseChangelog\.ps1)\z') { throw 'Invalid release object.' }
    $start = [Diagnostics.ProcessStartInfo]::new('git', ('cat-file blob ' + $Object))
    $start.WorkingDirectory = $Root; $start.UseShellExecute = $false
    $start.RedirectStandardOutput = $true
    $process = [Diagnostics.Process]::Start($start)
    $stream = [IO.MemoryStream]::new()
    try {
        $process.StandardOutput.BaseStream.CopyTo($stream)
        $process.WaitForExit()
        if ($process.ExitCode -ne 0) { throw "Missing release object: $Object" }
        return ,$stream.ToArray()
    } finally { $stream.Dispose(); $process.Dispose() }
}

# This is a conservative raw-markup boundary check, not an HTML renderer.
# A raw block cannot supply version headings or bullets, including one opened
# before the intended version. Unbalanced or ambiguous markup is rejected.
function Update-ReleaseHtmlScope([string]$Line, [Collections.Generic.Stack[string]]$OpenTags) {
    $offset = 0
    $sawMarkup = $OpenTags.Count -gt 0
    $startPattern = [regex]'<(?:/?[A-Za-z][A-Za-z0-9-]*(?=[ \t/>]|$)|[!?])'
    $tagPattern = [regex]'\G<(?<end>/)?(?<name>[A-Za-z][A-Za-z0-9-]*)(?=[ \t/>])(?:[^<>"'']|"[^"]*"|''[^'']*'')*>'
    while ($offset -lt $Line.Length) {
        if ($OpenTags.Count -and $OpenTags.Peek() -in 'script','style','pre','textarea') {
            $endPattern = [regex]::new('</' + [regex]::Escape($OpenTags.Peek()) + '[ \t]*>', [Text.RegularExpressions.RegexOptions]::IgnoreCase)
            $endMatch = $endPattern.Match($Line, $offset)
            if (-not $endMatch.Success) { return $true }
            [void]$OpenTags.Pop()
            $offset = $endMatch.Index + $endMatch.Length
            continue
        }
        $start = $startPattern.Match($Line, $offset)
        if (-not $start.Success) { break }
        $sawMarkup = $true
        $tag = $tagPattern.Match($Line, $start.Index)
        if (-not $tag.Success) { throw 'Ambiguous raw HTML boundary.' }
        $name = $tag.Groups['name'].Value.ToLowerInvariant()
        if ($tag.Groups['end'].Success) {
            if (-not $OpenTags.Count -or $OpenTags.Peek() -cne $name) { throw 'Unbalanced raw HTML block.' }
            [void]$OpenTags.Pop()
        } elseif ($name -notin 'area','base','br','col','embed','hr','img','input','link','meta','param','source','track','wbr') {
            # HTML does not self-close non-void elements simply because they use "/>".
            $OpenTags.Push($name)
        }
        $offset = $tag.Index + $tag.Length
    }
    return $sawMarkup
}

function Assert-ReleaseChangelog([string]$Tag, [byte[]]$Bytes) {
    $date = Get-ReleaseHeadingDate $Tag
    $version = $Tag.Substring(1)
    $encoding = [Text.UTF8Encoding]::new($false, $true)
    $document = $encoding.GetString($Bytes).TrimStart([char]0xfeff).Replace([string][char]13 + [char]10, [string][char]10)
    $versionHeading = '^ {0,3}##[ \t]+\[' + [regex]::Escape($version) + '\]'
    $exact = "## [$version] - $date"
    $occurrences = 0; $inTarget = $false; $allowed = $false; $hasBullet = $false; $rawBlock = $false
    $comment = $false; $fence = ''
    $htmlScope = [Collections.Generic.Stack[string]]::new()
    foreach ($raw in ($document -split "\n")) {
        # Script/style/pre/textarea contents are raw text: neither fences nor
        # apparent HTML comments open a Markdown scope inside them.
        if ($htmlScope.Count -and $htmlScope.Peek() -in 'script','style','pre','textarea') {
            $null = Update-ReleaseHtmlScope $raw $htmlScope
            continue
        }
        if ($fence) {
            if ($raw -cmatch ('^ {0,3}' + [regex]::Escape([string]$fence[0]) + '{' + $fence.Length + ',}[ \t]*$')) { $fence = '' }
            continue
        }
        if (-not $htmlScope.Count -and -not $comment -and $raw -cmatch '^ {0,3}((?:\x60{3,})|(?:~{3,}))') { $fence = $Matches[1]; continue }
        $line = ''; $offset = 0
        while ($offset -lt $raw.Length) {
            if ($comment) {
                $end = $raw.IndexOf('-->', $offset, [StringComparison]::Ordinal)
                if ($end -lt 0) { break }
                $comment = $false; $offset = $end + 3
            } else {
                $begin = $raw.IndexOf('<!--', $offset, [StringComparison]::Ordinal)
                if ($begin -lt 0) { $line += $raw.Substring($offset); break }
                $line += $raw.Substring($offset, $begin - $offset) + ' '
                $comment = $true; $offset = $begin + 4
            }
        }
        # In real Markdown, inline code spans show their tags literally. Ignore
        # these spans only when tracking markup boundaries, not when reading headings.
        $markupLine = if ($htmlScope.Count) { $line } else { $line -replace '(?<!\x60)(\x60+)(?!\x60).*?\1(?!\x60)', '' }
        if ($htmlScope.Count -or $markupLine.Contains('<')) {
            if (Update-ReleaseHtmlScope $markupLine $htmlScope) {
                if ($inTarget -and ($htmlScope.Count -or $line -match '^ {0,3}<')) { $rawBlock = $true }
                continue
            }
        }
        if ($line -cmatch '^ {0,3}#{1,2}(?:[ \t]|$)') {
            $inTarget = $line -ceq $exact
            $allowed = $false
            if ($line -cmatch $versionHeading) { $occurrences++ }
        } elseif ($inTarget -and $line -cmatch '^ {0,3}#{3}(?:[ \t]|$)') {
            $allowed = $line -cmatch '^### (Added|Changed|Fixed|Removed & Deprecated|Security)[ \t]*$'
        } elseif ($inTarget -and $allowed -and $line.StartsWith('- ', [StringComparison]::Ordinal)) {
            if (Test-VisibleReleaseBullet ($line.Substring(2))) { $hasBullet = $true }
        }
    }
    if ($comment -or $fence -or $htmlScope.Count) { throw 'Unclosed Markdown fence, HTML comment or raw HTML block.' }
    if ($occurrences -ne 1 -or $rawBlock -or -not $hasBullet) { throw "Expected exactly one $exact with a visible release bullet." }
}

if ($MyInvocation.InvocationName -ne '.') {
    $ErrorActionPreference = 'Stop'
    Assert-ReleaseChangelog $Tag ([IO.File]::ReadAllBytes((Resolve-Path -LiteralPath $ChangelogPath -ErrorAction Stop).ProviderPath))
    Write-Output "PASS: release changelog $Tag"
}
