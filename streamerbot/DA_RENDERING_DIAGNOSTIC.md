# Controlled DonationAlerts rendering diagnostic

Prepared and validated **offline only**. No live import, host-profile write, DonationAlerts request, OAuth flow, or OBS test was run. `AGENTS.md` was not changed.

## Artifacts

- `third_party/streamer.bot-donationAlerts/integration.cs` — production `SendCustomAlert` update.
- `streamerbot/install.patched.sb` — rebuilt deterministic integration import, SHA256 **`9e18dd50fd632eef7ba11b019fe2c405b47f29356690ddde2b3745bc74b6611d`**.
- `streamerbot/DaRenderingDiagnosticAction.cs` — standalone diagnostic C#.
- `streamerbot/diagnostics_da.sb` — separate deterministic diagnostic import, SHA256 **`8956caa9882c686851e47b5f03405257e0f26ba2ccd4f64629c8f83674c24471`**.
- `tools/apply_da_diagnostics.py`, `tools/remove_da_diagnostics.py`, `tools/da_diagnostics_profile.py` — closed-host configured-profile apply/remove.
- `tools/build_diagnostics_da_sb.py`, `tools/test_da_diagnostics_profile.py`, `tools/DaRenderingDiagnosticRegression.cs` — deterministic builder and offline validators.

Normal TipBot retains pending **`is_shown=0`**, no `image_url`, stable external IDs, and existing outbox/Ack/Retry behavior. Production now supplies the visible ASCII subtitle `tip` as a meaningful nonempty message and explicitly empty image/sound arguments. `daAlertImageUrl` adds `image_url` only when nonempty. `daAlertIsShown` defaults to `0` and accepts only explicit `0` or `1`.

Successful API responses now produce sanitized logs for only `data.id`, `data.is_shown`, `data.shown_at`, and `data.created_at`. Raw responses, tokens, headers, and exception messages are not logged. HTTP acceptance still does not prove rendering.

## Controlled live result applied to production

The successful controlled diagnostic rendered the `is_shown=0` alert with a nonempty message and omitted image; `is_shown=1` did not render. An earlier external test image caused DA500. Production TipBot therefore keeps the exact `<nick> типнул RAKIYANA` header, uses the visible ASCII subtitle `tip` as a meaningful nonempty message, leaves image/sound empty, and omits `daAlertIsShown` so the sender default remains `is_shown=0`.

## Diagnostic import contract

`TipBot DA Rendering Diagnostic` uses the **default/nonblocking action queue** (`queue=null`) and contains one C# subAction. Its only imported trigger is the enabled Broadcaster-only Twitch Basic/Exact command **`!tipbotdadiag`**. There is no startup trigger, autorun action, timer, socket, custom queue, native chat response, or TipBot/SQLite dependency.

| Object | Deterministic ID |
| --- | --- |
| Action | `08525a68-0310-5110-8d39-3078b9019831` |
| C# subAction | `7b3b769b-3b6e-5a17-8f40-1ec694bc1c4c` |
| Command trigger | `59236c97-313e-578b-9b89-f1e4999e4ca4` |
| Command | `ba6b0d53-730d-573a-b63d-de7cdb7d3343` |

One execution does exactly this:

1. Generate a fresh 32-character `da0...` external ID and call `DonationAlert Method Collection.SendCustomAlert` with header **`DA STATIC TEST ZERO`**, a static nonempty message, `is_shown=0`, empty image (therefore omitted `image_url`), and empty sound URL.
2. Log the Boolean result and wait **12 seconds**.
3. Generate a fresh 32-character `da1...` external ID and make the second call with header **`DA STATIC TEST ONE`**, a static nonempty message, `is_shown=1`, the same omitted image, and empty sound URL.
4. Log the second Boolean result. There are **no diagnostic retries**; a first-call exception is logged by type only and does not suppress the wait or second call.

## Apply, run once, remove on the configured profile

1. Back up the profile. **Close Streamer.bot yourself**, then from the project root run:

   ```bash
   python tools/apply_da_diagnostics.py
   ```

   Apply verifies both deterministic imports/checksums and exact target IDs, updates only the live DonationAlerts central `byteCode`, and adds the exact DA diagnostic action/command/trigger. It preserves central `precompile`/references and every unrelated action, command, subAction, trigger, timer, queue, TipBot native response, root setting, and the separate direct Helix diagnostic if present.

2. Start Streamer.bot yourself, compile the updated DonationAlerts method collection and diagnostic C# if requested, select **`TipBot DA Rendering Diagnostic`**, and use **Test Trigger once**. Do not also issue `!tipbotdadiag` unless another intentional two-alert execution is wanted.
3. Inspect the two `TIPBOT DA RENDER DIAG` Boolean logs plus DonationAlerts sanitized response-data logs, OBS, and Last alerts. Record which of `is_shown=0` and `is_shown=1` actually rendered; do not infer display from `true` alone.
4. Close Streamer.bot yourself and remove only the diagnostic:

   ```bash
   python tools/remove_da_diagnostics.py
   ```

   Removal deliberately **retains the updated production DonationAlerts central code** and all unrelated objects; it removes only the exact unmodified DA diagnostic action/command/trigger.

Both scripts require a closed host twice, never start/stop the host, create timestamped byte-exact backups of **both `actions.json` and `commands.json`**, write atomically as UTF-8 BOM only when needed, post-verify complete documents, and roll back byte-exactly on failure. Conflicting IDs/names/aliases, modified diagnostic objects, and wrong central IDs refuse before writing.

For a clean disposable profile instead of the configured-profile scripts, import `install.patched.sb` first and `diagnostics_da.sb` second, compile both C# blocks, then use Test Trigger once.

## Reproduce offline checks

```bash
export DOTNET_CLI_HOME="$PWD/.dotnet-home"
export NUGET_PACKAGES="$PWD/.nuget/packages"
export DOTNET_CLI_TELEMETRY_OPTOUT=1

python tools/build_patched_sb.py
python tools/build_tipbot_sb.py
python tools/build_diagnostics_da_sb.py
python tools/prepare_diagnostics_validation.py
dotnet build tools/DiagnosticsSyntaxValidation.csproj -c Release --nologo -p:Platform=x64
dotnet build tools/DaRenderingDiagnosticRegression.csproj -c Release --nologo -p:Platform=x64
tools/bin/DaDiagnosticsRegression/x64/Release/net48/DaRenderingDiagnosticRegression.exe
python tools/test_da_diagnostics_profile.py
python tools/run_oauth_listener_regression.py
```

The C# compiles as **C# 7.3/net48** against stubs. The fake host verifies exactly two calls, unique IDs/static payloads, one recorded 12000 ms wait (without actually sleeping), Boolean logs, exception/no-retry behavior, and no network/token access. Disposable profile fixtures cover direct-Helix-present and absent cases, native responses/timers/queues/root preservation, idempotency, exact backups, refusal paths, and injected-failure rollback.
