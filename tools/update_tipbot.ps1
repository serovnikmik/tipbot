[CmdletBinding()]
param(
    [string]$InstallRoot = 'C:\TipStreamers.bot',
    [string]$LegacyRoot = 'C:\Streamer.bot',
    [string]$ActionsPath,
    [string]$ImportPath,
    [string]$BackupRoot,
    [switch]$NoStart,
    [switch]$Migrate
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version 2.0
[Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false)
$script:BackupRootSpecified = $PSBoundParameters.ContainsKey('BackupRoot') -and
    -not [System.String]::IsNullOrWhiteSpace($BackupRoot)
$DefaultInstallRoot = [System.IO.Path]::GetFullPath('C:\TipStreamers.bot')
$DefaultLegacyRoot = [System.IO.Path]::GetFullPath('C:\Streamer.bot')
if ([System.String]::IsNullOrWhiteSpace($ImportPath)) {
    $ImportPath = Join-Path $PSScriptRoot '..\streamerbot\tipbot.sb'
}
$ImportPath = [System.IO.Path]::GetFullPath($ImportPath)
$Framework = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319'
$Mscorlib = Join-Path $Framework 'mscorlib.dll'
$CentralReferences = @($Mscorlib, (Join-Path $Framework 'System.dll'), (Join-Path $Framework 'System.Core.dll'))
$CentralName = 'TipBot Code'
$CentralId = '46d839ea-2435-5e54-80a1-827f6706235a'
$CentralSubActionId = '97f185b7-bb81-55ce-bc5b-1dfcf2f00e0b'
$Wrappers = [ordered]@{
    'TipBot Chat Message' = @('ee8f0f39-dde6-5617-ba16-8ba259d7b147', 'ProcessChatMessage')
    'TipBot Tip Command' = @('0d3f039d-f47f-54ff-a099-f082db6c3788', 'TipCommand')
    'TipBot Balance Command' = @('13e7152c-4e04-5d45-84e9-d30b1a5c4788', 'BalanceCommand')
    'TipBot Donation' = @('46a99b45-42bc-5e5e-afc3-aac6872d5d0e', 'ProcessDonation')
    'TipBot Outbox Retry' = @('743b71d6-b5bd-5ee7-93e9-bea196b5959f', 'RetryOutbox')
    'TipBot Startup' = @('2f710dda-f930-5877-887b-8cb3dedeffef', 'Startup')
    'TipBot Online Backup' = @('29c87511-f1b4-5e55-b3c0-d3ca34fd737b', 'OnlineBackup')
    'TipBot Admin Grant' = @('a25d6603-0b4d-515c-96b5-e5280b3453c5', 'AdminGrantCommand')
}
$CommandTriggers = @('TipBot Tip Command', 'TipBot Balance Command', 'TipBot Admin Grant')
$RequiredHostTriggers = @('TipBot Chat Message', 'TipBot Donation', 'TipBot Startup')

function Assert-HostClosed([string]$HostRoot, [bool]$FixtureMode) {
    # Fixtures derive the lock from their disposable host; they never inspect a real legacy lock.
    $hostLock = Join-Path $HostRoot 'Streamer.bot.exe.lock'
    if ([System.IO.File]::Exists($hostLock)) {
        throw 'Host lock exists; close Streamer.bot and remove only a proven stale lock.'
    }
    if (-not $FixtureMode) {
        $processes = @(Get-Process -Name 'Streamer.bot' -ErrorAction SilentlyContinue)
        if ($processes.Count -ne 0) {
            throw 'Streamer.bot is running; close it yourself before updating.'
        }
    }
    if ([System.IO.File]::Exists($hostLock)) {
        throw 'Host lock appeared during the closed-host check.'
    }
}

function Get-CanonicalJson([object]$Value) {
    return ConvertTo-Json -InputObject $Value -Depth 100 -Compress
}

function Copy-Json([object]$Value) {
    return (Get-CanonicalJson $Value) | ConvertFrom-Json
}

function Read-JsonDocument([string]$Path, [string]$Label) {
    if (-not [System.IO.File]::Exists($Path)) {
        throw "$Label is missing."
    }
    try {
        $text = [System.IO.File]::ReadAllText($Path, [System.Text.Encoding]::UTF8)
        $document = $text.TrimStart([char]0xFEFF) | ConvertFrom-Json -ErrorAction Stop
    }
    catch {
        throw "$Label is not readable valid JSON."
    }
    if ($null -eq $document -or $document -is [System.Array]) {
        throw "$Label has an unexpected JSON root."
    }
    return $document
}

function Find-DeterministicAction([object[]]$Actions, [string]$Name, [string]$Id, [string]$Label) {
    $matches = @($Actions | Where-Object { $_.id -eq $Id -or $_.name -eq $Name })
    if ($matches.Count -ne 1 -or $matches[0].id -ne $Id -or $matches[0].name -ne $Name) {
        throw "$Label action is missing/ambiguous or has wrong deterministic ID/name: $Name."
    }
    return $matches[0]
}

function Find-SingleCodeBlock([object]$Action, [string]$Label) {
    $blocks = @($Action.subActions | Where-Object { $_.type -eq 99999 })
    if ($blocks.Count -ne 1) {
        throw "$Label must contain exactly one C# subAction."
    }
    return $blocks[0]
}

function Assert-ExactReferences([object]$Block, [string[]]$Expected, [string]$Label) {
    $actual = @($Block.references)
    if ($actual.Count -ne $Expected.Count) {
        throw "$Label references differ from the exact allowlist."
    }
    for ($index = 0; $index -lt $Expected.Count; $index++) {
        if ($actual[$index] -cne $Expected[$index]) {
            throw "$Label references differ from the exact allowlist."
        }
    }
}

function Get-EmbeddedSource([object]$Block, [string]$Label) {
    try {
        $bytes = [System.Convert]::FromBase64String([string]$Block.byteCode)
        return [System.Text.Encoding]::UTF8.GetString($bytes).TrimStart([char]0xFEFF)
    }
    catch {
        throw "$Label contains invalid embedded C#."
    }
}

function Get-CodeOnly([string]$Source) {
    $pattern = @'
@"(?:[^"]|"")*"|"(?:\\.|[^"\\])*"|'(?:\\.|[^'\\])*'|//[^\r\n]*|/\*.*?\*/
'@
    $regex = [System.Text.RegularExpressions.Regex]::new(
        $pattern, [System.Text.RegularExpressions.RegexOptions]::Singleline)
    $evaluator = [System.Text.RegularExpressions.MatchEvaluator]{
        param($match) return ' ' * $match.Length
    }
    return $regex.Replace($Source, $evaluator)
}

