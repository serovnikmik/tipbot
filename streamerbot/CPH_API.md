# Streamer.bot CPH contract for thin adapters

The named Execute C# Code block is **`DonationAlert Method Collection`** inside action **`-- DonationAlerts Code`**. Cross-action C# calls use:

```csharp
bool result = CPH.ExecuteMethod("DonationAlert Method Collection", "MethodName");
```

Shared methods must remain public, parameterless, and return `bool`. Arguments are set in the calling action before `ExecuteMethod`. The same methods can be selected with **Execute C# Method**; enable **Save Result to Variable** if a `false` result must not stop the rest of the action.

## New custom-alert method

### `SendCustomAlert() -> bool`

Read these arguments from the current action:

| Argument | Required | Type/contract |
| --- | --- | --- |
| `daAlertExternalId` | yes | Stable application-generated ID, 1–32 characters after trimming. Reuse exactly the same ID for an outbox retry of the same logical alert. |
| `daAlertHeader` | yes (may be empty) | String, maximum 255 characters. |
| `daAlertMessage` | yes (may be empty) | String, maximum 300 characters. |
| `daAlertSoundUrl` | no | String URL, maximum 255 characters. Empty or omitted means do not send `sound_url`, allowing variation defaults to apply. |
| `daAlertImageUrl` | no | String URL, maximum 255 characters. Empty or omitted means do not send `image_url`. |
| `daAlertIsShown` | no | Empty or omitted defaults to **`0`** for normal callers. Explicit values are validated strictly as `0` or `1`; controlled diagnostics may use either. |

The method always sends form fields `external_id`, `header`, `message`, and `is_shown`; `sound_url` and `image_url` are included only when nonempty. The default follows the DonationAlerts documented pending custom-alert example (`is_shown=0`, `shown_at=null`), leaving the widget to advance/show it. It reads the existing persisted OAuth tokens internally. An access-token 401 causes one serialized refresh and exactly one POST retry. Other failures are not automatically retried. Stable IDs and accepted-response handling are unchanged; live rendering still must be tested.

After HTTP acceptance, the integration logs only selected, control-character-sanitized and length-bounded `data.id`, `data.is_shown`, `data.shown_at`, and `data.created_at` values. It never logs the raw response, tokens, headers, or exception messages. Missing/malformed response data produces only a sanitized availability/exception-type log.

Example for a later C# adapter:

```csharp
CPH.SetArgument("daAlertExternalId", stableId);
CPH.SetArgument("daAlertHeader", header);
CPH.SetArgument("daAlertMessage", message);
CPH.SetArgument("daAlertSoundUrl", soundUrl ?? "");
bool accepted = CPH.ExecuteMethod(
    "DonationAlert Method Collection", "SendCustomAlert");
```

`true` means DonationAlerts returned a successful HTTP response; it does not prove that OBS displayed the alert. `false` means validation, authentication, transport, or API failure. A timeout can leave delivery ambiguous, so the adapter should keep a persistent outbox and stable ID rather than generate a new ID on retry.

## Existing callable methods retained

| Method | Arguments / behavior relevant to adapters |
| --- | --- |
| `CreateAuthLink()` | No action args. Starts the user-initiated browser/loopback OAuth flow. Run `!da_connect` once and allow up to 120 seconds; only one listener flow can be active. The patched scope includes `oauth-custom_alert-store`; existing authorizations must be renewed through `!da_connect`. |
| `ObtainAccessToken()` | No action args. Consumes internal global `daCode`; not a general adapter entry point. |
| `RefreshAccessToken()` | No action args. Uses internal persisted tokens and the existing `refresh_token_recursion_protection` argument guard. Custom Alert and history code use the same serialized refresh core. |
| `GetProfileInfo()` | No action args. Uses internal OAuth state. |
| `DonationCheckerLoop()` | Optional `daRanges` string such as `100-500,400,500-1000`. Starts one background watcher or returns `true` if one is already active. Scheduling success is not connection success. |
| `MediaCheckerLoop()` | Requires `daMediaToken`; starts at most one media watcher. |
| `StopDonationCheckerLoop()` | No args; requests donation watcher cancellation. |
| `StopMediaCheckerLoop()` | No args; requests media watcher cancellation. |

