# Streamer.bot 1.0.7 TipBot integration artifacts

**Prepared offline only. Nothing was imported, deployed, authorized, or executed in live Streamer.bot.**

## Import artifacts and source

- `install.patched.sb` — preserved DonationAlerts v1.1.0 patch; import **first**.
- `install.patched.sb.sha256` — its deterministic-build checksum.
- `tipbot.sb` — separate, deterministic thin-adapter import; import **after** `install.patched.sb`.
- `tipbot.sb.sha256` — TipBot import checksum.
- `diagnostics_da.sb` and `.sha256` — separate controlled two-call DonationAlerts rendering diagnostic; see `DA_RENDERING_DIAGNOSTIC.md`. Not part of normal TipBot execution.
- `../tools/apply_da_diagnostics.py` / `../tools/remove_da_diagnostics.py` — closed-host configured-profile central update plus exact diagnostic add/remove.
- `TipBotAdapter.cs` — named **TipBot Method Collection** C# block. It contains host argument mapping, outbox dispatch, initialization, and backup calls; balances and idempotency remain in `TipBot.dll`. It has no TipBot/SQLite compile-time types or references and crosses the runtime boundary entirely by reflection.
- `ChatMessageAction.cs`, `TipCommandAction.cs`, `BalanceCommandAction.cs`, `AdminGrantAction.cs`, `BlockTipsAction.cs`, `UnblockTipsAction.cs`, `DonationAction.cs`, `OutboxRetryAction.cs`, `StartupAction.cs`, `BackupAction.cs` — minimal action wrappers containing one `CPH.ExecuteMethod` followed by `return true`. Assembly loading belongs exclusively to the central named method; handled C# `false` results cannot suppress native responses.
- `CPH_API.md` — callable CPH methods, exact trigger arguments, live detection, and outbox contract.
- `VALIDATION.md` — offline checks and host-only validation boundaries.
- `../tools/build_tipbot_sb.py` — deterministic builder plus semantic/reference validator.
- `../tools/AdapterSyntaxValidation.csproj` — C# 7.3/.NET Framework 4.8 Roslyn compile-only project.
- `../tools/validate_tipbot_contract.py` — adapter/host-contract static checks.
- `../tools/deploy_tipbot.ps1` — operator-invoked fixed-path build/deploy script; it never stops or starts Streamer.bot.
- `../tools/patch_live_commands_and_chat.py` — legacy closed-host combined patch for three single-alias tip commands/bindings, central code/references, and seven wrappers; backs up and atomically verifies both actions/commands JSON files.
- `../tools/patch_live_admin_grant.py` — closed-host two-file patch that updates existing central/wrappers and adds exactly one deterministic admin action, native Basic/Start command, Broadcaster+Moderator Allow permissions, and type-401 binding while preserving unrelated profile data.
- `../tools/patch_live_central_reflection.py` — closed-host, fixed-path code-only patch for central `byteCode`/`references` and all eight wrapper `byteCode` fields after the five-command schema (including admin grant) is current.
- `../tools/patch_live_da_oauth.py` — closed-host patch for only DonationAlerts central `byteCode`, retaining all bindings, references, precompile, TipBot, commands, and timers.
- `../tools/patch_live_roles_bot_alert.py` — legacy combined closed-host code-only patch for robust admin authorization and pending custom alerts (`is_shown=0`).
- `../tools/patch_live_native_chat.py` and `native_chat_schema.py` — closed-host current-profile patch and shared deterministic schema for exactly three guarded native type-10 responses; updates central/all eight wrappers while preserving every unrelated field/file.
- `../tools/OAuthListenerRegression.csproj`, `OAuthListenerRegression.cs`, `run_oauth_listener_regression.py` — real C# 7.3/net48 loopback listener lifecycle regression; no token exchange or external network.
- `../tools/WrapperSyntaxValidation.csproj` — C# 7.3/net48 wrapper compilation without TipBot or SQLite references.
- `../tools/HostLoaderSmoke.csproj`, `HostLoaderSmoke.cs`, `HostLoaderSmokeStubs.cs`, `run_host_loader_smoke.py` — real net48 separate-AppDomain harness with recording-only CPH stubs and an isolated temporary DB.

Rebuild both imports without changing the DonationAlerts patch:

```bash
python tools/build_patched_sb.py
python tools/build_tipbot_sb.py
python tools/build_diagnostics_da_sb.py
```