function Assert-CentralIsolation([string]$Source) {
    $code = Get-CodeOnly $Source
    $patterns = @(
        '\busing\s+(?:static\s+)?TipBot\b',
        '\busing\s+(?:static\s+)?System\.Data\.SQLite\b',
        '\bTipBot\s*\.',
        '\bSystem\.Data\.SQLite\b',
        '\bdynamic\b',
        '\btypeof\s*\(\s*TipBot\b'
    )
    $forbiddenTypes = @(
        'TipBotEngine', 'TipBotSettings', 'TipBotConfiguration', 'ChatMessageRequest',
        'EnsureUserRequest', 'TipRequest', 'DonationRequest', 'OutboxClaimRequest',
        'OutboxClaimResult', 'OutboxItem', 'OutboxOperationResult', 'BackupResult',
        'BalanceResult', 'TipResult', 'TipOutcome', 'ChatResult', 'DonationResult',
        'AdminGrantRequest', 'AdminGrantResult', 'AdminGrantOutcome',
        'SQLiteConnection', 'SQLiteCommand', 'SQLiteParameter', 'SQLiteTransaction'
    )
    foreach ($type in $forbiddenTypes) {
        $patterns += '\b' + [System.Text.RegularExpressions.Regex]::Escape($type) + '\b'
    }
    foreach ($pattern in $patterns) {
        if ([System.Text.RegularExpressions.Regex]::IsMatch($code, $pattern)) {
            throw 'New central adapter has a forbidden compile-time dependency.'
        }
    }
    $required = @(
        'private static object _engine;',
        'private static Type _engineType;',
        'private static readonly string AppRoot = ResolveAppRoot();',
        'private static readonly string RuntimeRoot = Path.Combine(AppRoot, "TipBot");',
        'private static readonly string ManagedSqlitePath = Path.Combine(RuntimeRoot, "bin", "System.Data.SQLite.dll");',
        'private static readonly string TipBotAssemblyPath = Path.Combine(RuntimeRoot, "bin", "TipBot.dll");',
        'private static readonly string NativeSqlitePath = Path.Combine(RuntimeRoot, "bin", "e_sqlite3.dll");',
        'LoadLibrary(NativeSqlitePath)',
        'Assembly.LoadFrom(ManagedSqlitePath)',
        'Assembly.LoadFrom(TipBotAssemblyPath)'
    )
    foreach ($item in $required) {
        if (-not $Source.Contains($item)) {
            throw 'New central adapter load/cache contract is incomplete.'
        }
    }
    $start = $Source.IndexOf('private static Type GetEngineType()', [System.StringComparison]::Ordinal)
    $end = $Source.IndexOf('private static object GetEngine()', [System.StringComparison]::Ordinal)
    if ($start -lt 0 -or $end -le $start) {
        throw 'New central adapter explicit loader methods are missing.'
    }
    $loader = $Source.Substring($start, $end - $start)
    $ordered = @(
        'EnsureNativeSqliteLoaded()',
        'Assembly.LoadFrom(ManagedSqlitePath)',
        'Assembly.LoadFrom(TipBotAssemblyPath)',
        'GetType("TipBot.TipBotEngine", true)'
    )
    $previous = -1
    foreach ($item in $ordered) {
        $position = $loader.IndexOf($item, [System.StringComparison]::Ordinal)
        if ($position -lt 0 -or $position -lt $previous) {
            throw 'New central loader must load native SQLite, managed SQLite, then TipBot.'
        }
        $previous = $position
    }
    if ([System.Text.RegularExpressions.Regex]::Matches($loader, 'Assembly\.LoadFrom\(').Count -ne 2 -or
        [System.Text.RegularExpressions.Regex]::Matches($Source, 'Assembly\.LoadFrom\(').Count -ne 2) {
        throw 'Only the central adapter may explicitly load exactly SQLite then TipBot.'
    }
}