`Init()` and `Dispose()` are Streamer.bot lifecycle methods, not adapter entry points. **Precompile on Application start** is enabled for `DonationAlert Method Collection` in the patched import so `Init()` registers triggers and restores reconciliation state.

## Donation trigger arguments

All existing DonationAlerts donation custom triggers (`DA: Any donation` and exact/range triggers) receive their own argument dictionary. The patch adds the first two rows and preserves the stock rows:

| Argument | Type | Meaning |
| --- | --- | --- |
| `daId` | string | Invariant-culture decimal form of DonationAlerts donation `id`. Use this as the adapter/database deduplication key. |
| `daCreatedAt` | string | Raw DonationAlerts `created_at` value, or empty if upstream omitted it. No timezone conversion is applied. |
| `daName` | string | Stock alert name. |
| `daUsername` | string | Donor username; stock fallback is `Anonymous`. |
| `daType` | string | `text` or `audio`. |
| `daMessage` | string | Present for text donations. |
| `daAudioUrl` | string | Present for audio donations. |
| `daAudio` | string | Downloaded temporary WAV path for audio donations. |
| `daAmount` | string | Original numeric amount formatted with invariant double round-trip (`"R"`). |
| `daCurrency` | string | Original currency. |
| `daAmountConverted` | string | Numeric conversion of `amount_in_user_currency`, formatted with invariant double round-trip (`"R"`); no local currency conversion is performed. |

## Automatic history reconciliation

There is no separate CPH method to call. On initial connection and every reconnect, the watcher synchronously recovers history **before channel subscribe**, subscribes, then reconciles a second time before reading buffered socket publications:

- The first successful run records a persistent baseline and donation-ID cutoff, emitting **no historical donation triggers**. If this initial baseline fails, subscribe aborts until reconnect so buffered live events cannot be absorbed as history. The second pass dispatches only unseen post-cutoff IDs, so initialization donations dispatch exactly once while old history receives no credit.
- Later runs replay unseen IDs oldest-first. Buffered live duplicates are suppressed by `daId`. `DA: Any donation` always fires; exact/range triggers are additional, and SQLite remains the mutation dedupe boundary.
- Paging continues to history end with the shared 1.1-second API gate. A defensive cap of **100 pages**, request failure, or inconsistent pagination persists `da.donation.reconciliation.gap.v1=1` and logs prominent **ATTENTION / INCOMPLETE** text; no normal completion is reported. A later fully successful history-end pass clears the gap.
- The integration retains the latest **512 IDs** in persisted global `da.donation.reconciliation.seen.v1`; baseline state is `da.donation.reconciliation.baseline.v1`, with cutoff/gap keys alongside it. This is race/short-window deduplication, not a permanent database. The thin adapter must still enforce a permanent unique constraint on `daId`.
- A live or backfilled **text** item without a valid `amount_in_user_currency` is deliberately **not dispatched or marked seen**. It remains recoverable on a later history pass and never becomes zero credit. Other donation/goal/media handlers retain their existing behavior; after mark-seen, trigger/adapter failures are not automatically retryable and require log inspection.
- A single reconciliation guard plus the existing watcher lifecycle lock prevents duplicate concurrent recovery/watchers.

## References

- https://docs.streamer.bot/api/csharp/guide/custom-methods
- https://docs.streamer.bot/api/csharp/methods/core/csharp/execute-method
- https://docs.streamer.bot/api/sub-actions/core/csharp/execute-csharp-method
- https://www.donationalerts.com/apidoc

## TipBot method collection