`build_tipbot_sb.py` refuses to build if `install.patched.sb` differs from its approved SHA256. The TipBot import uses export schema 24 / `exportedFrom: 1.0.7`, fixed UUIDs, and embedded source equal to the `.cs` files.

## Fixed runtime layout

The adapters and deploy script intentionally use absolute paths:

| Purpose | Path |
| --- | --- |
| Root | `C:\Streamer.bot\TipBot` |
| Core and managed SQLite | `C:\Streamer.bot\TipBot\bin\TipBot.dll`, `System.Data.SQLite.dll` |
| Native SQLite | `C:\Streamer.bot\TipBot\bin\e_sqlite3.dll` |
| Database | `C:\Streamer.bot\TipBot\data\tipbot.db` |
| Configuration | `C:\Streamer.bot\TipBot\config\settings.json` |
| Online backups | `C:\Streamer.bot\TipBot\backups` |
| Overlay and static assets | `C:\Streamer.bot\TipBot\overlay`, `C:\Streamer.bot\TipBot\assets` |
| Cached Twitch avatars | `C:\Streamer.bot\TipBot\data\avatars` |

The central `.sb` method collection references only framework `mscorlib`, `System`, and `System.Core`; thin wrappers retain only `mscorlib`. The central adapter first loads native `e_sqlite3.dll` by absolute path, then calls `Assembly.LoadFrom` for `System.Data.SQLite.dll`, then `TipBot.dll`, all inside its own named-method AppDomain. Reflection constructs configuration/engine/DTOs and reads every result. No `dynamic` or `Microsoft.CSharp` is used. Wrappers no longer call `Assembly.LoadFrom`. **Do not copy TipBot/SQLite DLLs into `C:\Streamer.bot` or `C:\Streamer.bot\dlls`; those copies are not needed.** No second application, worker thread, or library timer is created.

The imported **TipBot State** queue is blocking. Every imported TipBot action uses it and is non-concurrent, serializing host mutations in addition to the core's SQLite transactions. The three tip aliases and balance command use Basic/**Exact** matching, so `!t` cannot consume `!test`. The separate **`!датьтипы`**, **`!остудить`** and **`!помиловать`** admin commands use Basic/**Start**, which official documentation requires when arguments follow the phrase; they have native Allow permissions for **Broadcaster** and **Moderator**, no permitted users, and a second fail-closed role gate in C#. The latter two set only local `tip_blocked`, never Twitch moderation or balances.

## Deploy and import (operator steps)

1. Back up the Streamer.bot profile. Close Streamer.bot yourself before replacing DLLs.
2. From the task directory, run:

   ```powershell
   powershell -NoProfile -ExecutionPolicy Bypass -File tools/deploy_tipbot.ps1
   ```

   The script builds `TipBot.csproj` Release/x64, creates the fixed directories, copies managed/native binaries plus overlay/frame/icons/font/sound, and installs the default configuration only if none exists. It preserves the database/avatar cache, refuses to run while Streamer.bot is running and never stops it.
3. Start Streamer.bot 1.0.7. Import `install.patched.sb`, then import `tipbot.sb` as a separate import.
4. Compile the DonationAlerts and TipBot C# blocks in the host. **DonationAlert Method Collection** and **TipBot Method Collection** are marked Precompile on Application start; neither method collection action has an executable trigger.
5. In **Commands**, enable upstream **`!da_connect`** and **`!da_start`** (both are disabled in the release import). For each, retain **only the `Broadcaster` permitted group**, remove inherited individual permitted users, and never grant Everyone/all chat users. Complete the bindings below, then run **`!da_connect` once** yourself as the broadcaster and authorize the patched custom-alert scope **within two minutes (120 seconds)**. Do not start parallel attempts while the listener is waiting. If it times out, wait for the action to finish before starting one fresh attempt. No token is stored in TipBot configuration or logged by these adapters.

To change keywords or other core settings later, edit `C:\Streamer.bot\TipBot\config\settings.json` and restart Streamer.bot. The engine loads configuration once at initialization.

### Patch an already imported live profile (offline)