function Assert-MinimalWrapper([string]$Source, [string]$Method) {
    $expected = 'CPH.ExecuteMethod("TipBot Method Collection", "' + $Method + '");'
    if ([System.Text.RegularExpressions.Regex]::Matches($Source, 'CPH\.ExecuteMethod\(').Count -ne 1 -or
        -not $Source.Contains($expected) -or $Source.Contains('return CPH.ExecuteMethod') -or
        [System.Text.RegularExpressions.Regex]::Matches($Source, 'return true;').Count -ne 1) {
        throw "New wrapper must dispatch once and then return true: $Method."
    }
    if ($Source.Contains('Assembly.LoadFrom(') -or $Source.Contains('using System.Reflection')) {
        throw "New wrapper must not own assembly loading: $Method."
    }
    $code = Get-CodeOnly $Source
    if ([System.Text.RegularExpressions.Regex]::IsMatch(
            $code, '\bTipBot\s*\.|\bSystem\.Data\.SQLite\b|\bTipBotEngine\b')) {
        throw "New wrapper has a compile-time TipBot/SQLite dependency: $Method."
    }
}

function Read-VerifiedImport([string]$Path) {
    if (-not [System.IO.File]::Exists($Path)) {
        throw 'Import package is missing.'
    }
    $sidecarPath = $Path + '.sha256'
    if (-not [System.IO.File]::Exists($sidecarPath)) {
        throw 'Import checksum sidecar is missing.'
    }
    $importBytes = [System.IO.File]::ReadAllBytes($Path)
    $sidecar = [System.IO.File]::ReadAllText($sidecarPath, [System.Text.Encoding]::ASCII).Trim()
    $fields = @($sidecar -split '\s+')
    $sha = [System.Security.Cryptography.SHA256]::Create()
    try {
        $hashBytes = $sha.ComputeHash($importBytes)
    }
    finally {
        $sha.Dispose()
    }
    $actualHash = [System.BitConverter]::ToString($hashBytes).Replace('-', '').ToLowerInvariant()
    if ($fields.Count -ne 2 -or $fields[0] -cne $actualHash -or
        $fields[1] -cne [System.IO.Path]::GetFileName($Path)) {
        throw 'Import package checksum mismatch.'
    }
    try {
        $packed = [System.Convert]::FromBase64String([System.Text.Encoding]::ASCII.GetString($importBytes).Trim())
        if ($packed.Length -lt 5 -or $packed[0] -ne 83 -or $packed[1] -ne 66 -or
            $packed[2] -ne 65 -or $packed[3] -ne 69) {
            throw 'header'
        }
        $packedStream = [System.IO.MemoryStream]::new()
        $packedStream.Write($packed, 4, $packed.Length - 4)
        $packedStream.Position = 0
        $gzip = [System.IO.Compression.GzipStream]::new(
            $packedStream, [System.IO.Compression.CompressionMode]::Decompress)
        $jsonStream = [System.IO.MemoryStream]::new()
        try {
            $gzip.CopyTo($jsonStream)
        }
        finally {
            $gzip.Dispose()
            $packedStream.Dispose()
        }
        $jsonBytes = $jsonStream.ToArray()
        $jsonStream.Dispose()
        $document = [System.Text.Encoding]::UTF8.GetString($jsonBytes).TrimStart([char]0xFEFF) | ConvertFrom-Json
    }
    catch {
        throw 'Import package is not valid SBAE+Gzip JSON.'
    }
    if ($document.version -ne 24 -or $document.exportedFrom -cne '1.0.7' -or $null -eq $document.data) {
        throw 'Unexpected import schema/version.'
    }
    $imported = @($document.data.actions)
    if ($imported.Count -ne 9) {
        throw 'Import must contain exactly eight wrappers plus TipBot Code.'
    }
    $centralAction = Find-DeterministicAction $imported $CentralName $CentralId 'New'
    $centralBlock = Find-SingleCodeBlock $centralAction 'New TipBot Code'
    if ($centralBlock.id -cne $CentralSubActionId -or $centralBlock.name -cne 'TipBot Method Collection') {
        throw 'New central C# subAction differs from the deterministic method collection.'
    }
    Assert-ExactReferences $centralBlock $CentralReferences 'New central'
    Assert-CentralIsolation (Get-EmbeddedSource $centralBlock 'New TipBot Code')
    foreach ($name in $Wrappers.Keys) {
        $actionId = $Wrappers[$name][0]
        $method = $Wrappers[$name][1]
        $action = Find-DeterministicAction $imported $name $actionId 'New'
        $block = Find-SingleCodeBlock $action "New $name"
        Assert-ExactReferences $block @($Mscorlib) "New $name"
        Assert-MinimalWrapper (Get-EmbeddedSource $block "New $name") $method
    }
    return $document
}

function Set-ExistingProperty([object]$Object, [string]$Name, [object]$Value, [string]$Label) {
    $property = $Object.PSObject.Properties[$Name]
    if ($null -eq $property) {
        throw "$Label is missing the required $Name field."
    }
    $property.Value = $Value
}

function Get-TriggerCount([object]$Action) {
    if ($null -eq $Action.triggers) {
        return 0
    }
    return @($Action.triggers).Count
}

function New-FullBackup([string]$DataRoot, [string]$HostRoot, [string]$Destination) {
    $tipBotRoot = Join-Path $HostRoot 'TipBot'
    if (-not [System.IO.Directory]::Exists($DataRoot) -or
        -not [System.IO.Directory]::Exists($tipBotRoot)) {
        throw 'Both data and TipBot directories are required for a full backup.'
    }
    if ([System.IO.Directory]::Exists($Destination) -or [System.IO.File]::Exists($Destination)) {
        throw 'Backup destination already exists; refusing to mix backups.'
    }
    [void](New-Item -ItemType Directory -Path $Destination)
    Copy-Item -LiteralPath $DataRoot -Destination (Join-Path $Destination 'data') -Recurse
    Copy-Item -LiteralPath $tipBotRoot -Destination (Join-Path $Destination 'TipBot') -Recurse
}

