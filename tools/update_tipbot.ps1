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
$TipBotQueueId = 'afbddd93-30b4-541f-8d6d-1582878bd657'
$ChatActionName = 'TipBot Chat Message'
$ExistingWrappers = [ordered]@{
    'TipBot Chat Message' = @('ee8f0f39-dde6-5617-ba16-8ba259d7b147', 'ProcessChatMessage')
    'TipBot Tip Command' = @('0d3f039d-f47f-54ff-a099-f082db6c3788', 'TipCommand')
    'TipBot Balance Command' = @('13e7152c-4e04-5d45-84e9-d30b1a5c4788', 'BalanceCommand')
    'TipBot Donation' = @('46a99b45-42bc-5e5e-afc3-aac6872d5d0e', 'ProcessDonation')
    'TipBot Outbox Retry' = @('743b71d6-b5bd-5ee7-93e9-bea196b5959f', 'RetryOutbox')
    'TipBot Startup' = @('2f710dda-f930-5877-887b-8cb3dedeffef', 'Startup')
    'TipBot Online Backup' = @('29c87511-f1b4-5e55-b3c0-d3ca34fd737b', 'OnlineBackup')
    'TipBot Admin Grant' = @('a25d6603-0b4d-515c-96b5-e5280b3453c5', 'AdminGrantCommand')
}
$NewTipBlockActions = [ordered]@{
    'TipBot Block Tips' = @('bba1b0a9-fb96-5a63-8078-ac244af0ed1c', 'BlockTipsCommand')
    'TipBot Unblock Tips' = @('ab00fee9-b6d4-5bbb-9c25-b44643796f05', 'UnblockTipsCommand')
}
$Wrappers = [ordered]@{}
foreach ($name in $ExistingWrappers.Keys) { $Wrappers[$name] = $ExistingWrappers[$name] }
foreach ($name in $NewTipBlockActions.Keys) { $Wrappers[$name] = $NewTipBlockActions[$name] }
$CommandActionNames = @(
    'TipBot Tip Command', 'TipBot Balance Command', 'TipBot Admin Grant',
    'TipBot Block Tips', 'TipBot Unblock Tips')
$BaseCommandNames = @('TipBot !tip', 'TipBot !тип', 'TipBot !t', 'TipBot !скокатипов', 'TipBot !датьтипы')
$TipBlockCommandNames = @('TipBot !остудить', 'TipBot !помиловать')
# id, alias, location, bound action, deterministic type-401 trigger id
$LegacyNativeCommands = [ordered]@{
    'TipBot !tip' = @('b7dc294a-a8aa-56a1-9c93-6620ffb09840', '!tip', 1, 'TipBot Tip Command', 'a4cb2ce4-4643-5bc0-a77c-a13ff13e8bfe')
    'TipBot !тип' = @('67943330-2639-5cbd-a281-01ba8a6c61a2', '!тип', 1, 'TipBot Tip Command', 'ce3039d7-6dda-578c-a7ad-e7a6617eaacb')
    'TipBot !t' = @('2f39d8ea-465f-51cd-ba60-7332127eaf56', '!t', 1, 'TipBot Tip Command', '27c283fb-8f3f-5962-818d-a67a74c4754a')
    'TipBot !скокатипов' = @('45a20081-5626-5544-bd7a-ecf9e98021c7', '!скокатипов', 1, 'TipBot Balance Command', '918547d7-d7db-52f0-ab04-3d2897536059')
    'TipBot !датьтипы' = @('47375fb2-b039-539d-874c-23e290e78eac', '!датьтипы', 0, 'TipBot Admin Grant', 'e5fa74f1-de76-5022-a2ad-e90a5e9c0b82')
    'TipBot !остудить' = @('d59ac411-b8c5-5aa6-9221-57f8890e218c', '!остудить', 0, 'TipBot Block Tips', 'd7d96e91-2ac0-5b93-8c2b-fe30fc3c3c0f')
    'TipBot !помиловать' = @('c26ea335-61b3-55c6-aa4c-710568815cd0', '!помиловать', 0, 'TipBot Unblock Tips', 'b518b2bd-de63-5760-8210-23c90668f836')
}
# guard, true group, break, false group, send-message
$NativeResponseIds = [ordered]@{
    'TipBot Chat Message' = @('00833992-584d-5cd3-ae2e-e89892f91ed0', 'c07da2b3-131d-50a8-9b91-48288ab7a376', 'fd166521-0c40-5532-8ee4-297b91954701', '1759b13f-ea45-56ac-9316-f1e63e1e3d26', 'de31565d-c1d3-5b39-a061-dc5db0a1a5cf')
    'TipBot Tip Command' = @('61f2410f-8f98-5152-bdfa-a2f81c26a3ce', '193b8873-d43b-5887-86ed-94ba00426030', '144d8529-3d73-530d-99ea-44ca1940e422', '88081a9a-21df-5bd1-9ede-cce816eef2fb', '726e1bd0-ae54-5b65-b948-18694478b1a9')
    'TipBot Balance Command' = @('fb54c21a-96c2-54c9-9a13-c868acedf4de', '3fe644ca-cc98-53dc-b175-832f40846678', 'f041d80b-b645-5df1-9bd0-91d7427fe284', '0b9741cc-0609-5eda-b462-1d8ac355c259', '12fc6fc1-99eb-5fd0-9dae-e041662a65e2')
    'TipBot Admin Grant' = @('b29cbeab-a84a-5b9c-8b84-124ad39b0f1e', 'f2f82129-7e68-55f5-aeb9-caf843d592b7', 'a6b3f277-93e0-55cd-bda5-002bc0d0f106', 'c5d66d80-dac2-5fe7-b398-4f07478b8b10', '8f205ff2-31c0-5d6c-a3c4-72e477df45ed')
    'TipBot Block Tips' = @('68c8d671-ff8c-5a4f-b07c-fcccf9a35eef', 'c642f268-b887-53d6-80fc-a90fbdf6f44c', 'e17bba30-528b-56f1-9026-92b45dabaffa', '8d5ecf4b-e28e-5732-a68a-853971bb3e84', 'faf5774d-aa9d-53f3-9399-ff2b0aef68dd')
    'TipBot Unblock Tips' = @('61ffea86-91e9-556c-9a77-82c08892219a', '7b0a0fc1-2047-585d-b3a1-0af96868cc30', '27a78e98-2ab8-5b54-bbf4-b7a8884a5c7c', '9285915e-95f6-5f2c-93d6-d8d80fe6d413', '1c7b90c2-d1b4-5796-8bef-32c6624e5fec')
}
$LegacyCommandIds = @($LegacyNativeCommands.Values | ForEach-Object { $_[0] })
$LegacyTriggerIds = @($LegacyNativeCommands.Values | ForEach-Object { $_[4] })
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