For the multi-alias/chat-code fixes, close Streamer.bot yourself and run `python tools/patch_live_commands_and_chat.py` from the source/friend-release root. It verifies the latest `tipbot.sb` checksum and exact current deterministic action/command/subAction/trigger IDs, requires existing Chat Message/Donation/Startup host bindings, and creates timestamped byte-copy backups of both `actions.json` and `commands.json`. It reduces only the existing `TipBot !tip` command to the single `!tip` alias, inserts deterministic `TipBot !тип` and `TipBot !t`, sets exactly three intended type-401 tip triggers, and updates central `byteCode`/`references` plus all seven wrapper `byteCode` fields from the latest import. Both files are written atomically as UTF-8 BOM JSON and semantically verified after writing. Balance, every DonationAlerts code/command, Chat/Donation/Startup/timer triggers, queues, and unrelated settings are preserved. Re-running against current files is safe. Start the host only after the patch completes.

For the admin-grant feature on an already configured four-command profile, close Streamer.bot yourself and run `python tools/patch_live_admin_grant.py`. It verifies the latest checksum and deterministic current profile, requires the existing host bindings, creates timestamped byte backups of actions/commands, updates central plus seven existing wrappers, and adds exactly one `TipBot Admin Grant` action, one Basic/Start `TipBot !датьтипы` command with Allow Broadcaster+Moderator/no users, and one type-401 binding. Existing triggers/timers/queues/DonationAlerts settings remain unchanged; both writes are atomic UTF-8 BOM and post-verified. Re-running is idempotent. It refuses a running process or host lock and never starts/stops the host.

For a code-only update after the five-command schema (including `!датьтипы`) is already current, close Streamer.bot yourself and run `python tools/patch_live_central_reflection.py` from the source/friend-release root. The script refuses a running process or host lock, verifies the new `tipbot.sb` checksum, all nine exact deterministic TipBot action IDs/names and central subAction ID, deterministic command triggers including Admin Grant, and required existing Chat Message/Donation/Startup triggers. It preserves a timestamped byte-copy backup, replaces only central `byteCode` plus `references` and all eight embedded wrapper `byteCode` values from `tipbot.sb`, writes `actions.json` atomically as UTF-8 BOM JSON, and verifies all fields plus unchanged action/queue/trigger counts. Its disposable fixture contains the current **15 actions/15 triggers**, including both exact diagnostic actions, and proves that the admin action/command metadata, every diagnostic/native response subaction and empty guard, commands, timers, queues, and unrelated configuration survive unchanged. It does not modify `commands.json`, triggers, queues, timers, or central DonationAlerts code. Re-running against already current code is safe. Start the host only after the patch completes; no root/`dlls` assembly copies are needed.

To update only an already imported DonationAlerts OAuth listener, close the host and run `python tools/patch_live_da_oauth.py`. It verifies `install.patched.sb` and the exact main action/code IDs, creates a timestamped backup, replaces only `DonationAlert Method Collection.byteCode`, and verifies the atomic write. Precompile/references, Update Checker, every action/trigger/queue/command/timer, and all TipBot code remain byte-for-byte unchanged in the semantic document.

For the older admin-role/pending-alert code-only update, use `patch_live_roles_bot_alert.py`. For current native chat responses on the confirmed **13-action/13-trigger** profile, close the host and run **`python tools/patch_live_native_chat.py`**. It verifies the latest import and exact current IDs, creates `actions.json.pre-tipbot-native-chat-<timestamp>.bak`, updates central and all eight wrappers, and adds/replaces exactly one deterministic type-10 native response on each of Tip Command, Balance Command and Admin Grant. The response text is `%tipBotResponse%`, with `useBot=true`, `fallback=false`, `pin=false`, `pinToStreamEnd=false`, index 2 after the C# wrapper and native empty guard. The documented If/Else `Is Null or Empty` True-group Break prevents empty Twitch API calls on successful tips and duplicate admin grants. Other TipBot actions remain code-only; every existing DonationAlerts subaction/setting, trigger, command, timer, queue and unrelated field is preserved. Atomic UTF-8 BOM writing, full post-verification, byte backup and idempotency are covered only by `test_native_chat_patch.py` on a disposable fixture. The live patch was not run.

## Required host UI bindings

Native command objects and their Command Triggered references are included. Native chat/custom/startup trigger and timer payloads are **not** guessed offline. Make exactly these bindings in Streamer.bot 1.0.7:

1. **Action `TipBot Chat Message`**: add **Twitch → Chat → Chat Message**, enabled. Use one binding only. This action calls only `ProcessChatMessage`; it does not parse or execute commands. Do not add a second generic action that executes `!tip` or `!скокатипов`.
2. **Action `TipBot Donation`**: add **Custom → Code Event** for event code **`DA: Any donation`** (registered by the patched integration as **DA: Any donation** under Custom/DonationAlerts/Donations). Any is now always emitted, with exact/range emitted additionally. Keep the mutation action on Any only to avoid needless extra submissions; if it is accidentally also bound to exact/range, SQLite still deduplicates `daId`.
3. **Action `TipBot Startup`**: add **Core → Streamer.bot Started**, enabled. This initializes configuration/database, starts the loopback overlay listener and retries persisted outbox items once at host startup. The default production URL is `http://127.0.0.1:18765/overlay`; use the actual logged port if the default was occupied.
4. In **Services → Timers**, create **`TipBot Outbox Retry`**: Enabled, Repeat, non-random, **Interval 30 seconds**, **Lines 0**, action **`TipBot Outbox Retry`**.
5. In **Services → Timers**, create **`TipBot Online Backup`**: Enabled, Repeat, non-random, **Interval 21600 seconds (6 hours)**, **Lines 0**, action **`TipBot Online Backup`**.

Neither timer sends chat messages. The blocking state queue also prevents timer/startup/command overlap. No trigger or timer needs to be attached to `TipBot Code`.

Verify that OBS connection **0** is the active connection: live status is the documented `CPH.ObsIsStreaming(0)`. An OBS error is logged and treated as offline, so daily grants fail closed rather than accruing while status is unknown. Keep the Twitch broadcaster connected for channel events. Responses are native Twitch Send Message subactions using the configured **Bot Account** (`useBot=true`) with no broadcaster fallback; immediately before central C# sets `%tipBotResponse%`, it calls `CPH.TwitchGetBot()` and `CPH.TwitchGetBroadcaster()` and logs sanitized Info `TipBot response diagnostic: bot-ready=true/false` and `broadcaster-ready=true/false` (plus login only for a nonnull identity) to correlate the exact native send guard state. Reauthenticate that account and verify a current **`user:write:chat`** scope, then live-test a visible response; this offline update does not claim bot delivery works until that test passes.

At startup, before outbox recovery, `CPH.TwitchGetBot()` adds a sanitized diagnostic. The same bot identity read plus `CPH.TwitchGetBroadcaster()` also occur before every nonempty response argument handoff, with response logs at Info. **`bot-ready=false`** means the bot identity was unavailable and bot-only sends exit before Helix; **`bot-ready=true; login=...`** confirms only that the identity/login was readable. **`broadcaster-ready=false`** means the native send method also returns before Helix even for bot sends; **`broadcaster-ready=true; login=...`** confirms only that broadcaster identity/login was readable. These flags do not validate tokens, chat scopes, Helix/native send success, or **EventSub** connections/subscriptions/event delivery. EventSub may therefore work with either flag false or fail with either flag true. The diagnostics catch exceptions by type only and send no messages or tokens.

## Runtime behavior supplied by the adapters