The separate `tipbot.sb` import adds action **`TipBot Code`** with named Execute C# Code block **`TipBot Method Collection`**. Its methods follow the same public, parameterless, `bool` cross-action contract:

```csharp
bool result = CPH.ExecuteMethod("TipBot Method Collection", "TipCommand");
```

| Method | Current-action arguments consumed | Behavior |
| --- | --- | --- |
| `ProcessChatMessage()` | `msgId`, `userId`, `userName`, `user` | Calls core `ProcessChatMessage` once for the generic Twitch Chat Message binding. Never executes a command. |
| `TipCommand()` | Same Twitch chat fields | Ensures user/daily first, calls `ConsumeTip`, responds on failure, and immediately attempts persisted outbox dispatch after a nonduplicate success. |
| `BalanceCommand()` | Same Twitch chat fields | Ensures user/daily first, calls `GetBalances`, and responds `@ник: x/3, дополнительных: y`. Admin confirmation is `@ник: начислено N дополнительных типов. теперь x/3 + y типов`. |
| `AdminGrantCommand()` | Twitch identity plus any available `isBroadcaster`, `isModerator`, `role`, `broadcastUserId`, `rawInput` and/or full `message` | Enforces a fail-closed broadcaster/moderator code gate across documented bool/string/int forms, accepts exact full-message or either rawInput command form, parses exactly target + positive integer, and calls reflection-only core `AdminGrant`. Ignores `input0`. Never ensures a user, consumes a tip, or dispatches outbox. |
| `BlockTipsCommand()` / `UnblockTipsCommand()` | Twitch identity, admin evidence, `rawInput` and/or full `message` | Fail-closed Broadcaster/Moderator gate, exactly one known local target with optional `@`, msgId-deduplicated desired `tip_blocked` state. Local TipBot block only; no Twitch moderation, balance change or outbox. |
| `ProcessDonation()` | All donation fields below | Rejects audio/malformed input safely, parses converted RUB, then calls core `ProcessDonation`. |
| `RetryOutbox()` | None | Sequentially claims and dispatches pending/expired-claim items; suitable for the 30-second host timer. |
| `Startup()` | None | Lazily loads native SQLite/configuration/database and performs startup outbox recovery. |
| `OnlineBackup()` | None | Calls core `Backup` with the fixed backup directory and retention 10. |

Each wrapper calls `CPH.ExecuteMethod` once and then returns `true`, so a handled C# `false` does not suppress the following native response. `Execute()` on the method collection itself deliberately returns `false`; it is not an event action.

### Official Twitch chat argument mapping

The official Chat Message trigger includes `TwitchChat`, `TwitchBroadcaster`, and `TwitchUser` common variables. The official Command Triggered trigger also supplies `msgId` and `TwitchUser`, so both generic chat and native command actions receive the same identity fields. The adapter uses these documented names:

| Adapter use | Official argument | Meaning |
| --- | --- | --- |
| Stable event ID | `msgId` | Twitch's message identifier |
| Twitch user ID | `userId` | Unique user identifier |
| Login | `userName` | Login name |
| Display name | `user` | Display name |
| Optional chat color | `color` | Official chat color; only strict `#RRGGBB` is accepted, otherwise persisted palette fallback is used |

There is no documented `isLive` Chat Message variable in that contract. The adapter therefore calls documented **`CPH.ObsIsStreaming(0)`** and passes the Boolean as `IsLive`. Connection 0 must be the intended OBS connection. Failure to read OBS is treated as offline and logged without chat spam.

