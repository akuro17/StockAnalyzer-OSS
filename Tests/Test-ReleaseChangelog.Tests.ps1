# Offline, in-memory release-contract fixtures. No repository changes or release commands.
[CmdletBinding()]
param([string]$FixtureDirectory, [string]$YamlAssemblyPath, [string]$PreparationScript, [string]$UploadScript)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
. (Join-Path $root '.github/scripts/Test-ReleaseChangelog.ps1')
$tag = 'v1.0.270101-1'
$heading = '## [1.0.270101-1] - 2027-01-01'
$nl = [string][char]10
$good = $heading + $nl + '### Changed' + $nl + '- A visible entry.'
$utf = [Text.UTF8Encoding]::new($false, $true)
$passed = 0
function Test-Case([string]$Name, [bool]$Expected, [scriptblock]$Run) {
    $ok = $true; $reason = ''
    try { & $Run | Out-Null } catch { $ok = $false; $reason = $_.Exception.Message }
    if ($ok -ne $Expected) { throw "$Name expected=$Expected actual=$ok $reason" }
    $script:passed++
    Write-Output "PASS $Name"
}
function Test-Text([string]$Name, [bool]$Expected, [string]$Body, [string]$Candidate = 'v1.0.270101-1') {
    Test-Case $Name $Expected { Assert-ReleaseChangelog $Candidate ($utf.GetBytes($Body)) }
}
Test-Text 'LF' $true $good
Test-Text 'CRLF' $true ($good.Replace($nl, [string][char]13 + [char]10))
foreach ($category in 'Added','Changed','Fixed','Removed & Deprecated','Security') { Test-Text $category $true ($good.Replace('Changed',$category)) }
Test-Text 'valid leap day' $true ($good.Replace('270101','280229').Replace('2027-01-01','2028-02-29')) 'v1.0.280229-1'
Test-Text 'no final newline, EOF scope' $true $good.TrimEnd()
Test-Text 'comment in real bullet' $true ($good.Replace('A visible entry.','<!-- hidden -->Kept'))
Test-Text 'duplicate' $false ($good+$nl+$good)
Test-Text 'duplicate token wrong date' $false ($good+$nl+$heading.Replace('2027-01-01','2027-01-02'))
Test-Text 'wrong date' $false ($good.Replace('2027-01-01','2027-01-02'))
Test-Text 'wrong prefix 1 vs 10' $false ($good.Replace('270101-1]','270101-10]'))
Test-Text 'wrong heading level' $false ('#'+$good)
Test-Text 'neighbor level 1' $false ($heading+$nl+'# New'+$nl+'### Fixed'+$nl+'- Other.')
Test-Text 'neighbor level 2' $false ($heading+$nl+'## Other'+$nl+'### Fixed'+$nl+'- Other.')
Test-Text 'changed to unrelated category' $false ($good.Replace('### Changed',('### Changed'+$nl+'### Other')))
Test-Text 'no category' $false ($good.Replace('### Changed',''))
Test-Text 'Unreleased' $false ($good.Replace($heading,'## [Unreleased]'))
Test-Text 'history gap' $false ($good.Replace($heading,('## History gap: '+$tag)))
Test-Text 'nested bullet' $false ($good.Replace('- A','  - A'))
Test-Text 'empty bullet' $false ($good.Replace('A visible entry.','  '))
Test-Text 'link alone' $false ($good.Replace('- A visible entry.','[documentation](guide.md)'))
Test-Text 'comments-only bullet' $false ($good.Replace('A visible entry.','<!-- a --> <!-- b -->'))
Test-Text 'nbsp entity only' $false ($good.Replace('A visible entry.','&nbsp;'))
Test-Text 'numeric space entity only' $false ($good.Replace('A visible entry.','&#32;'))
Test-Text 'hexadecimal zero-width entity only' $false ($good.Replace('A visible entry.','&#x200B;'))
Test-Text 'named hidden entity only' $false ($good.Replace('A visible entry.','&ZeroWidthSpace;'))
Test-Text 'hidden raw HTML only' $false ($good.Replace('A visible entry.','<span hidden>Not visible</span>'))
Test-Text 'raw HTML display none only' $false ($good.Replace('A visible entry.','<div style="display:none">hidden</div>'))
Test-Text 'raw HTML script-like content' $false ($good.Replace('A visible entry.','<script>not text</script>'))
Test-Text 'ambiguous raw HTML block' $false ($good.Replace('- A visible entry.',('<div hidden>'+$nl+'- A visible entry.'+$nl+'</div>')))
Test-Text 'HTML image only' $false ($good.Replace('A visible entry.','<img alt="Not an entry" src="image.png">'))
Test-Text 'Markdown image only' $false ($good.Replace('A visible entry.','![Not an entry](image.png)'))
Test-Text 'markup only' $false ($good.Replace('A visible entry.','**__~~'))
Test-Text 'empty Markdown link' $false ($good.Replace('A visible entry.','[](https://example.org)'))
Test-Text 'ordinary entity text' $true ($good.Replace('A visible entry.','Changes &amp; fixes.'))
Test-Text 'ordinary non-breaking space' $true ($good.Replace('A visible entry.','Added&nbsp;text.'))
Test-Text 'Markdown link label' $true ($good.Replace('A visible entry.','[Visible release note](guide.md)'))
Test-Text 'raw HTML bullet does not cancel ordinary bullet' $true ($good+$nl+'- <span hidden>hidden</span>')
Test-Text 'reference definition only' $false ($good.Replace('A visible entry.','[ref]: https://example.org'))
Test-Text 'reference definition with indentation and title' $false ($good.Replace('A visible entry.','  [ref]: <https://example.org> "Title"'))
Test-Text 'reference definition with following title' $false ($good.Replace('A visible entry.',('[ref]: https://example.org'+$nl+'  "Title"')))
Test-Text 'reference definition with escaped label' $false ($good.Replace('A visible entry.','[ref\[tag\]]: https://example.org'))
Test-Text 'visible reference link and separated reference definition' $true ($good.Replace('A visible entry.','[Visible note][ref]')+$nl+$nl+'[ref]: https://example.org')
$otherHeading = '## [1.0.261231-1] - 2026-12-31'
Test-Text 'script opened before candidate' $false ('<script>'+$nl+$good+$nl+$otherHeading+$nl+'</script>')
Test-Text 'style opened before candidate' $false ('<style>'+$nl+$good+$nl+'</style>')
Test-Text 'textarea opened before candidate' $false ('<textarea>'+$nl+$good+$nl+'</textarea>')
Test-Text 'hidden div opened before candidate' $false ('<div hidden>'+$nl+$nl+$good+$nl+'</div>')
Test-Text 'nested hidden div remains open' $false ('<div hidden>'+$nl+'<div>nested</div>'+$nl+$good+$nl+'</div>')
Test-Text 'misleading slash does not close script' $false ('<script/>'+$nl+$good+$nl+'</script>')
Test-Text 'unclosed HTML before candidate' $false ('<div hidden>'+$nl+$good)
Test-Text 'HTML comment inside hidden block cannot close it' $false ('<div hidden>'+$nl+'<!-- </div> -->'+$nl+$good+$nl+'</div>')
Test-Text 'script closed before visible candidate' $true ('<script>'+$nl+'// hidden'+$nl+'</script>'+$nl+$nl+$good)
Test-Text 'closed hidden HTML before visible candidate' $true ('<div hidden><span>hidden</span></div>'+$nl+$nl+$good)
Test-Text 'hidden duplicate heading before actual visible section' $true ('<style>'+$nl+$good+$nl+'</style>'+$nl+$nl+$good)
Test-Text 'ambiguous multiline tag before candidate fails closed' $false ('<div'+$nl+' hidden>'+$nl+$good+$nl+'</div>')
Test-Text 'unclosed HTML after valid candidate' $false ($good+$nl+$otherHeading+$nl+'<div hidden>')
Test-Text 'literal inline code tag before candidate' $true (([char]96+'<div>'+[char]96)+$nl+$nl+$good)
Test-Text 'html tag only' $false ($good.Replace('A visible entry.','<i></i>'))
Test-Text 'complete section in comment' $false ('<!--'+$nl+$good+$nl+'-->')
Test-Text 'unclosed comment after valid section' $false ($good+$nl+'<!-- trailing')
foreach ($char in @([string][char]96,'~')) {
    $f = $char * 4
    Test-Text "fenced $char" $false ('   '+$f+'md'+$nl+$good+$nl+'   '+$f+$char)
    Test-Text "short closer $char" $false ($f+$nl+($char*3)+$nl+$good+$nl+$f)
    Test-Text "unclosed $char" $false ($good+$nl+$f)
    Test-Text "fenced comments $char" $true ($f+$nl+'<!--'+$nl+$f+$nl+$good)
    Test-Text "wrong fence family $char" $false ($good+$nl+$f+$nl+$(if($char -eq '~'){[string][char]96*4}else{'~~~~'}))
}
foreach ($bad in 'v1.0.270229-1','v1.0.271301-1','v1.0.270101-0','v1.0.270101-01','v1.0.270101-2147483648','V1.0.270101-1',('v1.0.270101-'+[char]0xff11),"v1.0.270101-1$nl") {
    Test-Case "bad tag $($bad.TrimEnd())" $false { Get-ReleaseHeadingDate $bad }
}
Test-Case 'Int32 maximum tag' $true { Get-ReleaseHeadingDate 'v1.0.270101-2147483647' }
Test-Case 'invalid UTF8' $false { Assert-ReleaseChangelog $tag ([byte[]]($utf.GetBytes($good)+0xff)) }
$day = [datetime]::new(2027,1,1)
Test-Case 'first candidate' $true { if ((Get-NextReleaseTag $day @('v1.0.261231-7')) -cne $tag) { throw 'wrong first' } }
Test-Case 'numeric order' $true { if ((Get-NextReleaseTag $day @('v1.0.270101-11','v1.0.270101-2')) -cne 'v1.0.270101-12') { throw 'not max+1' } }
foreach ($name in '01','x','0','2147483648','2147483647') {
    Test-Case "unusable same-day suffix $name" $false { Get-NextReleaseTag $day @("v1.0.270101-$name") }
}
Test-Case 'missing same-day separator' $false { Get-NextReleaseTag $day @('v1.0.270101') }
Test-Text 'autolink is visible bullet text' $true ($good.Replace('A visible entry.','<https://example.org>'))
Test-Text 'level-four retains parent category' $true ($good.Replace('### Changed',('### Changed'+$nl+'#### Details')))
Test-Case 'unchanged freeze' $true { Assert-FrozenReleaseTag $tag (Get-NextReleaseTag $day @()) }
Test-Case 'concurrent same-day tag' $false { Assert-FrozenReleaseTag $tag (Get-NextReleaseTag $day @($tag)) }
Test-Case 'date changed' $false { Assert-FrozenReleaseTag $tag (Get-NextReleaseTag $day.AddDays(1) @()) }
Test-Case 'failed tag refresh' $false {
    function git { $global:LASTEXITCODE = 1 }
    try { Get-RemoteReleaseCandidate 'offline' } finally { Remove-Item function:git }
}
Test-Case 'malformed tag advertisement' $false {
    function git { $global:LASTEXITCODE = 0; 'not a git tag row' }
    try { Get-RemoteReleaseCandidate 'offline' } finally { Remove-Item function:git }
}
if ($FixtureDirectory) {
    # Caller supplies an empty private fixture directory. Do not reuse a checkout.
    $dir = (Resolve-Path -LiteralPath $FixtureDirectory).ProviderPath
    if (@(Get-ChildItem -LiteralPath $dir -Force).Count) { throw 'Fixture directory must be empty.' }
    $scripts = [IO.Directory]::CreateDirectory((Join-Path $dir '.github/scripts'))
    $emptyTemplate = [IO.Directory]::CreateDirectory((Join-Path $dir 'template'))
    git -C $dir init --quiet ("--template=" + $emptyTemplate.FullName)
    if ($LASTEXITCODE -ne 0) { throw 'Cannot initialize isolated fixture.' }
    [IO.File]::WriteAllBytes((Join-Path $dir 'CHANGELOG.md'),$utf.GetBytes($good))
    Copy-Item -LiteralPath (Join-Path $root '.github/scripts/Test-ReleaseChangelog.ps1') -Destination $scripts.FullName
    git -C $dir -c core.autocrlf=false add -- CHANGELOG.md .github/scripts/Test-ReleaseChangelog.ps1
    if ($LASTEXITCODE -ne 0) { throw 'Cannot stage isolated fixture.' }
    Test-Case 'raw git index changelog accepted' $true { Assert-ReleaseChangelog $tag (Get-ReleaseGitBlob $dir ':CHANGELOG.md') }
    Test-Case 'shared validator present in staged tree' $true {
        $b = Get-ReleaseGitBlob $dir ':.github/scripts/Test-ReleaseChangelog.ps1'
        if (-not [Collections.StructuralComparisons]::StructuralEqualityComparer.Equals($b,[IO.File]::ReadAllBytes((Join-Path $root '.github/scripts/Test-ReleaseChangelog.ps1')))) { throw 'Staged validator mismatch.' }
    }
    [IO.File]::WriteAllBytes((Join-Path $dir 'CHANGELOG.md'),$utf.GetBytes($good.Replace('### Changed','### Other')))
    git -C $dir -c core.autocrlf=false add -- CHANGELOG.md
    if ($LASTEXITCODE -ne 0) { throw 'Cannot stage negative fixture.' }
    [IO.File]::WriteAllBytes((Join-Path $dir 'CHANGELOG.md'),$utf.GetBytes($good))
    Test-Case 'good working copy cannot repair invalid index' $false { Assert-ReleaseChangelog $tag (Get-ReleaseGitBlob $dir ':CHANGELOG.md') }
}
if ($YamlAssemblyPath) {
    Add-Type -Path (Resolve-Path -LiteralPath $YamlAssemblyPath).ProviderPath
    $yaml = [YamlDotNet.RepresentationModel.YamlStream]::new()
    $yaml.Load([IO.StringReader]::new([IO.File]::ReadAllText((Join-Path $root '.github/workflows/publish-release.yml'))))
    $jobs = $yaml.Documents[0].RootNode.Children['jobs']
    Test-Case 'gate precedes build and gates both publication steps' $true {
        if ([string]$jobs.Children['build'].Children['needs'] -cne 'changelog' -or [string]$jobs.Children['release'].Children['needs'] -cne 'build') { throw 'Broken job chain.' }
        foreach ($name in 'changelog','build','release') {
            $keys = @($jobs.Children[$name].Children.Keys | ForEach-Object { $_.ToString() })
            if ('continue-on-error' -in $keys -or 'if' -in $keys) { throw 'Job can bypass default success condition.' }
        }
        $steps = $jobs.Children['changelog'].Children['steps'].Children
        if ($steps.Count -ne 2 -or $steps[0].Children['uses'].ToString() -notlike 'actions/checkout@*' -or $steps[0].Children.ContainsKey('with')) { throw 'Not the triggering checkout.' }
        $gate = $steps[1].Children
        if ($gate['env'].Children['RELEASE_TAG'].ToString() -cne '$'+'{{ github.ref_name }}' -or
            $gate['run'].ToString() -cne './.github/scripts/Test-ReleaseChangelog.ps1 -Tag $env:RELEASE_TAG -ChangelogPath ./CHANGELOG.md' -or
            $gate.ContainsKey('continue-on-error') -or $gate.ContainsKey('if')) { throw 'Invalid gate step.' }
        $actions = @($jobs.Children['release'].Children['steps'].Children | Where-Object { $_.Children.ContainsKey('uses') -and $_.Children['uses'].ToString() -like 'softprops/action-gh-release@*' })
        if ($actions.Count -ne 2) { throw 'Expected version and latest-dev publication.' }
    }
}
if ($PreparationScript -or $UploadScript) {
    if (-not ($PreparationScript -and $UploadScript)) { throw 'Supply both release script paths.' }
    $prep = [IO.File]::ReadAllText((Resolve-Path -LiteralPath $PreparationScript).ProviderPath)
    $upload = [IO.File]::ReadAllText((Resolve-Path -LiteralPath $UploadScript).ProviderPath)
    Test-Case 'freeze, explicit projection, index validation and private receipt' $true {
        if (-not $prep.Contains('Assert-RemoteTaggedHead $RemoteUrl $head $atHead') -or -not $upload.Contains('Assert-RemoteTaggedHead $RemoteUrl $head $atHead')) { throw 'Both phases must confirm the remote tag.' }
        $last = -1
        foreach ($needle in '$candidate = Get-RemoteReleaseCandidate','$DirectoriesToCopy =','Copy-Item -LiteralPath (Join-Path $SourceDir $validatorRel)','git add -A','& $stagedValidator -Tag $candidate','Assert-ReleaseChangelog $candidate (Get-ReleaseGitBlob $TargetDir '':CHANGELOG.md'')','git commit -','Write-OssProjectedText $releaseReceipt') {
            $i=$prep.IndexOf($needle,[StringComparison]::Ordinal)
            if ($i -le $last) { throw "Missing or misplaced preparation step: $needle" }
            $last=$i
        }
    }
    Test-Case 'upload and tag independently require fresh evidence' $true {
        $calls=[regex]::Matches($upload,'(?m)^Assert-ReadyForUpload\r?$')
        $push=$upload.IndexOf('push origin (', [StringComparison]::Ordinal)
        $create=$upload.IndexOf('git tag $candidate $preparedHead', [StringComparison]::Ordinal)
        if ($calls.Count -ne 2 -or -not ($calls[0].Index -lt $push -and $push -lt $calls[1].Index -and $calls[1].Index -lt $create)) { throw 'Missing publication ordering.' }
        if (-not $upload.Contains("if ("+'$candidate'+" -ceq 'SKIP')") -or -not $upload.Contains('Assert-FrozenReleaseTag $candidate (Get-RemoteReleaseCandidate $RemoteUrl)')) { throw 'Missing skip or freshness gate.' }
    }
    if ($FixtureDirectory) {
        $privateHelpers=Join-Path (Split-Path -Parent (Split-Path -Parent (Split-Path -Parent (Resolve-Path -LiteralPath $PreparationScript).ProviderPath))) '_shared/oss_doc_publication.ps1'
        . $privateHelpers
        $receiptFixture=Join-Path (Resolve-Path -LiteralPath $FixtureDirectory).ProviderPath '.git/receipt-fixture'
        Test-Case 'atomic private receipt exact ASCII/no BOM and no sidecar' $true {
            Write-OssProjectedText $receiptFixture ('a'*40 + ' SKIP')
            $expected=[Text.Encoding]::ASCII.GetBytes('b'*40+' v1.0.270101-1')
            Write-OssProjectedText $receiptFixture ([Text.Encoding]::ASCII.GetString($expected))
            if (-not [Collections.StructuralComparisons]::StructuralEqualityComparer.Equals($expected,[IO.File]::ReadAllBytes($receiptFixture))) { throw 'Receipt bytes differ.' }
            if (@(Get-ChildItem -LiteralPath (Split-Path -Parent $receiptFixture) -Filter 'receipt-fixture.*.tmp').Count) { throw 'Atomic writer left a sidecar.' }
        }
    }
    # Execute ONLY the preflight function with read-only offline command doubles.
    $ast = [Management.Automation.Language.Parser]::ParseInput($upload,[ref]$null,[ref]$null)
    $fn = $ast.Find({param($n) $n -is [Management.Automation.Language.FunctionDefinitionAst] -and $n.Name -ceq 'Assert-ReadyForUpload'},$true)
    if (-not $fn) { throw 'No preflight function.' }
    $ready = $fn.Body.GetScriptBlock()
    $preparedHead='a'*40; $TargetDir='offline'; $RemoteUrl='offline'
    function Test-Preflight([string]$Name,[bool]$Expected,[string]$candidate,[string[]]$at,[bool]$collision=$false,[bool]$failFetch=$false,[bool]$dirty=$false,[bool]$invalidBody=$false,[string]$current='v1.0.270101-1',[string]$remoteMode='matching') {
        Test-Case $Name $Expected {
            function git {
                $global:LASTEXITCODE=0
                switch ([string]$args[0]) {
                    'rev-parse' {
                        if ($args[-1] -like 'refs/tags/*' -and $remoteMode -in 'annotated','bad-peel','orphan') { 'b'*40 } else { $preparedHead }
                    }
                    '-c' {
                        if ($args[2] -cne 'ls-remote') { throw 'Only remote-read commands permitted.' }
                        if ($remoteMode -eq 'fail') { $global:LASTEXITCODE=1; return }
                        if ($remoteMode -eq 'missing') { return }
                        foreach ($name in $at) {
                            $ref="refs/tags/$name"
                            $direct=if($remoteMode -in 'annotated','bad-peel','orphan'){'b'*40}elseif($remoteMode -eq 'stale'){'c'*40}else{$preparedHead}
                            if($remoteMode -ne 'orphan'){"$direct`t$ref"}
                            if($remoteMode -in 'annotated','bad-peel','orphan'){
                                $target=if($remoteMode -eq 'bad-peel'){'d'*40}else{$preparedHead}
                                "$target`t$ref^{}"
                            }
                        }
                    }
                    'status' { if ($dirty) { ' M changed' } }
                    'fetch' { if ($failFetch) { $global:LASTEXITCODE=1 } }
                    'tag' {
                        if ($args[1] -ceq '--points-at') { $at }
                        elseif ($args[1] -ceq '--list') { if ($collision){$candidate} }
                        else { throw 'No tag creation in fixtures.' }
                    }
                    default { throw 'No publication command in fixtures.' }
                }
            }
            function Get-RemoteReleaseCandidate { $current }
            function Get-ReleaseGitBlob { if ($invalidBody){return ,$utf.GetBytes('missing')};return ,$utf.GetBytes($good) }
            & $ready
        }
    }
    Test-Preflight 'fresh prepared commit can proceed' $true $tag @()
    Test-Preflight 'tagged HEAD skip preserved' $true 'SKIP' @('v1.0.261231-2')
    Test-Preflight 'annotated remote tag peeled to prepared HEAD' $true 'SKIP' @('v1.0.261231-2') -remoteMode annotated
    Test-Preflight 'local-only tag never skips failed upload' $false 'SKIP' @('v1.0.261231-2') -remoteMode missing
    Test-Preflight 'stale local tag versus public tag object' $false 'SKIP' @('v1.0.261231-2') -remoteMode stale
    Test-Preflight 'remote annotation peels to other commit' $false 'SKIP' @('v1.0.261231-2') -remoteMode bad-peel
    Test-Preflight 'peeled ref without direct tag' $false 'SKIP' @('v1.0.261231-2') -remoteMode orphan
    Test-Preflight 'remote skip refresh unavailable' $false 'SKIP' @('v1.0.261231-2') -remoteMode fail
    Test-Preflight 'malformed tagged HEAD cannot skip' $false 'SKIP' @('v1.0.not-a-version')
    Test-Preflight 'lost skip condition is failure' $false 'SKIP' @()
    Test-Preflight 'concurrent head tag' $false $tag @('v1.0.270101-2')
    Test-Preflight 'local tag collision' $false $tag @() $true
    Test-Preflight 'refresh failure before publishing' $false $tag @() -failFetch $true
    Test-Preflight 'dirty checkout blocks publication' $false $tag @() -dirty $true
    Test-Preflight 'bad committed bytes block publication' $false $tag @() -invalidBody $true
    Test-Preflight 'new remote sequence blocks publication' $false $tag @() -current 'v1.0.270101-2'
}
Write-Output "PASS: $passed offline release fixtures"
