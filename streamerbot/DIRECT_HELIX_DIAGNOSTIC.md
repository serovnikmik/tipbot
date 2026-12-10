# Controlled direct bot Helix chat diagnostic

This is a **separate, one-action diagnostic** for the confirmed Streamer.bot bot-chat failure. It is not part of the friend release and does not change normal TipBot responses. The artifacts were prepared and tested offline only: no live import, Twitch send, token read, or `C:\Streamer.bot` write was performed.

## Artifacts

- `streamerbot/DirectHelixDiagnosticAction.cs` — standalone C# 7.3/net48 `CPHInline`; no TipBot/SQLite dependency.
- `streamerbot/diagnostics.sb` — deterministic Streamer.bot 1.0.7 export schema 24.
- `streamerbot/diagnostics.sb.sha256` — SHA256 **`b1334deaca52deb770f669b1f4ac1f10d41e7831b341144f4628d02cce9b9760`**.
- `tools/build_diagnostics_sb.py` — deterministic builder and structural/source safety validator.
- `tools/apply_diagnostics.py`, `tools/remove_diagnostics.py`, `tools/diagnostics_profile.py` — closed-host apply/remove implementation.
- `tools/DiagnosticsSyntaxValidation.csproj`, `tools/prepare_diagnostics_validation.py` — compile-only validation against CPH stubs.
- `tools/DirectHelixDiagnosticRegression.cs`, `.csproj` — recording-only fake-host regression; no network implementation.
- `tools/test_diagnostics_profile.py` — disposable closed-host profile fixture.
- `tools/AssemblyPathInspection.cs` — read-only Mono.Cecil member/IL inspector used for the installed-assembly evidence below.

The import contains exactly one enabled action, one C# subAction, one enabled type-401 command binding, and one enabled command. It contains **no queue, timer, socket, startup trigger, autorun action, native Send Message subAction, or other action**. The command is Basic/Exact, Twitch-only, ignores bot/internal messages, has no permitted users, and its only Allow group is **Broadcaster**.

| Object | Deterministic ID |
| --- | --- |
| Action `TipBot Direct Helix Diagnostic` | `5e7dfd29-7e5f-59a4-b4e4-303b574ddbb6` |
| C# subAction | `1cea919d-1e4d-578f-85a2-63b57e48d4f8` |
| Command trigger | `d62bd1b5-33b7-5ac3-b17c-61a13b2f0598` |
| Command `TipBot !tipbotdiag` | `7171ea71-3b55-559b-b4fc-cdd2e60cb844` |

## Confirmed reflection path

Read-only Mono.Cecil inspection of the installed Streamer.bot 1.0.7 assemblies established this exact path:

```text
CPH (runtime proxy type _vsH6PCWY5kXBrdG5BInaiXzOJB2)
  -> private readonly instance field _twitchService
     type _V9hBGmrnMAK1VH3sAfq9kELOfUM
  -> private readonly instance field _9YM78frvqw6BFLzgJoiqC4AXHV2
     type _4zCJvguCYcq8EHl0xBmpmHw1YSD
  -> public instance method _lJJDvucfEpQGTyw4E7qo8ZOFFnR(
       string broadcasterId,
       string senderId,
       string message,
       string replyParentMessageId,
       bool forSourceOnly)
     returns Task<_7g275nFIUcumfmWk6Ua4pZOAISH>
```

`CPH.SendMessage(string,bool,bool)` is on that same proxy and its closure reaches the same Twitch service. The diagnostic does **not** call `CPH.SendMessage`; it uses the field path above so it can await and inspect the Helix result.

The result's public zero-argument getters were confirmed in `Twitch.ClientApi.dll`:

| Getter | Returned diagnostic field | CLR type |
| --- | --- | --- |
| `_wRF2teibJ0SPS8OKXKY4A3hkg0H()` | `messageId` | `string` |
| `_ZLytL5r88FLsNv1cNb38ixy0uyc()` | `isSent` | `bool` |
| `_oFElQJwFDDz6ezsbqiIC4ixYZzQ()` | `dropCode` | `string` |
| `_4DOWC8VfHHxOBJDxy4CkNoThfdn()` | `dropReason` | `string` |

`CPH.TwitchGetBot()` and `CPH.TwitchGetBroadcaster()` are public supported proxy methods returning `TwitchUserInfo`; `UserId` is the inherited public string property on `BaseUserInfo`. The action uses those APIs, not token/client configuration fields.

Assembly evidence hashes:

```text
Streamer.bot.exe                    25d7d968d60a9905e11d3c1f771788ac60c4235775b685d7a7a186fbb236471b
Twitch.ClientApi.dll                48cabf9081f67efcac827dd7070f0cfce971b39da0417cd7c495dc1228389271
Streamer.bot.Plugin.Interface.dll   aa6d8eeffa06eeb7f3e62bc6e296ce2301b67fcfdf538e46dc7676feb202bbbc
```