- Every bound Twitch chat message supplies stable `msgId`, `userId`, `userName` (login), `user` (display name), and OBS streaming state to the core.
- Native commands are three separate single-alias objects **`TipBot !tip`**, **`TipBot !тип`**, **`TipBot !t`**, plus **`TipBot !скокатипов`** and **`TipBot !датьтипы`**. `TipBot Tip Command` has exactly three type-401 bindings, one per tip command. Both ordinary command paths call `EnsureUserAndDailyGrant` before their core operation. The generic chat action is not a command executor.
- **`!датьтипы имя_пользователя x`** accepts exactly two whitespace-delimited arguments, optional `@`, and an invariant unsigned decimal integer `1..1000000`. If full `message` is present, it must be exactly `!датьтипы target amount`. Otherwise `rawInput` accepts either Start-adjusted `target amount` or full `!датьтипы target amount`; `input0` is ignored entirely. A prefix lookalike such as `!датьтипыfake` is rejected in either source, and an invalid present full message cannot be bypassed by valid `rawInput`. Native Broadcaster/Moderator permissions remain unchanged. The independent fail-closed CPH gate accepts any valid documented host evidence: broadcaster `isBroadcaster` bool/string `true`, role int/string `4`, or exact `userId == broadcastUserId`; moderator `isModerator` bool/string `true` or role int/string `3`. Missing/malformed evidence and ordinary viewers are denied. Core `AdminGrant` uses one SQLite transaction, exact case-normalized existing login/display lookup, processed-`msgId` idempotency, checked paid addition and ledger reason `admin-grant`. It never ensures/creates a user, consumes a tip, or writes/dispatches outbox. Success sets `%tipBotResponse%` for the native bot/no-fallback response with target display name, amount and new paid balance; unknown/ambiguous targets receive clear responses without a grant. Live bot delivery still must be verified.
- A successful nonduplicate tip immediately enters sequential persistent-outbox dispatch after `ConsumeTip` has returned and committed. No-balance and other tip failures set a native chat response. Successful tips leave it explicitly empty, and the native If/Break guard skips Send Message entirely. A failed alert call does not roll back a successful tip or produce a misleading “tip failed” message.
- Balance responses contain separate **“Ежедневные”** and **“платные”** amounts.
- The DA producer formats original/converted numeric `double` values with invariant round-trip (`"R"`). Text donations parse `daAmountConverted` only as a strict invariant decimal with decimal point/exponent support and **no group separators or CurrentCulture fallback**. Thus 49.99/99.99/149.99 remain unchanged under de-DE/ru-RU; comma decimals and grouped forms are rejected rather than reinterpreted. Audio, unsupported types, absent required fields, invalid/negative amounts, and unknown users fail safely without an external API call in a core transaction.
- Production tip outbox items are passed to `LocalOverlayService` in `TipBot.dll`; DonationAlerts `SendCustomAlert` is not called. Enqueue does **not** acknowledge. The service keeps the original claim token privately and calls `AckOutbox` only for browser POST `/complete?id=...` after exit. Stop/reload/crash leaves the row claimed for existing lease recovery. Enqueue failures retain delayed retry/dead-letter behavior. Startup, immediate, and timer recovery claim one item immediately before each enqueue.
- The loopback `HttpListener` serves `/overlay`, `/queue.json`, `/complete` and a strict asset whitelist. There is no second process, dedicated thread, library timer, or OBS plugin. Start/Stop/Dispose are idempotent and AppDomain unload disposes the listener. Queue IDs are stable outbox IDs; four active slots and pending FIFO are shared with the single HTML page.
- `overlay/index.html` uses 9-second hold, right entry/exit, smooth lower-slot promotion and `textContent`. `/overlay?demo=1` explicitly enables fake local users without production outbox/ack; plain `/overlay` has no demo events. Chat `color` accepts only `#RRGGBB`, with a persisted eight-color fallback cycle. Avatar lookup is extended-info-by-ID then login, cached under `data/avatars`, with a local fallback icon on any failure.
- In OBS set source **`Типы`** to the logged `/overlay`, viewport 1920×1080 and Browser Source audio. Leave **`Донат`** on its existing DonationAlerts URL. Demo is available at `/overlay?demo=1` for visual verification only.
- Scheduled backup calls core `Backup(..., retention: 10)`, including SQLite online backup, integrity/foreign-key checks, and retention.
- Logs identify the failed operation, argument name, outbox ID, or exception type. They do not include OAuth tokens, donation text, converted amount values, or full sensitive payloads.

## Runtime acceptance checks

For the confirmed named-method AppDomain isolation failure, do not add root/`dlls` copies and do not rely on wrapper `Assembly.LoadFrom`. Import the new `tipbot.sb` on a disposable profile or, for the existing configured profile, use the closed-host `tools/patch_live_commands_and_chat.py` when the old multi-alias command also remains (otherwise `patch_live_central_reflection.py`). Verify central references contain no TipBot/SQLite DLL and that central initialization loads native SQLite, managed SQLite, then TipBot from isolated `C:\Streamer.bot\TipBot\bin`; then restart and rerun the failing action.

Use a disposable/backed-up profile first:

1. Send an offline message and then a live message from a new Twitch user; inspect balances and confirm one initial type, local-date daily behavior, and the cap of 3.
2. Exercise all three tip aliases and `!скокатипов`; confirm free types are spent first and the two balance amounts are separate.
3. Confirm `!test` does not invoke the `!t` alias and one chat message does not double-execute a command.
4. Test a known-user text donation containing a whitespace-delimited keyword, unknown donor, missing keyword, amount below 50 RUB, audio donation, and duplicate `daId`. Under de-DE and ru-RU verify invariant 49.99/99.99/149.99 produce 0/3/6 types, while comma/grouped forms are rejected. Confirm the DonationAlerts account's main currency is RUB and inspect actual `daAmountConverted` values in host argument inspection (not tokens).
5. Verify a successful tip displays in local source `Типы` with the local sound. Test four active slots, pending FIFO, 9-second hold, exit, lower-slot movement and avatar/color fallback. Confirm no new tip appears in DonationAlerts Last alerts and the outbox row remains claimed until browser completion.
6. Restart the host with claimed/pending outbox items and verify lease recovery without metadata changes; simulate a crash after one claim and confirm all unsubmitted items still have zero attempts. Verify both timers and creation/integrity of six-hour backups.
7. Confirm native DonationAlerts donation display remains on `Донат`. Tip/donation sources are independent, so cross-source strict FIFO is not guaranteed. A crash between local display and `/complete` can repeat a tip: exactly-once display is not claimed.
8. Exercise `!датьтипы` as broadcaster, moderator, and viewer, including available bool/string flags, string roles, and broadcaster ID matching. Verify exact known target/case normalization and optional `@`; test both `rawInput` forms and exact full-message parsing, reject `!датьтипыfake`, unknown/lurker without creation, zero/negative/fractional/excess amounts, missing/extra arguments, and absent/invalid authorization evidence. Repeat a `msgId`, restart, and confirm paid-only credit, unchanged free balance, ledger `admin-grant`, correct confirmation/new paid balance, and no tip consumption or alert/outbox. Confirm the three exact tip aliases still work unchanged. Separately reauthenticate the Bot Account with current `user:write:chat` and require a visible live bot reply before considering chat fixed.
9. On a clean profile, verify old first-run history earns nothing while a donation arriving during baseline/subscribe initialization earns exactly once. On reconnect, verify recovery pages beyond the former two-page window. Test a live text event without converted amount followed by valid history: no zero credit, no premature mark-seen, and one eventual credit. Confirm Any plus exact/range event ordering and that a capped/failed pass persists and prominently logs the unresolved recovery gap.

## DonationAlerts patch behavior retained

`install.patched.sb` still provides:

- `daId` and `daCreatedAt` on all existing donation triggers, while retaining stock fields.
- OAuth scope `oauth-custom_alert-store` in addition to stock scopes. The loopback listener allows one in-flight authorization and up to 120 seconds per attempt; its per-listener one-shot timer is disposed safely and stale callbacks cannot close newer listeners.
- Authenticated custom-alert POSTs with stable `external_id`, header/message, default pending **`is_shown=0`**, optional sound/image URLs and validated diagnostic-only `is_shown` remain available in the patched integration. Production TipBot no longer calls this method; DonationAlerts donation events are unchanged. Serialized refresh and one retry after access-token 401 are retained, and raw responses/tokens are never logged.
- A shared 1.1-second DonationAlerts API gate and single-start watchers. On initial connection/reconnect, history recovery runs **before subscribe**, then again **after subscribe and before buffered live reads**. First-run history is baseline-only with a persisted donation-ID cutoff; if that first baseline fails, subscribe aborts until reconnect so a buffered live event cannot be absorbed as history. A donation created during initialization is reconciled and dispatched exactly once, while old history receives no credit.
- Oldest-first replay of later unseen IDs and a persisted 512-ID short-window ring. A text donation with missing/invalid `amount_in_user_currency`, whether live or backfilled, is neither dispatched nor marked seen; a later history pass can recover it and zero is never substituted. Other donation/goal/media handlers retain their prior trigger semantics, and failures after mark-seen are not automatically retryable; inspect logs.
- `DA: Any donation` fires for every valid donation before any additional exact/range trigger. TipBot's permanent SQLite `daId` constraint deduplicates accidental duplicate mutation bindings.

The permanent deduplication boundary is TipBot's SQLite unique donation event, not the integration's 512-ID ring. History paging continues to history end with the existing API rate limit. A defensive **100-page** cap, failed request, or inconsistent pagination persists `da.donation.reconciliation.gap.v1=1` and emits a prominent **ATTENTION / INCOMPLETE** log requiring operator attention; such a pass is never logged as normal complete recovery. The first-run cutoff still prevents old history credit even if the cap is reached.

The retained Custom Alert API is compatibility/diagnostic surface only. Local tip display depends on the loopback listener and OBS Browser Source, not a DonationAlerts variation. Reauthorization can still fail with `invalid_scope` if the registered application does not permit `oauth-custom_alert-store`; that does not replace checking the retained donation integration.

See `VALIDATION.md` for exact offline validation and all remaining host-only boundaries.