Central `SendChat` first calls `CPH.TwitchGetBot()` and `CPH.TwitchGetBroadcaster()` and logs Info `TipBot response diagnostic: bot-ready=true/false` and `broadcaster-ready=true/false` (with `login` only when the corresponding identity is nonnull; exceptions add only their type), then executes `CPH.SetArgument("tipBotResponse", message)`. It performs no network send. Exactly five actions—**TipBot Tip Command**, **TipBot Balance Command**, **TipBot Admin Grant**, **TipBot Block Tips**, and **TipBot Unblock Tips**—then run a native Twitch Send Message subaction (`type=10`, index 2) with `text="%tipBotResponse%"`, `useBot=true`, `fallback=false`, `pin=false`, and `pinToStreamEnd=false`. A preceding native If/Else (`type=120`, `input="%tipBotResponse%"`, operation 9 **Is Null or Empty**) executes Break (`type=124`) in its True group. Each response method initializes the argument to an explicit empty string; successful tips and duplicate admin grants therefore skip Send Message rather than calling Twitch with empty text or an unresolved variable. Other TipBot actions have no native response. Reauthenticate the Bot Account with **`user:write:chat`** and live-test a visible reply; offline checks inspect native fields and simulate the guard only. Documented guard behavior: https://docs.streamer.bot/api/sub-actions/core/logic/if-else and https://docs.streamer.bot/examples/quotes-commands .