The names are version-specific. Any missing/ambiguous field, method, result getter, signature, identity, null configured object, or unexpected object type fails closed. All metadata and both numeric Twitch IDs are validated **before the sole send invocation**.

## One execution's behavior

1. Read bot and broadcaster `UserId` through CPH.
2. Resolve and validate the complete path and all result getters without inspecting token/header members.
3. Construct plain ASCII `TIPBOT DIRECT HELIX DIAG <utc>` with a seven-fractional-digit UTC timestamp.
4. Invoke the configured bot client **once**, with `replyParentMessageId=null` and `forSourceOnly=false`.
5. Await the returned `Task<T>` with `ConfigureAwait(false)` and read its result.
6. Log only:

```text
TIPBOT DIRECT HELIX DIAG RESULT messageId=<value>; isSent=<value>; dropCode=<value>; dropReason=<value>
```

On failure it logs only the sanitized exception type, task/invocation status, and a public numeric/enum `StatusCode` when available. Exception messages, stack traces, request headers, tokens, client configuration, Twitch IDs, and diagnostic message text are not logged. A returned `isSent=false` is still a completed diagnostic action; exceptions return `false`. There is no retry or fallback send.

## Apply, run once, remove

The action is intended to be run later **manually through Test Trigger**, not at startup. Test Trigger needs no chat arguments because identities come from CPH.

1. Close Streamer.bot yourself. From the task directory run:

   ```bash
   python tools/apply_diagnostics.py
   ```

2. Start Streamer.bot, compile the diagnostic C# if the host requests it, select **TipBot Direct Helix Diagnostic**, and use **Test Trigger once**. Do not also issue `!tipbotdiag` unless a second intentional send is desired; either route performs one send per execution.
3. Inspect the single result/error log. A Helix result is more specific than the native fire-and-forget path; preserve the four values for diagnosis.
4. Close Streamer.bot yourself and remove the diagnostic:

   ```bash
   python tools/remove_diagnostics.py
   ```

Both scripts refuse a running process or host lock, verify the import checksum/deterministic source and exact IDs, perform two closed-host checks, and never start/stop the host. They touch only `actions.json` and `commands.json` when changes are needed, preserve every unrelated action/command/subAction/trigger/timer/queue/root setting semantically, write atomically as UTF-8 BOM, post-verify, and roll back byte-exactly on failure. Timestamped byte-exact backups of **both** files are created in `C:\Streamer.bot\data` even for an idempotent/no-op run.

Apply refuses conflicting names, IDs, aliases, modified diagnostic objects, or deterministic ID collisions. Remove deletes only the exact imported diagnostic objects; it refuses to delete a locally modified diagnostic action/command rather than guessing. Restoration backups remain available for manual recovery.

## Offline validation

Reproduce from the task directory:

```bash
export DOTNET_CLI_HOME="$PWD/.dotnet-home"
export NUGET_PACKAGES="$PWD/.nuget/packages"
export DOTNET_CLI_TELEMETRY_OPTOUT=1

python tools/build_diagnostics_sb.py
python tools/prepare_diagnostics_validation.py
dotnet build tools/DiagnosticsSyntaxValidation.csproj -c Release --nologo -p:Platform=x64
dotnet build tools/DirectHelixDiagnosticRegression.csproj -c Release --nologo -p:Platform=x64
tools/bin/DiagnosticsRegression/x64/Release/net48/DirectHelixDiagnosticRegression.exe
python tools/test_diagnostics_profile.py
```

Passed locally:

- C# **7.3/net48**, CPH stubs: **0 warnings, 0 errors**.
- Fake configured service/client: exact broadcaster/sender IDs, null reply, `forSourceOnly=false`, unique ASCII text, one invocation, awaited success/drop result fields.
- Null configured client and invalid identity: failure before send. Synchronous/asynchronous failures: one invocation, sanitized type/status, optional HTTP status, no secret exception text.
- Deterministic `.sb` bytes and IDs, semantic SBAE/base64/gzip/JSON round-trip, embedded-source equality, one action/command/trigger, Broadcaster-only permission, and no autorun/timer/queue/socket.
- Disposable **13-action/13-trigger/7-command** fixture: apply adds exactly one of each required object, unrelated data survives, remove restores the original semantic documents, repeat runs are safe, exact backups pass, lock/wrong-ID/alias/collision/modified-object cases refuse before writes, and an injected second-file failure rolls back byte-exactly.

No real Twitch send is possible in these harnesses; their client only records calls and returns synthetic results. Live host compilation and the single manual Test Trigger remain the only outstanding steps.