function Write-AtomicUtf8Bom([string]$Path, [object]$Document) {
    $json = Get-CanonicalJson $Document
    $encoding = [System.Text.UTF8Encoding]::new($true)
    $textBytes = $encoding.GetBytes($json)
    $preamble = $encoding.GetPreamble()
    $payload = [System.Byte[]]::new($preamble.Length + $textBytes.Length)
    [System.Array]::Copy($preamble, 0, $payload, 0, $preamble.Length)
    [System.Array]::Copy($textBytes, 0, $payload, $preamble.Length, $textBytes.Length)
    $directory = [System.IO.Path]::GetDirectoryName($Path)
    $temporary = Join-Path $directory ('.actions-' + [System.IO.Path]::GetRandomFileName() + '.tmp')
    try {
        $stream = [System.IO.FileStream]::new(
            $temporary, [System.IO.FileMode]::CreateNew, [System.IO.FileAccess]::Write,
            [System.IO.FileShare]::None)
        try {
            $stream.Write($payload, 0, $payload.Length)
            $stream.Flush($true)
        }
        finally {
            $stream.Dispose()
        }
        [System.IO.File]::Replace($temporary, $Path, [NullString]::Value)
    }
    finally {
        if ([System.IO.File]::Exists($temporary)) {
            [System.IO.File]::Delete($temporary)
        }
    }
}