Before startup outbox recovery, and again before every response argument handoff, the central adapter calls documented **`CPH.TwitchGetBot()`** (https://docs.streamer.bot/api/csharp/methods/twitch/user/twitch-get-bot) and logs only `bot-ready` plus, when available, `bot.UserLogin`. Every response handoff additionally calls documented **`CPH.TwitchGetBroadcaster()`** (https://docs.streamer.bot/api/csharp/methods/twitch/user/twitch-get-broadcaster) and logs only `broadcaster-ready` plus, when available, `broadcaster.UserLogin`. Response diagnostics use Info and the exact prefix `TipBot response diagnostic:` so each native response can be correlated with its immediate guard state. `bot-ready=false` means the configured bot identity was unavailable and bot-only native sends exit before Helix. `broadcaster-ready=false` means the native send method also returns before Helix even for bot sends. A true flag confirms only that the corresponding identity/login was readable: it does **not** prove token validity, `user:write:chat`, Helix/chat delivery, or native send success. These flags are also independent of **EventSub** connectivity, subscriptions, and event delivery, which may work while either flag is false and may fail while either is true. Exceptions are logged by type only; the diagnostics send no messages and expose no tokens or other users.

### OBS layout through the existing connection

For the optional TipButton marker, the adapter uses documented **`CPH.ObsSendRaw(requestType, data, 0)`** and `CPH.ObsIsConnected(0)`; no second OBS connection or password is required. It polls `GetVideoSettings`, `GetCurrentProgramScene`, `GetSceneItemList`, and `GetSceneItemTransform`, accepting exactly one direct browser input named **`TipButton`**. Only alignment 5 (Top Left), rotation 0, zero crop, `OBS_BOUNDS_NONE`, positive scales and geometry fully inside the base canvas are valid. The rectangle is `positionX/baseWidth`, `positionY/baseHeight`, rendered `width/baseWidth`, and `height/baseHeight`. OBS updates run with a bounded wait and at most one raw update in flight so a stalled request cannot block tip responses or disposal. Invalid/missing/disconnected snapshots preserve the last valid layout and do not affect tipping.

### Runtime daily economy

`app_state` stores `daily_cap`, `initial_free`, `initial_paid`, and `daily_grant`. Existing users receive a grant only on their first message of a new local day while OBS is streaming. `daily_grant` defaults to1, may be0, and the actual grant is `min(dailyGrant, dailyCap-free)`; the clamped amount is written to `daily_grants` and ledger only when positive. New-user initial values and the one-per-user/local-day marker are unchanged. `/admin/api/settings` accepts optional `dailyGrant`; missing values preserve the current setting. The daily economy itself needs no fields beyond schema7. Schema8 separately adds the composite ledger index used to sort admin Users by their latest successful tip.

### Admin grant command arguments, matching, and permissions

The native command **`TipBot !датьтипы`** is enabled, Twitch-only, Basic/**Start** (`location=0`), with one alias `!датьтипы`. Official command documentation defines Start as matching messages beginning with an alias and states that Command Triggered `rawInput` has the command phrase removed for Starts With commands. The adapter accepts that Start-adjusted `rawInput` form (`target amount`) and also a full-command `rawInput` form (`!датьтипы target amount`), because the available host payload can differ by invocation path. `input0` is ignored entirely. If full chat `message` is present, it takes precedence and must contain exactly the exact `!датьтипы` token plus two arguments. Thus `!датьтипыfake` and other malformed command phrases are rejected in either source, and a valid `rawInput` cannot bypass an invalid present full message. Extra/missing arguments, decimal/grouped/signed amounts, zero, negatives, and values above **1,000,000** fail without calling core. One optional leading `@` is removed from the target.

Native command permissions remain Grant Type **Allow**, Permitted Groups exactly **`Broadcaster`** and **`Moderator`**, and no Permitted Users. Official docs note that broadcaster is always exempt from native permissions, and the official v0.2.3 changelog explicitly documents the reserved `moderator` group (https://docs.streamer.bot/changelogs/v0.2.3). The independent C# gate remains mandatory and fails closed, but does not require one argument representation. Broadcaster evidence is `isBroadcaster` bool/string `true`, normalized `role` int/string **4**, or an exact nonempty `userId` == `broadcastUserId` comparison when both IDs are available. Moderator evidence is `isModerator` bool/string `true` or normalized `role` int/string **3**. These are trusted host arguments, not user-supplied command text. An ordinary viewer, malformed values, or an event with no valid authorization evidence is denied. Denial diagnostics contain only argument presence/type and normalized numeric role, never IDs, names, message text, tokens, or raw sensitive payloads.

Core `SetUserTipBlocked(UserTipBlockRequest)` consumes msgId/requestId and a desired state with exactly one numeric-ID or normalized-name selector. Existing users only; unknown/ambiguous targets create nothing. Blocked new `ConsumeTip` attempts return `Blocked` after global pause and before color/balance/ledger/outbox changes. Daily/donation/grant/paid operations and existing outbox rows remain unchanged.

Core `AdminGrant(AdminGrantRequest)` consumes `msgId`, exact normalized target and amount. In one `BEGIN IMMEDIATE` transaction it checks the `admin-grant` processed event, finds exactly one existing normalized login/display match, checks paid-balance overflow, updates only paid balance, and inserts ledger reason **`admin-grant`**. Unknown/ambiguous targets do not create users; duplicates return the original result. There is no outbox/alert path. Nonduplicate success sets target display name, amount, and new paid balance in `%tipBotResponse%` for the native bot/no-fallback subaction; unknown and invalid-input responses use the same native path. Actual bot delivery still requires the reauthentication/scope/live test above.

Official schema references: https://docs.streamer.bot/guide/core/commands and https://docs.streamer.bot/api/triggers/core/commands/command-triggered . Twitch role and moderator variables: https://github.com/Streamerbot/docs/blob/main/streamerbot/3.api/.variables/twitch/TwitchChat.md and https://github.com/Streamerbot/docs/blob/main/streamerbot/3.api/.variables/twitch/TwitchUser.md .

### Donation validation boundary

`ProcessDonation()` reads `daId`, `daCreatedAt`, `daUsername`, `daType`, `daMessage`, `daAmount`, `daCurrency`, and `daAmountConverted`. `daCreatedAt` and `daMessage` may be empty but their argument keys must exist; the other common fields must be nonempty. Audio is ignored before requiring text-only `daMessage`. Only `daType=text` reaches the decimal/core path.

Converted amount parsing uses only `CultureInfo.InvariantCulture` with leading sign, decimal point, and exponent styles; `NumberStyles.Number`/group separators and CurrentCulture fallback are forbidden. The raw value is not logged. Negative/unparseable values are rejected. Under de-DE/ru-RU, 49.99/99.99/149.99 retain their values; comma/grouped forms are rejected. The adapter passes `DonationAlertsId`, `DonorName`, `AmountRub`, and `Message` to the actual core `DonationRequest`; the remaining fields are validation/audit-boundary inputs because the core DTO has no corresponding properties.

### TipBot local-overlay outbox call

After a core operation returns, no SQLite transaction remains open. Dispatch claims exactly one item immediately before enqueue and calls reflection-only `LocalOverlayService.Enqueue(item, streamerName)`. It does not set DonationAlerts alert arguments and does not call `SendCustomAlert` or `AckOutbox`. The claimed row and original token remain persisted while displayed.

`LocalOverlayService` listens only on `127.0.0.1` (default port **18765**, next free port logged if occupied) and serves `/overlay`, `/queue.json`, POST `/complete?id=...`, plus whitelisted `/assets/...`. Only `/complete`, called by the browser after its exit animation, invokes `AckOutbox` with the privately retained original claim token. Enqueue exceptions use persistent capped retry/dead-letter. Browser reload, listener reload or process crash does not ack; existing claim lease recovery re-enqueues with stable outbox ID/color/palette metadata.

Avatar URLs are resolved with `CPH.TwitchGetExtendedUserInfoById(userId)` and, on empty/failure, `CPH.TwitchGetExtendedUserInfoByLogin(login)`. Only HTTPS image responses up to 5 MiB are cached locally by numeric Twitch ID. Failure uses the bundled profile icon. Neither profile URLs nor tokens are logged.

All TipBot actions use the blocking **TipBot State** queue. The overlay uses HttpListener async callbacks and creates no dedicated worker thread, process, or library timer. `Dispose`/AppDomain unload closes the listener.

### Fixed host references

`TipBot Method Collection` has only .NET Framework 4.8 `mscorlib`, `System`, and `System.Core` managed references. It has **no compile-time TipBot or System.Data.SQLite reference/type** and does not use `dynamic`/`Microsoft.CSharp`. Inside the named method's own host AppDomain it loads native `e_sqlite3.dll` by absolute path, then explicitly calls `Assembly.LoadFrom` for `System.Data.SQLite.dll`, then `TipBot.dll`. All engine, configuration, DTO, result, enum, and outbox access uses reflection; cached engine state is only `object`/`Type`. Target-invocation exceptions are unwrapped before sanitized type-only failure logging.

The eight wrappers contain only `CPH.ExecuteMethod` dispatch followed by `return true` and `mscorlib`; they do not load assemblies. Native/managed DLLs are not managed references. Database, configuration, and backup paths are respectively `C:\Streamer.bot\TipBot\data\tipbot.db`, `config\settings.json`, and `backups` under the same root.

### Additional official references

- Chat Message trigger: https://docs.streamer.bot/api/triggers/twitch/chat/message
- Command Triggered (`msgId` plus Twitch user variables): https://docs.streamer.bot/api/triggers/core/commands/command-triggered
- Twitch chat/user variable definitions: https://github.com/Streamerbot/docs/blob/main/streamerbot/3.api/.variables/twitch/TwitchChat.md and https://github.com/Streamerbot/docs/blob/main/streamerbot/3.api/.variables/twitch/TwitchUser.md
- OBS streaming status: https://docs.streamer.bot/api/csharp/methods/obs-studio/streaming/obs-is-streaming
- Native Twitch Send Message subaction: https://docs.streamer.bot/api/sub-actions/twitch/chat/send-message
- Native If/Else empty guard: https://docs.streamer.bot/api/sub-actions/core/logic/if-else
- Native Break: https://docs.streamer.bot/api/sub-actions/core/logic/break
- Custom Code Event: https://docs.streamer.bot/api/triggers/custom/code-event
- Host timers: https://docs.streamer.bot/guide/core/timers