function Get-JsonValueKind([object]$Value) {
    if ($null -eq $Value) { return 'null' }
    if ($Value -is [string] -or $Value -is [char]) { return 'string' }
    if ($Value -is [bool]) { return 'boolean' }
    if ($Value -is [System.Collections.IEnumerable] -and
        $Value -isnot [System.Collections.IDictionary]) { return 'array' }
    $numericTypes = @(
        [System.TypeCode]::Byte, [System.TypeCode]::SByte,
        [System.TypeCode]::Int16, [System.TypeCode]::UInt16,
        [System.TypeCode]::Int32, [System.TypeCode]::UInt32,
        [System.TypeCode]::Int64, [System.TypeCode]::UInt64,
        [System.TypeCode]::Single, [System.TypeCode]::Double, [System.TypeCode]::Decimal)
    if ($numericTypes -contains [System.Type]::GetTypeCode($Value.GetType())) { return 'number' }
    if ($Value -is [pscustomobject]) { return 'object' }
    throw "Unsupported JSON value type in contract comparison: $($Value.GetType().FullName)."
}

function Test-JsonEquality([object]$Left, [object]$Right) {
    $leftKind = Get-JsonValueKind $Left
    $rightKind = Get-JsonValueKind $Right
    if ($leftKind -cne $rightKind) { return $false }
    switch ($leftKind) {
        'null' { return $true }
        'string' {
            return [System.String]::Equals([string]$Left, [string]$Right,
                [System.StringComparison]::Ordinal)
        }
        'boolean' { return ([bool]$Left -eq [bool]$Right) }
        'number' {
            return [decimal]::Equals(
                [System.Convert]::ToDecimal($Left, [System.Globalization.CultureInfo]::InvariantCulture),
                [System.Convert]::ToDecimal($Right, [System.Globalization.CultureInfo]::InvariantCulture))
        }
        'array' {
            $leftItems = @($Left)
            $rightItems = @($Right)
            if ($leftItems.Count -ne $rightItems.Count) { return $false }
            for ($index = 0; $index -lt $leftItems.Count; $index++) {
                if (-not (Test-JsonEquality $leftItems[$index] $rightItems[$index])) { return $false }
            }
            return $true
        }
        'object' {
            $leftProperties = @($Left.PSObject.Properties)
            $rightProperties = @($Right.PSObject.Properties)
            if ($leftProperties.Count -ne $rightProperties.Count) { return $false }
            foreach ($property in $leftProperties) {
                $other = $Right.PSObject.Properties[$property.Name]
                if ($null -eq $other -or $other.Name -cne $property.Name -or
                    -not (Test-JsonEquality $property.Value $other.Value)) { return $false }
            }
            return $true
        }
    }
    throw "Unexpected JSON value kind: $leftKind."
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

function Find-DeterministicCommand([object[]]$Commands, [string]$Name, [string]$Id, [string]$Label) {
    $matches = @($Commands | Where-Object { $_.id -eq $Id -or $_.name -eq $Name })
    if ($matches.Count -ne 1 -or $matches[0].id -ne $Id -or $matches[0].name -ne $Name) {
        throw "$Label command is missing/ambiguous or has wrong deterministic ID/name: $Name."
    }
    return $matches[0]
}

function Assert-CommandBindingContract([object]$Current, [object]$Imported, [string]$Label) {
    foreach ($field in @('command', 'enabled', 'include', 'mode', 'location', 'ignoreBotAccount',
            'ignoreInternal', 'sources', 'caseSensitive', 'grantType', 'permittedUsers', 'permittedGroups')) {
        if ((Get-CanonicalJson $Current.$field) -cne (Get-CanonicalJson $Imported.$field)) {
            throw "$Label command field differs from the deterministic contract: $field."
        }
    }
}

function Test-CommandAlias([object]$Command, [string]$Alias) {
    foreach ($line in ([string]$Command.command -split "`r?`n")) {
        if ([System.String]::Equals($line.Trim(), $Alias, [System.StringComparison]::OrdinalIgnoreCase)) {
            return $true
        }
    }
    return $false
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
        'UserTipBlockRequest', 'UserTipBlockResult', 'UserTipBlockOutcome',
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

function New-ExpectedLegacyCommand([string]$Name) {
    $values = [object[]]$LegacyNativeCommands[$Name]
    $groups = @()
    if ([int]$values[2] -eq 0) { $groups = @('Broadcaster', 'Moderator') }
    return [pscustomobject][ordered]@{
        id = $values[0]
        name = $Name
        enabled = $true
        include = $true
        mode = 0
        command = $values[1]
        regexExplicitCapture = $false
        location = [int]$values[2]
        ignoreBotAccount = $true
        ignoreInternal = $true
        sources = 1
        persistCounter = $false
        persistUserCounter = $false
        caseSensitive = $false
        globalCooldown = 0
        userCooldown = 0
        group = 'TipBot'
        grantType = 0
        permittedUsers = @()
        permittedGroups = $groups
    }
}

function New-ExpectedLegacyTriggers([string]$ActionName) {
    $result = @()
    foreach ($values in $LegacyNativeCommands.Values) {
        if ($values[3] -cne $ActionName) { continue }
        $result += [pscustomobject][ordered]@{
            commandId = $values[0]
            id = $values[4]
            type = 401
            enabled = $true
            exclusions = @()
        }
    }
    return $result
}

function New-ExpectedNativeGuard([string]$ActionName) {
    $values = [object[]]$NativeResponseIds[$ActionName]
    $trueGroupId = $values[1]
    return [pscustomobject][ordered]@{
        input = '%tipBotResponse%'
        operation = 9
        value = $null
        autoType = $false
        subActions = @(
            [pscustomobject][ordered]@{
                random = $false
                subActions = @([pscustomobject][ordered]@{
                    id = $values[2]
                    weight = 0.0
                    type = 124
                    parentId = $trueGroupId
                    enabled = $true
                    index = 0
                })
                id = $trueGroupId
                weight = 0.0
                type = 99901
                parentId = $null
                enabled = $true
                index = 0
            },
            [pscustomobject][ordered]@{
                random = $false
                subActions = @()
                id = $values[3]
                weight = 0.0
                type = 99902
                parentId = $null
                enabled = $true
                index = 1
            }
        )
        id = $values[0]
        weight = 0.0
        type = 120
        parentId = $null
        enabled = $true
        index = 1
    }
}

function New-ExpectedNativeChatResponse([string]$ActionName) {
    $values = [object[]]$NativeResponseIds[$ActionName]
    return [pscustomobject][ordered]@{
        text = '%tipBotResponse%'
        pin = $false
        pinToStreamEnd = $false
        useBot = $true
        fallback = $false
        id = $values[4]
        weight = 0.0
        type = 10
        parentId = $null
        enabled = $true
        index = 2
    }
}

function Assert-CodeOnlyAction([object]$Action, [string]$Label) {
    $subActions = @($Action.subActions)
    if ($subActions.Count -ne 1 -or $subActions[0].type -ne 99999) {
        throw "$Label must be code-only."
    }
}

function Assert-NativeResponseTail([object]$Action, [string]$ActionName, [string]$Label) {
    $subActions = @($Action.subActions)
    if ($subActions.Count -ne 3 -or $subActions[0].type -ne 99999 -or
        $subActions[1].type -ne 120 -or $subActions[2].type -ne 10 -or
        -not (Test-JsonEquality $subActions[1] (New-ExpectedNativeGuard $ActionName)) -or
        -not (Test-JsonEquality $subActions[2] (New-ExpectedNativeChatResponse $ActionName))) {
        throw "$Label native empty-response guard/send layout differs: $ActionName."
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
    if ($imported.Count -ne 11) {
        throw 'Import must contain exactly ten wrappers plus TipBot Code.'
    }
    if (@($document.data.commands).Count -ne 0) {
        throw 'Import must contain zero native commands.'
    }
    $centralAction = Find-DeterministicAction $imported $CentralName $CentralId 'New'
    Assert-CodeOnlyAction $centralAction 'New TipBot Code'
    if ((Get-TriggerCount $centralAction) -ne 0) {
        throw 'New TipBot Code must be unbound.'
    }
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
        if ((Get-TriggerCount $action) -ne 0) {
            throw "New wrapper must be unbound; host triggers are manual: $name."
        }
        if ($name -ceq $ChatActionName) {
            Assert-NativeResponseTail $action $name 'New'
        }
        else {
            Assert-CodeOnlyAction $action "New $name"
        }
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

function Assert-RestoredDirectory([string]$Expected, [string]$Actual) {
    $expectedRoot = [System.IO.Path]::GetFullPath($Expected).TrimEnd('\', '/')
    $actualRoot = [System.IO.Path]::GetFullPath($Actual).TrimEnd('\', '/')
    $expectedFiles = @(Get-ChildItem -LiteralPath $expectedRoot -Recurse -File)
    $actualFiles = @(Get-ChildItem -LiteralPath $actualRoot -Recurse -File)
    $expectedPaths = @($expectedFiles | ForEach-Object { $_.FullName.Substring($expectedRoot.Length) })
    $actualPaths = @($actualFiles | ForEach-Object { $_.FullName.Substring($actualRoot.Length) })
    if (@(Compare-Object $expectedPaths $actualPaths -CaseSensitive).Count -ne 0) {
        throw "Restored directory file list differs: $Actual."
    }
    foreach ($expectedFile in $expectedFiles) {
        $relative = $expectedFile.FullName.Substring($expectedRoot.Length)
        $actualFile = Join-Path $actualRoot ($relative.TrimStart('\', '/'))
        if (-not [System.IO.File]::Exists($actualFile) -or
            (Get-FileSha256 $expectedFile.FullName) -cne (Get-FileSha256 $actualFile)) {
            throw "Restored file differs: $actualFile."
        }
    }
}

function Restore-FullBackup([string]$DataRoot, [string]$HostRoot, [string]$BackupRoot) {
    $tipBotRoot = Join-Path $HostRoot 'TipBot'
    $backupData = Join-Path $BackupRoot 'data'
    $backupTipBot = Join-Path $BackupRoot 'TipBot'
    if (-not [System.IO.Directory]::Exists($backupData) -or
        -not [System.IO.Directory]::Exists($backupTipBot)) {
        throw 'Full backup data/TipBot directories are missing.'
    }
    foreach ($path in @($DataRoot, $tipBotRoot)) {
        if ([System.IO.Directory]::Exists($path)) {
            Remove-Item -LiteralPath $path -Recurse -Force
        }
        elseif ([System.IO.File]::Exists($path)) {
            [System.IO.File]::Delete($path)
        }
    }
    Copy-Item -LiteralPath $backupData -Destination $DataRoot -Recurse -Force
    Copy-Item -LiteralPath $backupTipBot -Destination $tipBotRoot -Recurse -Force
    Assert-RestoredDirectory $backupData $DataRoot
    Assert-RestoredDirectory $backupTipBot $tipBotRoot
}

function Write-AtomicUtf8Bom([string]$Path, [object]$Document) {
    $json = Get-CanonicalJson $Document
    $encoding = [System.Text.UTF8Encoding]::new($true)
    $textBytes = $encoding.GetBytes($json)
    $preamble = $encoding.GetPreamble()
    $payload = [System.Byte[]]::new($preamble.Length + $textBytes.Length)
    [System.Array]::Copy($preamble, 0, $payload, 0, $preamble.Length)
    [System.Array]::Copy($textBytes, 0, $payload, $preamble.Length, $textBytes.Length)
    Write-AtomicBytes $Path $payload
}

function Write-AtomicBytes([string]$Path, [byte[]]$Payload) {
    $directory = [System.IO.Path]::GetDirectoryName($Path)
    $temporary = Join-Path $directory ('.tipbot-profile-' + [System.IO.Path]::GetRandomFileName() + '.tmp')
    try {
        $stream = [System.IO.FileStream]::new(
            $temporary, [System.IO.FileMode]::CreateNew, [System.IO.FileAccess]::Write,
            [System.IO.FileShare]::None)
        try {
            $stream.Write($Payload, 0, $Payload.Length)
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
        (Join-Path $LegacyRoot 'data\commands.json'),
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

function New-ExpectedDocument([object]$Live, [object]$LiveCommands, [object]$Import) {
    if ($Live.version -ne 24 -or $null -eq $Live.actions -or $Live.actions -isnot [System.Array] -or
        $null -eq $Live.queues -or $Live.queues -isnot [System.Array]) {
        throw 'Unexpected live actions.json schema; expected version 24 with actions/queues.'
    }
    if ($null -eq $LiveCommands.commands -or $LiveCommands.commands -isnot [System.Array]) {
        throw 'Unexpected live commands.json schema; expected a commands list.'
    }
    $queueMatches = @($Live.queues | Where-Object { $_.id -eq $TipBotQueueId })
    if ($queueMatches.Count -ne 1 -or $queueMatches[0].name -cne 'TipBot State' -or
        $queueMatches[0].blocking -ne $true) {
        throw 'Configured profile must contain the deterministic blocking TipBot State queue.'
    }
    $expected = Copy-Json $Live
    $expectedCommands = Copy-Json $LiveCommands
    $imported = @($Import.data.actions)
    $importCentralAction = Find-DeterministicAction $imported $CentralName $CentralId 'New'
    $importCentral = Find-SingleCodeBlock $importCentralAction 'New TipBot Code'
    $liveCentralAction = Find-DeterministicAction $Live.actions $CentralName $CentralId 'Live'
    Assert-CodeOnlyAction $liveCentralAction 'Live TipBot Code'
    $liveCentral = Find-SingleCodeBlock $liveCentralAction 'Live TipBot Code'
    if ($liveCentral.id -cne $CentralSubActionId) {
        throw 'Live central C# subAction ID differs; refusing to guess which block to patch.'
    }
    $expectedCentralAction = Find-DeterministicAction $expected.actions $CentralName $CentralId 'Expected'
    $expectedCentral = Find-SingleCodeBlock $expectedCentralAction 'Expected TipBot Code'
    $centralChanged = 0
    foreach ($field in @('byteCode', 'references')) {
        if ((Get-CanonicalJson $expectedCentral.$field) -cne (Get-CanonicalJson $importCentral.$field)) { $centralChanged++ }
        Set-ExistingProperty $expectedCentral $field $importCentral.$field 'Live central'
    }

    # Accept only a complete legacy command profile or a complete migrated profile.
    $baseCommandCount = 0
    $tipBlockCommandCount = 0
    foreach ($name in $LegacyNativeCommands.Keys) {
        $values = [object[]]$LegacyNativeCommands[$name]
        $matches = @($LiveCommands.commands | Where-Object { $_.id -eq $values[0] -or $_.name -eq $name })
        if ($matches.Count -gt 1 -or
            ($matches.Count -eq 1 -and ($matches[0].id -cne $values[0] -or $matches[0].name -cne $name))) {
            throw "Legacy TipBot command ID/name collision: $name."
        }
        if ($matches.Count -eq 1) {
            if ($BaseCommandNames -contains $name) {
                # Preserve the historical updater's acceptance of custom cooldowns/metadata
                # on the five older commands; the objects themselves are now removed.
                Assert-CommandBindingContract $matches[0] (New-ExpectedLegacyCommand $name) 'Legacy'
                $baseCommandCount++
            }
            else {
                if (-not (Test-JsonEquality $matches[0] (New-ExpectedLegacyCommand $name))) {
                    throw "Legacy TipBot command differs from the deterministic contract: $name."
                }
                $tipBlockCommandCount++
            }
        }
    }
    if (($baseCommandCount -ne 0 -and $baseCommandCount -ne 5) -or
        ($tipBlockCommandCount -ne 0 -and $tipBlockCommandCount -ne 2) -or
        ($baseCommandCount -eq 0 -and $tipBlockCommandCount -ne 0)) {
        throw 'Unsafe partial TipBot native-command state; expected a complete legacy or migrated state.'
    }
    $legacy = $baseCommandCount -eq 5
    $tipBlockActionCount = 0
    foreach ($name in $NewTipBlockActions.Keys) {
        $actionId = $NewTipBlockActions[$name][0]
        $matches = @($Live.actions | Where-Object { $_.id -eq $actionId -or $_.name -eq $name })
        if ($matches.Count -gt 1 -or
            ($matches.Count -eq 1 -and ($matches[0].id -cne $actionId -or $matches[0].name -cne $name))) {
            throw "Tip-block action ID/name collision: $name."
        }
        $tipBlockActionCount += $matches.Count
    }
    if (($legacy -and $tipBlockActionCount -ne $tipBlockCommandCount) -or
        (-not $legacy -and $tipBlockActionCount -ne 2)) {
        throw 'Unsafe partial tip-block action/command state.'
    }

    # Old trigger identities are legal only in their exact legacy bindings.
    foreach ($action in $Live.actions) {
        foreach ($trigger in @($action.triggers)) {
            if ($null -eq $trigger) { continue }
            $commandIdProperty = $trigger.PSObject.Properties['commandId']
            $oldReference = $LegacyTriggerIds -contains $trigger.id -or
                ($null -ne $commandIdProperty -and $LegacyCommandIds -contains $commandIdProperty.Value)
            if (-not $oldReference) { continue }
            $owner = ''
            foreach ($values in $LegacyNativeCommands.Values) {
                if ($values[4] -eq $trigger.id -or
                    ($null -ne $commandIdProperty -and $values[0] -eq $commandIdProperty.Value)) {
                    $owner = [string]$values[3]
                    break
                }
            }
            if (-not $legacy -or $action.name -cne $owner) {
                throw "Unknown/partial legacy command trigger state on $($action.name)."
            }
        }
    }

    $originalActionCount = @($Live.actions).Count
    $originalCommandCount = @($LiveCommands.commands).Count
    $queueCount = @($Live.queues).Count
    $originalTriggerCount = 0
    foreach ($action in $Live.actions) { $originalTriggerCount += Get-TriggerCount $action }
    $wrappersChanged = 0
    foreach ($name in $ExistingWrappers.Keys) {
        $actionId = $ExistingWrappers[$name][0]
        $liveAction = Find-DeterministicAction $Live.actions $name $actionId 'Live'
        if ($RequiredHostTriggers -contains $name) {
            $hostTriggerCount = Get-TriggerCount $liveAction
            if (($name -ceq $ChatActionName -and $hostTriggerCount -ne 1) -or
                ($name -cne $ChatActionName -and $hostTriggerCount -eq 0)) {
                throw "Required manual host trigger count is invalid on $name."
            }
        }
        $importedAction = Find-DeterministicAction $imported $name $actionId 'New'
        $liveBlock = Find-SingleCodeBlock $liveAction "Live $name"
        $importedBlock = Find-SingleCodeBlock $importedAction "New $name"
        if ($liveBlock.id -cne $importedBlock.id) {
            throw "C# subAction ID differs on $name; refusing to guess which block to patch."
        }
        Assert-ExactReferences $liveBlock @($Mscorlib) "Live $name"
        if ($name -ceq $ChatActionName) {
            if ($legacy) { Assert-CodeOnlyAction $liveAction "Legacy $name" }
            else { Assert-NativeResponseTail $liveAction $name 'Migrated' }
        }
        elseif ($CommandActionNames -contains $name) {
            if ($legacy) {
                $expectedTriggers = New-ExpectedLegacyTriggers $name
                if (-not (Test-JsonEquality @($liveAction.triggers) @($expectedTriggers))) {
                    throw "Legacy deterministic command triggers differ on $name."
                }
                Assert-NativeResponseTail $liveAction $name 'Legacy'
            }
            else {
                Assert-CodeOnlyAction $liveAction "Migrated $name"
                if ((Get-TriggerCount $liveAction) -ne 0) {
                    throw "Migrated command wrapper must remain unbound: $name."
                }
            }
        }
        else { Assert-CodeOnlyAction $liveAction "Live $name" }
        $expectedAction = Find-DeterministicAction $expected.actions $name $actionId 'Expected'
        $expectedBlock = Find-SingleCodeBlock $expectedAction "Expected $name"
        if ($expectedBlock.byteCode -cne $importedBlock.byteCode) { $wrappersChanged++ }
        Set-ExistingProperty $expectedBlock 'byteCode' $importedBlock.byteCode "Live $name"
        if ($legacy -and $name -ceq $ChatActionName) {
            $expectedAction.subActions = @(
                $expectedBlock,
                (Copy-Json (New-ExpectedNativeGuard $name)),
                (Copy-Json (New-ExpectedNativeChatResponse $name)))
        }
        elseif ($legacy -and $CommandActionNames -contains $name) {
            $expectedAction.triggers = @()
            $expectedAction.subActions = @($expectedBlock)
        }
    }

    $addedActions = 0
    foreach ($name in $NewTipBlockActions.Keys) {
        $actionId = $NewTipBlockActions[$name][0]
        $importedAction = Find-DeterministicAction $imported $name $actionId 'New'
        $matches = @($Live.actions | Where-Object { $_.id -eq $actionId -or $_.name -eq $name })
        if ($matches.Count -eq 0) {
            $expected.actions += (Copy-Json $importedAction)
            $addedActions++
            continue
        }
        $liveAction = $matches[0]
        $liveBlock = Find-SingleCodeBlock $liveAction "Live $name"
        $importedBlock = Find-SingleCodeBlock $importedAction "New $name"
        if ($liveBlock.id -cne $importedBlock.id) {
            throw "C# subAction ID differs on $name; refusing to guess which block to patch."
        }
        Assert-ExactReferences $liveBlock @($Mscorlib) "Live $name"
        if ($legacy) {
            $expectedTriggers = New-ExpectedLegacyTriggers $name
            if (-not (Test-JsonEquality @($liveAction.triggers) @($expectedTriggers))) {
                throw "Legacy deterministic command triggers differ on $name."
            }
            Assert-NativeResponseTail $liveAction $name 'Legacy'
        }
        else {
            Assert-CodeOnlyAction $liveAction "Migrated $name"
            if ((Get-TriggerCount $liveAction) -ne 0) {
                throw "Migrated command wrapper must remain unbound: $name."
            }
        }
        $expectedAction = Find-DeterministicAction $expected.actions $name $actionId 'Expected'
        $expectedBlock = Find-SingleCodeBlock $expectedAction "Expected $name"
        if ($expectedBlock.byteCode -cne $importedBlock.byteCode) { $wrappersChanged++ }
        Set-ExistingProperty $expectedBlock 'byteCode' $importedBlock.byteCode "Live $name"
        if ($legacy) {
            $expectedAction.triggers = @()
            $expectedAction.subActions = @($expectedBlock)
        }
    }
    $expectedCommands.commands = @($LiveCommands.commands | Where-Object {
        $LegacyCommandIds -notcontains $_.id
    })

    # Semantic safety diff: only the deterministic TipBot objects may change.
    $tipBotActionIds = @($CentralId) + @($Wrappers.Values | ForEach-Object { $_[0] })
    $beforeOtherActions = @($Live.actions | Where-Object { $tipBotActionIds -notcontains $_.id })
    $afterOtherActions = @($expected.actions | Where-Object { $tipBotActionIds -notcontains $_.id })
    if (-not (Test-JsonEquality $beforeOtherActions $afterOtherActions)) {
        throw 'Internal safety diff detected an unrelated action/trigger mutation.'
    }
    $beforeRoot = Copy-Json $Live
    $afterRoot = Copy-Json $expected
    $beforeRoot.actions = @()
    $afterRoot.actions = @()
    if (-not (Test-JsonEquality $beforeRoot $afterRoot)) {
        throw 'Internal safety diff detected an actions.json root/timer/queue mutation.'
    }
    $beforeOtherCommands = @($LiveCommands.commands | Where-Object { $LegacyCommandIds -notcontains $_.id })
    $afterOtherCommands = @($expectedCommands.commands | Where-Object { $LegacyCommandIds -notcontains $_.id })
    if (-not (Test-JsonEquality $beforeOtherCommands $afterOtherCommands)) {
        throw 'Internal safety diff detected an unrelated command mutation.'
    }
    $beforeCommandRoot = Copy-Json $LiveCommands
    $afterCommandRoot = Copy-Json $expectedCommands
    $beforeCommandRoot.commands = @()
    $afterCommandRoot.commands = @()
    if (-not (Test-JsonEquality $beforeCommandRoot $afterCommandRoot)) {
        throw 'commands.json root settings would change.'
    }

    $triggerCount = 0
    foreach ($action in $expected.actions) { $triggerCount += Get-TriggerCount $action }
    $removedCommands = if ($legacy) { $baseCommandCount + $tipBlockCommandCount } else { 0 }
    $removedTriggers = if ($legacy) { $baseCommandCount + $tipBlockCommandCount } else { 0 }
    if (@($expected.actions).Count -ne $originalActionCount + $addedActions -or
        @($expectedCommands.commands).Count -ne $originalCommandCount - $removedCommands -or
        $triggerCount -ne $originalTriggerCount - $removedTriggers) {
        throw 'Native-command migration does not have the exact expected action/command/trigger counts.'
    }
    return [pscustomobject]@{
        Document = $expected
        CommandsDocument = $expectedCommands
        OriginalActionCount = $originalActionCount
        OriginalCommandCount = $originalCommandCount
        OriginalTriggerCount = $originalTriggerCount
        ActionCount = @($expected.actions).Count
        CommandCount = @($expectedCommands.commands).Count
        QueueCount = $queueCount
        TriggerCount = $triggerCount
        AddedActions = $addedActions
        RemovedCommands = $removedCommands
        RemovedTriggers = $removedTriggers
        RemovedResponseTails = if ($legacy) { 3 + $tipBlockCommandCount } else { 0 }
        AddedGenericResponses = if ($legacy) { 1 } else { 0 }
        CentralChanged = $centralChanged
        WrappersChanged = $wrappersChanged
    }
}

function Assert-PostWriteActions([string]$Path, [string]$CommandsPath, [object]$Info, [object]$Import,
    [object]$Original, [string]$BackupLocation) {
    $expected = $Info.Document
    $raw = [System.IO.File]::ReadAllBytes($Path)
    $rawCommands = [System.IO.File]::ReadAllBytes($CommandsPath)
    $verified = Read-JsonDocument $Path 'Post-write actions.json'
    $verifiedCommands = Read-JsonDocument $CommandsPath 'Post-write commands.json'
    if ($raw.Length -lt 3 -or $raw[0] -ne 0xEF -or $raw[1] -ne 0xBB -or $raw[2] -ne 0xBF -or
        $rawCommands.Length -lt 3 -or $rawCommands[0] -ne 0xEF -or $rawCommands[1] -ne 0xBB -or
        $rawCommands[2] -ne 0xBF -or
        (Get-CanonicalJson $verified) -cne (Get-CanonicalJson $expected) -or
        (Get-CanonicalJson $verifiedCommands) -cne (Get-CanonicalJson $Info.CommandsDocument)) {
        throw "Post-write actions/commands verification failed; original backup is preserved at $BackupLocation."
    }
    if (@($verified.actions).Count -ne $Info.ActionCount -or @($verified.queues).Count -ne $Info.QueueCount -or
        @($verifiedCommands.commands).Count -ne $Info.CommandCount) {
        throw "Post-write action/queue/command counts changed; original backup is preserved at $BackupLocation."
    }
    $verifiedTriggerCount = 0
    foreach ($action in $verified.actions) { $verifiedTriggerCount += Get-TriggerCount $action }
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
        if ($name -ceq $ChatActionName) {
            Assert-NativeResponseTail $verifiedAction $name 'Verified'
        }
        elseif ($CommandActionNames -contains $name) {
            Assert-CodeOnlyAction $verifiedAction "Verified $name"
            if ((Get-TriggerCount $verifiedAction) -ne 0) {
                throw "Post-write command wrapper is not unbound: $name."
            }
        }
        if ($RequiredHostTriggers -contains $name) {
            $originalAction = Find-DeterministicAction $Original.actions $name $actionId 'Original'
            if (-not (Test-JsonEquality $verifiedAction.triggers $originalAction.triggers)) {
                throw "Post-write host trigger verification failed; original backup is preserved at $BackupLocation."
            }
        }
    }
    foreach ($name in $LegacyNativeCommands.Keys) {
        $commandId = $LegacyNativeCommands[$name][0]
        if (@($verifiedCommands.commands | Where-Object { $_.id -eq $commandId -or $_.name -eq $name }).Count -ne 0) {
            throw "Post-write legacy native command survived: $name."
        }
    }
    foreach ($action in $verified.actions) {
        foreach ($trigger in @($action.triggers)) {
            if ($null -eq $trigger) { continue }
            $commandIdProperty = $trigger.PSObject.Properties['commandId']
            if ($LegacyTriggerIds -contains $trigger.id -or
                ($null -ne $commandIdProperty -and $LegacyCommandIds -contains $commandIdProperty.Value)) {
                throw "Post-write legacy type-401 trigger survived on $($action.name)."
            }
        }
    }
}

function Write-ProfileDocumentsWithRollback([string]$ActionsPath, [string]$CommandsPath, [object]$Info,
    [object]$Import, [object]$OriginalActions, [string]$BackupLocation) {
    $originalActionBytes = [System.IO.File]::ReadAllBytes($ActionsPath)
    $originalCommandBytes = [System.IO.File]::ReadAllBytes($CommandsPath)
    try {
        Write-AtomicUtf8Bom $ActionsPath $Info.Document
        Write-AtomicUtf8Bom $CommandsPath $Info.CommandsDocument
        Assert-PostWriteActions $ActionsPath $CommandsPath $Info $Import $OriginalActions $BackupLocation
    }
    catch {
        $updateFailure = $_.Exception.Message
        try {
            Write-AtomicBytes $ActionsPath $originalActionBytes
            Write-AtomicBytes $CommandsPath $originalCommandBytes
            $actionsRestored = [System.Linq.Enumerable]::SequenceEqual(
                [byte[]][System.IO.File]::ReadAllBytes($ActionsPath), [byte[]]$originalActionBytes)
            $commandsRestored = [System.Linq.Enumerable]::SequenceEqual(
                [byte[]][System.IO.File]::ReadAllBytes($CommandsPath), [byte[]]$originalCommandBytes)
            if (-not $actionsRestored -or -not $commandsRestored) { throw 'byte comparison failed' }
        }
        catch {
            throw "Profile write failed ($updateFailure); rollback also failed ($($_.Exception.Message)). Original backup: $BackupLocation."
        }
        throw "Profile write failed ($updateFailure); actions.json and commands.json were rolled back byte-exactly. Original backup: $BackupLocation."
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
    $commandsPath = [System.IO.Path]::GetFullPath((Join-Path $appRoot 'data\commands.json'))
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
    $liveCommands = Read-JsonDocument $commandsPath 'Live commands.json'
    $info = New-ExpectedDocument $live $liveCommands $import
    Assert-HostClosed $appRoot $fixtureMode
    New-FullBackup (Split-Path -Parent $ActionsPath) $appRoot $BackupRoot
    try {
        Invoke-StagedDeploy $deployScript $InstallRoot $false
        Write-ProfileDocumentsWithRollback $ActionsPath $commandsPath $info $import $live $BackupRoot

        if (-not $NoStart) {
            $hostExecutable = Join-Path $appRoot 'Streamer.bot.exe'
            if (-not [System.IO.File]::Exists($hostExecutable)) {
                throw "Update verified, but Streamer.bot executable is missing; backup is at $BackupRoot."
            }
            [void](Start-Process -FilePath $hostExecutable -WorkingDirectory $appRoot)
        }
    }
    catch {
        $updateFailure = $_.Exception.Message
        try {
            Restore-FullBackup (Split-Path -Parent $ActionsPath) $appRoot $BackupRoot
        }
        catch {
            $rollbackFailure = $_.Exception.Message
            throw "Normal update failed ($updateFailure); full data/TipBot rollback also failed ($rollbackFailure). Backup: $BackupRoot"
        }
        throw "Normal update failed ($updateFailure); app data and TipBot were restored byte-exactly. Backup: $BackupRoot"
    }

    Write-Host "TipBot update verified: central fields changed $($info.CentralChanged)/2; wrapper byteCode changed $($info.WrappersChanged)/10."
    Write-Host "Native-command migration: actions added $($info.AddedActions); commands/triggers removed $($info.RemovedCommands)/$($info.RemovedTriggers); old response tails removed $($info.RemovedResponseTails); generic responses added $($info.AddedGenericResponses)."
    Write-Host "Actions: $($info.OriginalActionCount) -> $($info.ActionCount); commands: $($info.OriginalCommandCount) -> $($info.CommandCount); queues: $($info.QueueCount); triggers: $($info.OriginalTriggerCount) -> $($info.TriggerCount). Backup: $BackupRoot"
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
    $sourceCommands = [System.IO.Path]::GetFullPath((Join-Path $sourceData 'commands.json'))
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
        -not [System.IO.File]::Exists($sourceCommands) -or
        -not [System.IO.Directory]::Exists($sourceTipBot)) {
        throw 'Migration source requires Streamer.bot.exe, data/actions.json, data/commands.json, and TipBot.'
    }
    $fixtureMode = -not (
        [System.String]::Equals($InstallRoot, $DefaultInstallRoot, [System.StringComparison]::OrdinalIgnoreCase) -and
        [System.String]::Equals($LegacyRoot, $DefaultLegacyRoot, [System.StringComparison]::OrdinalIgnoreCase))
    Assert-HostClosed $LegacyRoot $fixtureMode
    $snapshot = New-SourceSnapshot $LegacyRoot $ActionsPath
    # Strict package and semantic action validation must finish before the first write.
    $import = Read-VerifiedImport $ImportPath
    $live = Read-JsonDocument $ActionsPath 'Legacy actions.json'
    $liveCommands = Read-JsonDocument $sourceCommands 'Legacy commands.json'
    $info = New-ExpectedDocument $live $liveCommands $import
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
        $stagingCommands = Join-Path $stagingApp 'data\commands.json'
        Write-ProfileDocumentsWithRollback $stagingActions $stagingCommands $info $import $live $manualBackup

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
        Write-Host "Migration verified: central fields changed $($info.CentralChanged)/2; wrapper byteCode changed $($info.WrappersChanged)/10."
        Write-Host "Native-command migration: actions added $($info.AddedActions); commands/triggers removed $($info.RemovedCommands)/$($info.RemovedTriggers); old response tails removed $($info.RemovedResponseTails); generic responses added $($info.AddedGenericResponses)."
        Write-Host "Actions: $($info.OriginalActionCount) -> $($info.ActionCount); commands: $($info.OriginalCommandCount) -> $($info.CommandCount); queues: $($info.QueueCount); triggers: $($info.OriginalTriggerCount) -> $($info.TriggerCount). Backup: $finalBackup"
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