function Test-SameOrNestedPath([string]$Left, [string]$Right) {
    $leftRoot = $Left.TrimEnd('\', '/')
    $rightRoot = $Right.TrimEnd('\', '/')
    return [System.String]::Equals($leftRoot, $rightRoot, [System.StringComparison]::OrdinalIgnoreCase) -or
        $Left.StartsWith($rightRoot + '\', [System.StringComparison]::OrdinalIgnoreCase) -or
        $Right.StartsWith($leftRoot + '\', [System.StringComparison]::OrdinalIgnoreCase)
}

function Get-FileSha256([string]$Path) {
    $sha = [System.Security.Cryptography.SHA256]::Create()
    try {
        $stream = [System.IO.File]::OpenRead($Path)
        try {
            $bytes = $sha.ComputeHash($stream)
        }
        finally {
            $stream.Dispose()
        }
    }
    finally {
        $sha.Dispose()
    }
    return [System.BitConverter]::ToString($bytes).Replace('-', '').ToLowerInvariant()
}

function New-SourceSnapshot([string]$LegacyRoot, [string]$SourceActions) {
    $paths = @(
        (Join-Path $LegacyRoot 'Streamer.bot.exe'),
        $SourceActions,
        (Join-Path $LegacyRoot 'data\auth.db'),
        (Join-Path $LegacyRoot 'TipBot\data\tipbot.db'),
        (Join-Path $LegacyRoot 'TipBot\config\settings.json'),
        (Join-Path $LegacyRoot 'TipBot\assets\rakiyana_avatar_icon.png')
    )
    $snapshot = [ordered]@{}
    foreach ($path in $paths) {
        $snapshot[$path] = if ([System.IO.File]::Exists($path)) { Get-FileSha256 $path } else { $null }
    }
    return $snapshot
}

function Assert-SourceUnchanged([System.Collections.Specialized.OrderedDictionary]$Snapshot) {
    foreach ($path in $Snapshot.Keys) {
        $before = $Snapshot[$path]
        if ($null -eq $before) {
            if ([System.IO.File]::Exists($path)) {
                throw "Source host changed during migration: $path appeared."
            }
        }
        elseif (-not [System.IO.File]::Exists($path) -or (Get-FileSha256 $path) -cne $before) {
            throw "Source host changed during migration: $path."
        }
    }
}

function Assert-CopiedFile([string]$Source, [string]$Destination) {
    if (-not [System.IO.File]::Exists($Source)) {
        return
    }
    if (-not [System.IO.File]::Exists($Destination) -or
        (Get-FileSha256 $Source) -cne (Get-FileSha256 $Destination)) {
        throw "Migration verification failed for copied file: $Destination."
    }
}

function Invoke-StagedDeploy([string]$DeployScript, [string]$TargetRoot, [bool]$WithUpdater) {
    $tipBotRoot = Join-Path $TargetRoot 'app\TipBot'
    $avatar = Join-Path $tipBotRoot 'assets\rakiyana_avatar_icon.png'
    $avatarBytes = $null
    if ([System.IO.File]::Exists($avatar)) {
        $avatarBytes = [System.IO.File]::ReadAllBytes($avatar)
    }
    try {
        if ($WithUpdater) {
            & $DeployScript -SkipBuild -InstallRoot $TargetRoot -InstallUpdater *> $null
        }
        else {
            & $DeployScript -SkipBuild -InstallRoot $TargetRoot *> $null
        }
    }
    finally {
        if ($null -ne $avatarBytes) {
            [System.IO.File]::WriteAllBytes($avatar, $avatarBytes)
        }
    }
}

function New-ExpectedDocument([object]$Live, [object]$Import) {
    if ($Live.version -ne 24 -or $null -eq $Live.actions -or $Live.actions -isnot [System.Array] -or
        $null -eq $Live.queues -or $Live.queues -isnot [System.Array]) {
        throw 'Unexpected live actions.json schema; expected version 24 with actions/queues.'
    }
    $expected = Copy-Json $Live
    $imported = @($Import.data.actions)
    $importCentralAction = Find-DeterministicAction $imported $CentralName $CentralId 'New'
    $importCentral = Find-SingleCodeBlock $importCentralAction 'New TipBot Code'
    $liveCentralAction = Find-DeterministicAction $Live.actions $CentralName $CentralId 'Live'
    $liveCentral = Find-SingleCodeBlock $liveCentralAction 'Live TipBot Code'
    if ($liveCentral.id -cne $CentralSubActionId) {
        throw 'Live central C# subAction ID differs; refusing to guess which block to patch.'
    }
    $expectedCentralAction = Find-DeterministicAction $expected.actions $CentralName $CentralId 'Expected'
    $expectedCentral = Find-SingleCodeBlock $expectedCentralAction 'Expected TipBot Code'
    $centralChanged = 0
    foreach ($field in @('byteCode', 'references')) {
        if ((Get-CanonicalJson $expectedCentral.$field) -cne (Get-CanonicalJson $importCentral.$field)) {
            $centralChanged++
        }
        Set-ExistingProperty $expectedCentral $field $importCentral.$field 'Live central'
    }

    $actionCount = @($Live.actions).Count
    $queueCount = @($Live.queues).Count
    $triggerCount = 0
    foreach ($action in $Live.actions) {
        $triggerCount += Get-TriggerCount $action
    }
    $wrappersChanged = 0
    foreach ($name in $Wrappers.Keys) {
        $actionId = $Wrappers[$name][0]
        $liveAction = Find-DeterministicAction $Live.actions $name $actionId 'Live'
        if ($RequiredHostTriggers -contains $name -and (Get-TriggerCount $liveAction) -eq 0) {
            throw "Required existing host trigger is absent on $name."
        }
        $importedAction = Find-DeterministicAction $imported $name $actionId 'New'
        if ($CommandTriggers -contains $name -and
            (Get-CanonicalJson $liveAction.triggers) -cne (Get-CanonicalJson $importedAction.triggers)) {
            throw "Deterministic command trigger differs on $name."
        }
        $liveBlock = Find-SingleCodeBlock $liveAction "Live $name"
        $importedBlock = Find-SingleCodeBlock $importedAction "New $name"
        if ($liveBlock.id -cne $importedBlock.id) {
            throw "C# subAction ID differs on $name; refusing to guess which block to patch."
        }
        Assert-ExactReferences $liveBlock @($Mscorlib) "Live $name"
        $expectedAction = Find-DeterministicAction $expected.actions $name $actionId 'Expected'
        $expectedBlock = Find-SingleCodeBlock $expectedAction "Expected $name"
        if ($expectedBlock.byteCode -cne $importedBlock.byteCode) {
            $wrappersChanged++
        }
        Set-ExistingProperty $expectedBlock 'byteCode' $importedBlock.byteCode "Live $name"
    }

    $beforeRedacted = Copy-Json $Live
    $expectedRedacted = Copy-Json $expected
    foreach ($document in @($beforeRedacted, $expectedRedacted)) {
        foreach ($action in $document.actions) {
            if ($action.id -eq $CentralId) {
                $block = Find-SingleCodeBlock $action 'Diff TipBot Code'
                $block.byteCode = 'REDACTED'
                $block.references = 'REDACTED'
            }
            elseif ($Wrappers.Values | Where-Object { $_[0] -eq $action.id }) {
                $block = Find-SingleCodeBlock $action ('Diff ' + $action.name)
                $block.byteCode = 'REDACTED'
            }
        }
    }
    if ((Get-CanonicalJson $beforeRedacted) -cne (Get-CanonicalJson $expectedRedacted)) {
        throw 'Internal safety diff detected a mutation outside the approved code/reference fields.'
    }
    return [pscustomobject]@{
        Document = $expected
        ActionCount = $actionCount
        QueueCount = $queueCount
        TriggerCount = $triggerCount
        CentralChanged = $centralChanged
        WrappersChanged = $wrappersChanged
    }
}

function Assert-PostWriteActions([string]$Path, [object]$Info, [object]$Import, [object]$Original,
    [string]$BackupLocation) {
    $expected = $Info.Document
    $raw = [System.IO.File]::ReadAllBytes($Path)
    $verified = Read-JsonDocument $Path 'Post-write actions.json'
    if ($raw.Length -lt 3 -or $raw[0] -ne 0xEF -or $raw[1] -ne 0xBB -or $raw[2] -ne 0xBF -or
        (Get-CanonicalJson $verified) -cne (Get-CanonicalJson $expected)) {
        throw "Post-write verification failed; original backup is preserved at $BackupLocation."
    }
    if (@($verified.actions).Count -ne $Info.ActionCount -or @($verified.queues).Count -ne $Info.QueueCount) {
        throw "Post-write action/queue counts changed; original backup is preserved at $BackupLocation."
    }
    $verifiedTriggerCount = 0
    foreach ($action in $verified.actions) {
        $verifiedTriggerCount += Get-TriggerCount $action
    }
    if ($verifiedTriggerCount -ne $Info.TriggerCount) {
        throw "Post-write trigger count changed; original backup is preserved at $BackupLocation."
    }
    $imported = @($Import.data.actions)
    $importCentralAction = Find-DeterministicAction $imported $CentralName $CentralId 'Source'
    $importCentral = Find-SingleCodeBlock $importCentralAction 'Source TipBot Code'
    $verifiedCentralAction = Find-DeterministicAction $verified.actions $CentralName $CentralId 'Verified'
    $verifiedCentral = Find-SingleCodeBlock $verifiedCentralAction 'Verified TipBot Code'
    foreach ($field in @('byteCode', 'references')) {
        if ((Get-CanonicalJson $verifiedCentral.$field) -cne (Get-CanonicalJson $importCentral.$field)) {
            throw "Post-write central verification failed; original backup is preserved at $BackupLocation."
        }
    }
    foreach ($name in $Wrappers.Keys) {
        $actionId = $Wrappers[$name][0]
        $verifiedAction = Find-DeterministicAction $verified.actions $name $actionId 'Verified'
        $verifiedBlock = Find-SingleCodeBlock $verifiedAction "Verified $name"
        $sourceAction = Find-DeterministicAction $imported $name $actionId 'Source'
        $sourceBlock = Find-SingleCodeBlock $sourceAction "Source $name"
        if ($verifiedBlock.byteCode -cne $sourceBlock.byteCode) {
            throw "Post-write wrapper verification failed; original backup is preserved at $BackupLocation."
        }
        if ($RequiredHostTriggers -contains $name) {
            $originalAction = Find-DeterministicAction $Original.actions $name $actionId 'Original'
            if ((Get-CanonicalJson $verifiedAction.triggers) -cne (Get-CanonicalJson $originalAction.triggers)) {
                throw "Post-write host trigger verification failed; original backup is preserved at $BackupLocation."
            }
        }
    }
}

function Test-SqliteIntegrityIfFeasible([string]$DatabasePath, [string]$TipBotRoot) {
    if (-not [System.IO.File]::Exists($DatabasePath)) {
        return
    }
    $header = [System.IO.File]::ReadAllBytes($DatabasePath)
    $sqliteHeader = [System.Text.Encoding]::ASCII.GetBytes('SQLite format 3')
    $isSqlite = $header.Length -ge 16
    if ($isSqlite) {
        for ($index = 0; $index -lt 15; $index++) {
            if ($header[$index] -ne $sqliteHeader[$index]) {
                $isSqlite = $false
                break
            }
        }
        if ($header[15] -ne 0) {
            $isSqlite = $false
        }
    }
    if (-not $isSqlite) {
        Write-Host 'SQLite integrity check skipped: fixture database is not a SQLite image.'
        return
    }
    $sourceNative = Join-Path $TipBotRoot 'bin\e_sqlite3.dll'
    $sourceManaged = Join-Path $TipBotRoot 'bin\System.Data.SQLite.dll'
    if (-not [System.IO.File]::Exists($sourceNative) -or -not [System.IO.File]::Exists($sourceManaged)) {
        Write-Host 'SQLite integrity check skipped: runtime SQLite binaries are unavailable.'
        return
    }
    # A managed assembly cannot be unloaded from Windows PowerShell. Load an
    # external temporary copy so the staged host can still be renamed atomically.
    $sqliteProbe = Join-Path ([System.IO.Path]::GetTempPath()) (
        'TipBotMigrationSqlite-' + [System.Guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $sqliteProbe | Out-Null
    $native = Join-Path $sqliteProbe 'e_sqlite3.dll'
    $managed = Join-Path $sqliteProbe 'System.Data.SQLite.dll'
    Copy-Item -LiteralPath $sourceNative -Destination $native
    Copy-Item -LiteralPath $sourceManaged -Destination $managed
    $nativeHandle = [System.IntPtr]::Zero
    try {
        if (-not ('TipBotMigrationNativeMethods' -as [type])) {
            Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class TipBotMigrationNativeMethods {
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern IntPtr LoadLibrary(string path);
    [DllImport("kernel32.dll")]
    public static extern bool FreeLibrary(IntPtr module);
}
'@
        }
        $nativeHandle = [TipBotMigrationNativeMethods]::LoadLibrary($native)
        if ($nativeHandle -eq [System.IntPtr]::Zero) {
            throw 'native SQLite load failed'
        }
        [void][System.Reflection.Assembly]::LoadFrom($managed)
    }
    catch {
        if ($nativeHandle -ne [System.IntPtr]::Zero) {
            [void][TipBotMigrationNativeMethods]::FreeLibrary($nativeHandle)
        }
        Write-Host ('SQLite integrity check skipped: ' + $_.Exception.Message)
        return
    }
    try {
        $connection = New-Object System.Data.SQLite.SQLiteConnection -ArgumentList @(
            "Data Source=$DatabasePath;Read Only=True;")
        try {
            $connection.Open()
            $command = $connection.CreateCommand()
            try {
                $command.CommandText = 'PRAGMA integrity_check;'
                $result = [string]$command.ExecuteScalar()
                if ($result -ine 'ok') {
                    throw "SQLite integrity_check failed: $result."
                }
            }
            finally {
                $command.Dispose()
            }
        }
        finally {
            $connection.Dispose()
        }
        Write-Host 'SQLite integrity_check: ok.'
    }
    finally {
        [void][TipBotMigrationNativeMethods]::FreeLibrary($nativeHandle)
    }
}

function Invoke-NormalUpdate {
    $InstallRoot = [System.IO.Path]::GetFullPath($InstallRoot)
    $appRoot = Join-Path $InstallRoot 'app'
    $derivedActions = [System.IO.Path]::GetFullPath((Join-Path $appRoot 'data\actions.json'))
    if ([System.String]::IsNullOrWhiteSpace($ActionsPath)) {
        $ActionsPath = $derivedActions
    }
    else {
        $ActionsPath = [System.IO.Path]::GetFullPath($ActionsPath)
    }
    if (-not [System.String]::Equals($ActionsPath, $derivedActions, [System.StringComparison]::OrdinalIgnoreCase)) {
        throw 'ActionsPath must be the actions.json under InstallRoot\app.'
    }
    if (-not [System.IO.Directory]::Exists($InstallRoot) -or -not [System.IO.Directory]::Exists($appRoot)) {
        throw 'Normal update requires the new InstallRoot and InstallRoot\app layout.'
    }
    if ($script:BackupRootSpecified) {
        $BackupRoot = [System.IO.Path]::GetFullPath($BackupRoot)
    }
    else {
        $stamp = [System.DateTime]::Now.ToString('yyyyMMdd-HHmmss-fffffff')
        $BackupRoot = Join-Path $InstallRoot "backups\manual\$stamp"
    }
    $deployScript = Join-Path $PSScriptRoot 'deploy_tipbot.ps1'
    if (-not [System.IO.File]::Exists($deployScript)) {
        throw 'Package deploy_tipbot.ps1 is missing.'
    }
    $fixtureMode = -not [System.String]::Equals(
        $InstallRoot, $DefaultInstallRoot, [System.StringComparison]::OrdinalIgnoreCase)
    Assert-HostClosed $appRoot $fixtureMode
    $import = Read-VerifiedImport $ImportPath
    $live = Read-JsonDocument $ActionsPath 'Live actions.json'
    $info = New-ExpectedDocument $live $import
    Assert-HostClosed $appRoot $fixtureMode
    New-FullBackup (Split-Path -Parent $ActionsPath) $appRoot $BackupRoot
    Invoke-StagedDeploy $deployScript $InstallRoot $false
    Write-AtomicUtf8Bom $ActionsPath $info.Document
    Assert-PostWriteActions $ActionsPath $info $import $live $BackupRoot

    if (-not $NoStart) {
        $hostExecutable = Join-Path $appRoot 'Streamer.bot.exe'
        if (-not [System.IO.File]::Exists($hostExecutable)) {
            throw "Update verified, but Streamer.bot executable is missing; backup is at $BackupRoot."
        }
        [void](Start-Process -FilePath $hostExecutable -WorkingDirectory $appRoot)
    }
    Write-Host "TipBot update verified: central fields changed $($info.CentralChanged)/2; wrapper byteCode changed $($info.WrappersChanged)/8."
    Write-Host "Actions preserved: $($info.ActionCount); queues: $($info.QueueCount); triggers: $($info.TriggerCount). Backup: $BackupRoot"
    if (-not $NoStart) {
        Write-Host 'Streamer.bot start requested after successful verification from InstallRoot\app.'
    }
}

function Invoke-Migration {
    if ($script:BackupRootSpecified) {
        throw 'BackupRoot is only valid for a normal update; migration stores its manual backup in the staged root.'
    }
    $InstallRoot = [System.IO.Path]::GetFullPath($InstallRoot)
    $LegacyRoot = [System.IO.Path]::GetFullPath($LegacyRoot)
    $sourceData = Join-Path $LegacyRoot 'data'
    $sourceTipBot = Join-Path $LegacyRoot 'TipBot'
    $sourceExe = Join-Path $LegacyRoot 'Streamer.bot.exe'
    $derivedActions = [System.IO.Path]::GetFullPath((Join-Path $sourceData 'actions.json'))
    if ([System.String]::IsNullOrWhiteSpace($ActionsPath)) {
        $ActionsPath = $derivedActions
    }
    else {
        $ActionsPath = [System.IO.Path]::GetFullPath($ActionsPath)
    }
    if (-not [System.String]::Equals($ActionsPath, $derivedActions, [System.StringComparison]::OrdinalIgnoreCase)) {
        throw 'Migration ActionsPath must be LegacyRoot\data\actions.json.'
    }
    if ([System.IO.Directory]::Exists($InstallRoot) -or [System.IO.File]::Exists($InstallRoot)) {
        throw 'Migration destination already exists; refusing to repeat migration.'
    }
    if (Test-SameOrNestedPath $InstallRoot $LegacyRoot) {
        throw 'InstallRoot and LegacyRoot must be distinct, non-nested paths.'
    }
    if (-not [System.IO.File]::Exists($sourceExe) -or
        -not [System.IO.Directory]::Exists($sourceData) -or
        -not [System.IO.File]::Exists($ActionsPath) -or
        -not [System.IO.Directory]::Exists($sourceTipBot)) {
        throw 'Migration source requires Streamer.bot.exe, data/actions.json, and TipBot.'
    }
    $fixtureMode = -not (
        [System.String]::Equals($InstallRoot, $DefaultInstallRoot, [System.StringComparison]::OrdinalIgnoreCase) -and
        [System.String]::Equals($LegacyRoot, $DefaultLegacyRoot, [System.StringComparison]::OrdinalIgnoreCase))
    Assert-HostClosed $LegacyRoot $fixtureMode
    $snapshot = New-SourceSnapshot $LegacyRoot $ActionsPath
    # Strict package and semantic action validation must finish before the first write.
    $import = Read-VerifiedImport $ImportPath
    $live = Read-JsonDocument $ActionsPath 'Legacy actions.json'
    $info = New-ExpectedDocument $live $import
    Assert-HostClosed $LegacyRoot $fixtureMode
    Assert-SourceUnchanged $snapshot

    $deployScript = Join-Path $PSScriptRoot 'deploy_tipbot.ps1'
    if (-not [System.IO.File]::Exists($deployScript)) {
        throw 'Package deploy_tipbot.ps1 is missing.'
    }
    $stamp = [System.DateTime]::Now.ToString('yyyyMMdd-HHmmss-fffffff')
    $staging = [System.IO.Path]::GetFullPath(
        $InstallRoot + '.migrating-' + [System.Guid]::NewGuid().ToString('N'))
    if (Test-SameOrNestedPath $staging $LegacyRoot) {
        throw 'Staging path must not be the source or nested inside it.'
    }
    $stagingActive = $true
    try {
        New-Item -ItemType Directory -Path $staging | Out-Null
        $stagingApp = Join-Path $staging 'app'
        Copy-Item -LiteralPath $LegacyRoot -Destination $stagingApp -Recurse
        Assert-HostClosed $LegacyRoot $fixtureMode

        $manualBackup = Join-Path $staging "backups\manual\$stamp"
        New-FullBackup $sourceData $LegacyRoot $manualBackup
        $oldSqliteBackups = Join-Path $sourceTipBot 'backups'
        $sqliteFiles = @()
        if ([System.IO.Directory]::Exists($oldSqliteBackups)) {
            $sqliteFiles = @(Get-ChildItem -LiteralPath $oldSqliteBackups -Filter '*.db' -File |
                Sort-Object -Property @{ Expression = { $_.LastWriteTimeUtc }; Descending = $true },
                    @{ Expression = { $_.Name }; Descending = $true } | Select-Object -First 10)
        }
        if ($sqliteFiles.Count -gt 0) {
            $sqliteDestination = Join-Path $staging 'backups\sqlite'
            New-Item -ItemType Directory -Force -Path $sqliteDestination | Out-Null
            foreach ($file in $sqliteFiles) {
                Copy-Item -LiteralPath $file.FullName -Destination (Join-Path $sqliteDestination $file.Name) -Force
            }
        }

        Invoke-StagedDeploy $deployScript $staging $true
        $stagingTipBot = Join-Path $stagingApp 'TipBot'
        foreach ($name in @('TipBotUpdater.exe', 'TipBotUpdater.exe.config')) {
            if (-not [System.IO.File]::Exists((Join-Path $staging "updater\$name"))) {
                throw "Root updater verification failed: $name."
            }
        }
        $stagingActions = Join-Path $stagingApp 'data\actions.json'
        Write-AtomicUtf8Bom $stagingActions $info.Document
        Assert-PostWriteActions $stagingActions $info $import $live $manualBackup

        Assert-SourceUnchanged $snapshot
        Assert-CopiedFile (Join-Path $LegacyRoot 'data\auth.db') (Join-Path $stagingApp 'data\auth.db')
        Assert-CopiedFile (Join-Path $LegacyRoot 'TipBot\data\tipbot.db') (Join-Path $stagingTipBot 'data\tipbot.db')
        Assert-CopiedFile (Join-Path $LegacyRoot 'TipBot\config\settings.json') (Join-Path $stagingTipBot 'config\settings.json')
        Assert-CopiedFile (Join-Path $LegacyRoot 'TipBot\assets\rakiyana_avatar_icon.png') (Join-Path $stagingTipBot 'assets\rakiyana_avatar_icon.png')
        Test-SqliteIntegrityIfFeasible (Join-Path $stagingTipBot 'data\tipbot.db') $stagingTipBot
        Assert-HostClosed $LegacyRoot $fixtureMode
        Assert-SourceUnchanged $snapshot
        if ([System.IO.Directory]::Exists($InstallRoot) -or [System.IO.File]::Exists($InstallRoot)) {
            throw 'Migration destination appeared during staging; atomic rename refused.'
        }
        # The sibling staging directory makes this single rename the publication boundary.
        [System.IO.Directory]::Move($staging, $InstallRoot)
        $stagingActive = $false
        $finalApp = Join-Path $InstallRoot 'app'
        if (-not $NoStart) {
            [void](Start-Process -FilePath (Join-Path $finalApp 'Streamer.bot.exe') -WorkingDirectory $finalApp)
        }
        $finalBackup = Join-Path $InstallRoot "backups\manual\$stamp"
        Write-Host "Migration verified: central fields changed $($info.CentralChanged)/2; wrapper byteCode changed $($info.WrappersChanged)/8."
        Write-Host "Actions preserved: $($info.ActionCount); queues: $($info.QueueCount); triggers: $($info.TriggerCount). Backup: $finalBackup"
        Write-Host "Legacy host left untouched: $LegacyRoot"
        if (-not $NoStart) {
            Write-Host 'Streamer.bot start requested after atomic migration from InstallRoot\app.'
        }
    }
    finally {
        if ($stagingActive -and [System.IO.Directory]::Exists($staging)) {
            Remove-Item -LiteralPath $staging -Recurse -Force
        }
    }
}

try {
    if ($Migrate) {
        Invoke-Migration
    }
    else {
        Invoke-NormalUpdate
    }
}
catch {
    Write-Host ('UPDATE FAILED: ' + $_.Exception.Message)
    exit 1
}
