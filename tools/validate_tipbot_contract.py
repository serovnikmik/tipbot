#!/usr/bin/env python3
"""Static adapter/host-contract checks complementing Roslyn and .sb validation."""
from pathlib import Path
import ast
import base64
import hashlib
import re
import xml.etree.ElementTree as ET

from adapter_isolation import validate_central_isolation, validate_minimal_wrapper
from build_patched_sb import decode_sb, normalized
from native_chat_schema import RESPONSE_ACTIONS, native_chat_response, native_response_guard

ROOT = Path(__file__).resolve().parent.parent
SOURCE = (ROOT / "streamerbot" / "TipBotAdapter.cs").read_text(encoding="utf-8-sig")
CORE = (ROOT / "src" / "TipBot" / "DonationOperations.cs").read_text(encoding="utf-8-sig")
ADMIN_CORE = (ROOT / "src" / "TipBot" / "AdminGrantOperations.cs").read_text(encoding="utf-8-sig")
OVERLAY_CORE = (ROOT / "src" / "TipBot" / "LocalOverlayService.cs").read_text(encoding="utf-8-sig")
EXTENSION_CORE = (ROOT / "src" / "TipBot" / "ExtensionBridge.cs").read_text(encoding="utf-8-sig")
OVERLAY_HTML = (ROOT / "overlay" / "index.html").read_text(encoding="utf-8-sig")
INTEGRATION = (ROOT / "third_party" / "streamer.bot-donationAlerts" / "integration.cs").read_text(encoding="utf-8-sig")


def require(needle: str, label: str) -> None:
    if needle not in SOURCE:
        raise SystemExit("Missing adapter contract: " + label)


for method in (
    "ProcessChatMessage", "TipCommand", "BalanceCommand", "AdminGrantCommand", "ProcessDonation",
    "RetryOutbox", "Startup", "OnlineBackup",
):
    require("public bool " + method + "()", "public parameterless bool " + method)

require("public object HandleExtensionTip(object command)", "reflection-only extension tip handler")
require('"extension:" + channelId + ":" + requestId', "extension channel/request idempotency key")
require('Path.Combine(RuntimeRoot, "config", "extension.local.json")', "excluded local extension credential path")
require("info.UserLogin", "trusted extension Twitch login")
require("info.UserName", "trusted extension Twitch display name")
require("info.UserId", "trusted extension Twitch ID consistency check")

for arg in ("msgId", "userId", "userName", "user"):
    require('TryRequiredArg("' + arg + '"', "official Twitch chat argument " + arg)
for arg in ("rawInput", "message"):
    require('"' + arg + '"', "official admin command argument " + arg)
for arg in (
    "daId", "daCreatedAt", "daUsername", "daType", "daMessage",
    "daAmount", "daCurrency", "daAmountConverted",
):
    require('"' + arg + '"', "DonationAlerts argument " + arg)
require('TryGetRawArg("color", out raw)', "official Twitch chat color argument")
require('CPH.TwitchGetExtendedUserInfoById(userId)', "official avatar lookup by Twitch user ID")
require('CPH.TwitchGetExtendedUserInfoByLogin(login)', "avatar lookup login fallback")

for needle, label in [
    ("CPH.ObsIsStreaming(0)", "documented OBS live detection"),
    ("CPH.TwitchGetBot()", "documented startup bot identity diagnostic"),
    ("TipBot Twitch diagnostic: bot-ready=false; bot-only sends exit before Helix", "sanitized unavailable bot diagnostic"),
    ("TipBot Twitch diagnostic: bot-ready=true; login=\" + bot.UserLogin", "sanitized available bot diagnostic"),
    ("TipBot Twitch diagnostic failed (\" + ex.GetType().Name", "type-only bot diagnostic exception logging"),
    ('CPH.SetArgument("tipBotResponse", message)', "native Twitch response argument handoff"),
    ('Invoke(overlay, "Start", new object[0])', "idempotent local overlay startup"),
    ('Invoke(overlay, "Enqueue", new object[] { item, _streamerName })', "local overlay outbox enqueue"),
    ('AppDomain.CurrentDomain.DomainUnload', "safe AppDomain overlay disposal"),
    ('InvokeStatic(GetEngineType(), "TryParseConvertedAmount"', "reflection strict invariant converted-amount parser"),
    ('InvokeEngine(engine, "EnsureUserAndDailyGrant"', "ensure-before-command operation"),
    ('InvokeEngine(engine, "ConsumeTip"', "core tip operation"),
    ('InvokeEngine(engine, "GetBalances"', "core balance operation"),
    ('InvokeEngine(GetEngine(), "AdminGrant", request)', "reflection-only core admin grant operation"),
    ("HasAdminPermission(userId)", "fail-closed multi-representation admin authorization"),
    ('IsTrueArg("isBroadcaster")', "documented broadcaster Boolean/string gate"),
    ('IsTrueArg("isModerator")', "documented moderator Boolean/string gate"),
    ("IsMatchingBroadcaster(userId)", "broadcaster user ID authorization"),
    ('TryGetRawArg("broadcastUserId", out value)', "documented broadcaster channel ID"),
    ("value is int", "numeric Twitch role normalization"),
    ("NumberStyles.None,\n            CultureInfo.InvariantCulture, out role", "string Twitch role normalization"),
    ("bool.TryParse(text.Trim(), out parsed)", "string Boolean normalization"),
    ("StringComparison.Ordinal", "exact broadcaster ID comparison"),
    ('CPH.TryGetArg<string>("rawInput", out rawInput)', "rawInput accepts Start-adjusted or full command input"),
    ("if (tokens.Length == 2)", "Start-adjusted rawInput target/amount form"),
    ("else if (tokens.Length == 3", "full-command rawInput form"),
    ("targetName = tokens[offset]", "shared exact two-argument rawInput parser"),
    ("hasRole && role == 4", "broadcaster role 4 authorization"),
    ("hasRole && role == 3", "moderator role 3 authorization"),
    ("if (isBroadcaster || isModerator) return true", "independent host authorization evidence"),
    ("TipBot admin grant denied; ", "sanitized denied-authorization diagnostics"),
    ("NumberStyles.None, CultureInfo.InvariantCulture, out amount", "strict positive integer admin amount parser"),
    ("MaxAdminGrantAmount = 1000000", "admin grant sane maximum"),
    ('InvokeEngine(engine, "ProcessDonation", request)', "core donation operation"),
    ('InvokeEngine(engine, "RetryOutbox", outboxId', "outbox retry"),
    ('InvokeEngine(engine, "DeadLetterOutbox"', "capped dead letter"),
    ("MaxOutboxAttempts = 5", "five-attempt cap"),
    ('InvokeEngine(GetEngine(), "Backup", BackupDirectory, 10)', "online core backup with retention"),
    ("ExceptionDispatchInfo.Capture(ex.InnerException).Throw()", "reflection exception unwrapping"),
    ('private static readonly string AppRoot = ResolveAppRoot();', "derived host AppRoot"),
    ('Path.Combine(AppRoot, "TipBot")', "derived TipBot runtime root"),
    ('Path.Combine(RuntimeRoot, "data", "tipbot.db")', "derived database path"),
    ('Path.Combine(InstallRoot, "backups", "sqlite")', "new SQLite backup root"),
]:
    require(needle, label)

send_chat = SOURCE.split("private void SendChat(string message)", 1)[1].split(
    "private bool LogFailure", 1)[0]
if (send_chat.count('CPH.SetArgument("tipBotResponse", message);') != 1
        or SOURCE.count('CPH.SetArgument("tipBotResponse", "");') != 3
        or send_chat.count("CPH.TwitchGetBot()") != 1
        or send_chat.count("CPH.TwitchGetBroadcaster()") != 1
        or send_chat.count("CPH.LogInfo(") != 6
        or '"TipBot response diagnostic: bot-ready=false"' not in send_chat
        or '"TipBot response diagnostic: bot-ready=true; login=" + bot.UserLogin' not in send_chat
        or '"TipBot response diagnostic: bot-ready=false; diagnostic=" + ex.GetType().Name' not in send_chat
        or '"TipBot response diagnostic: broadcaster-ready=false"' not in send_chat
        or '"TipBot response diagnostic: broadcaster-ready=true; login=" + broadcaster.UserLogin' not in send_chat
        or '"TipBot response diagnostic: broadcaster-ready=false; diagnostic=" + ex.GetType().Name' not in send_chat
        or send_chat.find("CPH.TwitchGetBot()") > send_chat.find('CPH.SetArgument("tipBotResponse", message);')
        or send_chat.find("CPH.TwitchGetBroadcaster()") > send_chat.find('CPH.SetArgument("tipBotResponse", message);')
        or "CPH.SendMessage" in send_chat or SOURCE.count("CPH.SendMessage(") != 1
        or "CPH.SendMessage(message, true, false);" not in SOURCE or "ex.Message" in send_chat):
    raise SystemExit("SendChat must log sanitized Info bot/broadcaster guard diagnostics before only setting tipBotResponse")

extension_handler = SOURCE.split("public object HandleExtensionTip(object command)", 1)[1].split(
    "private bool ProcessTip", 1)[0]
shared_tip = SOURCE.split("private bool ProcessTip", 1)[1].split("public bool BalanceCommand()", 1)[0]
if ("TryReadChatIdentity" in extension_handler or "userName" in extension_handler
        or "CPH.TwitchGetUserInfoById(viewerId)" not in extension_handler
        or "ProcessTip(\"extension:\" + channelId + \":\" + requestId" not in extension_handler):
    raise SystemExit("Extension identity must come only from CPH and enter the shared ensure/consume path")
for needle in (
    'InvokeEngine(engine, "EnsureUserAndDailyGrant"', 'InvokeEngine(engine, "ConsumeTip"',
    "TipResponseMessage(result, displayName)", "DispatchPending(engine, 100)",
    "if (directChat) SendExtensionChat(response);", "if (!(bool)Get(result, \"IsDuplicate\")",
):
    if needle not in shared_tip:
        raise SystemExit("Chat/extension shared tip contract missing: " + needle)
for needle in (
    '"TipBot.ExtensionTipResult"', '"tip_result"', '"no_balance"', '"user_not_found"',
    'Get(result, "SpentBalance").ToString().ToLowerInvariant()',
):
    if needle not in shared_tip:
        raise SystemExit("Explicit extension result DTO mapping missing: " + needle)
if SOURCE.count("ProcessTip(") < 3:
    raise SystemExit("Both native and extension handlers must call the shared tip path")

adapter_dispose = SOURCE.split("public void Dispose()", 1)[1].split("public bool Execute()", 1)[0]
if (adapter_dispose.find("ShutdownExtensionBridge()") < 0
        or adapter_dispose.find("ShutdownExtensionBridge()") > adapter_dispose.find("ShutdownOverlay()")):
    raise SystemExit("Extension bridge must dispose before the overlay")
startup = SOURCE.split("public bool Startup()", 1)[1].split("public bool OnlineBackup()", 1)[0]
if (startup.find("StartExtensionBridge()") < startup.find("Invoke(overlay, \"Start\"")
        or startup.find("StartExtensionBridge()") > startup.find("DispatchPending(engine, 100)")
        or "return LogFailure(\"extension bridge startup" in startup):
    raise SystemExit("Extension startup must follow overlay init, return quickly, and not break recovery")
for needle in (
    "ClientWebSocket", "Task.Run(RunAsync)", "DataContractJsonSerializer", "MaxMessageBytes = 64 * 1024",
    "frame.EndOfMessage", "ExtensionMessageBuffer", "_sendLock.WaitAsync(cancellationToken)",
    "Task.Delay(TimeSpan.FromSeconds(reconnectDelaySeconds), _dispose.Token)",
    "_dispose.Cancel()", "socket.Abort()", "worker.GetAwaiter().GetResult()",
    '"X-Channel-Id"', '"Authorization"', '"Bearer " + _channelToken',
    'endpoint.Scheme, "wss"', "_handler(command)", "if (_dispose.IsCancellationRequested) return;",
):
    if needle not in EXTENSION_CORE:
        raise SystemExit("Extension transport contract missing: " + needle)
if EXTENSION_CORE.count("Task.Run(") != 1:
    raise SystemExit("Exactly one extension bridge worker is intentional and required")
for forbidden in ("ServerCertificateValidationCallback", "RemoteCertificateValidationCallback", "ws://"):
    if forbidden in EXTENSION_CORE:
        raise SystemExit("Extension transport must use normal certificate validation and wss only: " + forbidden)
log_failure = EXTENSION_CORE.split("private void LogFailure", 1)[1].split("private void ThrowIfDisposed", 1)[0]
if any(value in log_failure for value in ("_channelToken", "_endpoint", "ex.Message")):
    raise SystemExit("Extension failures must never log tokens, URLs with data, or raw exception messages")
example = (ROOT / "config" / "extension.local.example.json").read_text(encoding="utf-8-sig")
gitignore = (ROOT / ".gitignore").read_text(encoding="utf-8-sig")
if ('"enabled": false' not in example or "example.invalid" not in example
        or "REPLACE_WITH_PER_CHANNEL_TOKEN" not in example
        or "**/extension.local.json" not in gitignore
        or (ROOT / "config" / "extension.local.json").exists()):
    raise SystemExit("Extension local credentials must be disabled, placeholder-only, excluded, and absent from public config")

dispatch_one = SOURCE.split("private void DispatchOne", 1)[1].split(
    "private object GetOverlayService", 1)[0]
for needle in (
    'GetOverlayService(engine)',
    'Invoke(overlay, "Start", new object[0])',
    'Invoke(overlay, "Enqueue", new object[] { item, _streamerName })',
    "Deliberately no AckOutbox here",
    "acknowledges only browser /complete after the exit animation",
):
    if needle not in dispatch_one:
        raise SystemExit("Production local-overlay enqueue/ack contract missing: " + needle)
for forbidden in ("SendCustomAlert", "daAlertExternalId", "daAlertHeader", "AckOutbox\", outboxId"):
    if forbidden in dispatch_one:
        raise SystemExit("Tip dispatch must not call DonationAlerts or acknowledge on enqueue: " + forbidden)
for obsolete in ('CPH.TryGetArg<int>("role"', 'CPH.TryGetArg<bool>("isModerator"'):
    if obsolete in SOURCE:
        raise SystemExit("Authorization must not require one generic argument representation")
if '"input0"' in SOURCE:
    raise SystemExit("Admin command parsing must ignore input0 entirely")
admin_parser = SOURCE.split("private bool TryParseAdminGrantInput", 1)[1].split(
    "private void SendAdminGrantUsage", 1)[0]
if (admin_parser.count('string.Equals(tokens[0], "!датьтипы", StringComparison.OrdinalIgnoreCase)') != 2
        or "tokens.Length != 3" not in admin_parser):
    raise SystemExit("Full message/rawInput command forms must require the exact !датьтипы token")

custom_alert = INTEGRATION.split("public bool SendCustomAlert()", 1)[1].split(
    "private string GetStringArgument", 1)[0]
for needle in ('{ "is_shown", isShown }', '{ "external_id", externalId }',
               'string isShown = GetStringArgument("daAlertIsShown").Trim()',
               'if (isShown.Length == 0)\n            isShown = "0";',
               'if (isShown != "0" && isShown != "1")',
               'string imageUrl = GetStringArgument("daAlertImageUrl").Trim()',
               'values["image_url"] = imageUrl', "ExecuteWithTokenRefresh(",
               "Service.CreateCustomAlert", 'Logger.Debug("Custom alert accepted"',
               "LogCustomAlertResponse(response)", 'root["data"] as JObject',
               'SafeCustomAlertResponseField(data["id"])',
               'SafeCustomAlertResponseField(data["is_shown"])',
               'SafeCustomAlertResponseField(data["shown_at"])',
               'SafeCustomAlertResponseField(data["created_at"])'):
    if needle not in custom_alert:
        raise SystemExit("Custom-alert optional-args/stable-ID/sanitized-response contract missing: " + needle)
if 'Logger.Debug(response' in custom_alert or 'Logger.Error(response' in custom_alert or 'e.Message' in custom_alert:
    raise SystemExit("Custom-alert response/exception content must never be logged raw")

admin_method = SOURCE.split("public bool AdminGrantCommand()", 1)[1].split(
    "public bool ProcessDonation()", 1)[0]
startup = SOURCE.split("public bool Startup()", 1)[1].split("public bool OnlineBackup()", 1)[0]
if (startup.find("CPH.TwitchGetBot()") > startup.find("DispatchPending(engine, 100)")
        or "ex.Message" in startup):
    raise SystemExit("Startup bot diagnostic must precede outbox recovery and log exception types only")
for forbidden in ("EnsureUserAndDailyGrant", "ConsumeTip", "DispatchPending", "SendCustomAlert"):
    if forbidden in admin_method:
        raise SystemExit("Admin command must not initialize a user, consume a tip, or dispatch an alert: " + forbidden)
for needle in (
    "UserStore.FindByNormalizedName", "EventStore.TryGet", "EventStore.Save",
    'SqliteDatabase.AdminGrantEvent', '"admin-grant"', "long.MaxValue - request.Amount",
    "request.Amount <= 0 || request.Amount > MaxAdminGrantAmount",
):
    if needle not in ADMIN_CORE:
        raise SystemExit("Missing transactional admin-grant core contract: " + needle)
if "INSERT INTO outbox" in ADMIN_CORE or "EnsureCore" in ADMIN_CORE or "UserStore.Insert" in ADMIN_CORE:
    raise SystemExit("Admin grant core must not create users or outbox entries")

for forbidden in (r"new\s+Thread\b", r"Task\.Run\b", r"new\s+Timer\b"):
    if re.search(forbidden, SOURCE) or re.search(forbidden, OVERLAY_CORE):
        raise SystemExit("Adapter/overlay must not create dedicated workers/timers: " + forbidden)
updater_launcher = (ROOT / "src" / "TipBot" / "Internal" / "UpdaterLauncher.cs").read_text(encoding="utf-8-sig")
if (re.search(r"Process\.Start\b", SOURCE) or re.search(r"Process\.Start\b", OVERLAY_CORE)
        or len(re.findall(r"Process\.Start\b", updater_launcher)) != 1):
    raise SystemExit("Only the isolated canonical updater launcher may start a process")
for needle in ("UpdaterLauncher", "TipBotUpdater.exe", "UseShellExecute = false", "/admin/api/update/apply"):
    if needle not in OVERLAY_CORE + updater_launcher:
        raise SystemExit("Missing canonical updater launch guard: " + needle)
for needle in (
    "public const int DefaultPort = 18765", "public const int MaxActive = 4",
    "public const int HoldMilliseconds = 9000", "http://127.0.0.1:",
    "BeginGetContext", "public void Start()", "public void Stop()", "public void Dispose()",
    "_known.ContainsKey(item.OutboxId)", "_pending.Enqueue(entry)",
    "_engine.AckOutbox(outboxId, entry.ClaimToken)", "case \"/assets/Ui_coins.mp3\"",
    "case \"/assets/fonts/radiance-light.otf\"", "context.Request.IsLocal",
):
    if needle not in OVERLAY_CORE:
        raise SystemExit("Missing local overlay service contract: " + needle)
for needle in (
    "textContent = shortName", "setTimeout(() => startExit(record), latest.holdMilliseconds || 9000)",
    "fetch(`/complete?id=${encodeURIComponent(record.data.id)}`", "method: 'POST'",
    "@keyframes enter-right", "@keyframes exit-right", "new URLSearchParams(location.search).get('demo') === '1'",
    "#FF4D4D", "radiance-light.otf", "Array.from(String(value || ''))",
    "for (let slot = 0; slot < 4; slot++) if (!used.has(slot)) return slot",
):
    if needle not in OVERLAY_HTML:
        raise SystemExit("Missing local overlay HTML/animation/demo contract: " + needle)
if "innerHTML" in OVERLAY_HTML:
    raise SystemExit("Overlay must use textContent, never HTML interpolation")

if "NumberStyles.Number" in CORE or "CultureInfo.CurrentCulture" in CORE:
    raise SystemExit("Converted amounts must not use host culture or NumberStyles.Number group separators")
for needle in (
    "NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent",
    "CultureInfo.InvariantCulture, out amount",
):
    if needle not in CORE:
        raise SystemExit("Missing strict invariant core decimal contract: " + needle)

dispatch = SOURCE.split("private void DispatchPending", 1)[1].split("private void DispatchOne", 1)[0]
for needle in (
    "for (int i = 0; i < limit; i++)",
    'new string[] { "Limit", "LeaseDuration" }',
    "new object[] { 1, TimeSpan.FromMinutes(15) }",
    "DispatchOne(engine, items[0])",
):
    if needle not in dispatch:
        raise SystemExit("Outbox must claim one item immediately before each send: " + needle)

oauth_listener = INTEGRATION.split("public bool ServeAndListenAuth", 1)[1].split(
    "public string GetAuthLink", 1)[0]
for needle in (
    "AuthTimeoutMilliseconds = 120000",
    "if (AuthInProgress)",
    "authTimer.AutoReset = false",
    "authTimer.Stop()",
    "authTimer.Dispose()",
    "ReferenceEquals(Listener, listener)",
    "catch (ObjectDisposedException)",
    "CloseAuthListener(timeoutListener)",
    "finally",
):
    if needle not in INTEGRATION:
        raise SystemExit("Missing OAuth listener lifecycle contract: " + needle)
if "ForceCloseServer" in INTEGRATION or "new System.Timers.Timer(30000)" in INTEGRATION:
    raise SystemExit("Obsolete repeating OAuth listener timer remains")
if "Listener.GetContextAsync()" in oauth_listener or "Listener.Close()" in oauth_listener:
    raise SystemExit("OAuth flow must use its captured per-listener instance, not mutable current state")
if 'public bool ObtainAccessToken()' not in INTEGRATION or 'Service.ObtainToken(code)' not in INTEGRATION:
    raise SystemExit("ObtainAccessToken flow was not retained")

for needle in (
    'Amount.ToString("R", CultureInfo.InvariantCulture)',
    'AmountInUserCurrency.Value.ToString("R", CultureInfo.InvariantCulture)',
    "private const int DonationHistoryMaxPages = 100",
    'keyDonationRecoveryGap = "da.donation.reconciliation.gap.v1"',
    'keyDonationBaselineCutoff = "da.donation.reconciliation.baseline-cutoff.v1"',
    "if (donation.Id <= baselineCutoff)",
    "ATTENTION: donation history recovery is INCOMPLETE",
    "if (!historyEnd)",
    "Initial donation baseline failed; aborting before subscribe",
):
    if needle not in INTEGRATION:
        raise SystemExit("Missing DonationAlerts recovery/numeric contract: " + needle)

run_connection = INTEGRATION.split("private void RunConnection", 1)[1].split(
    "private string ReceiveSocketMessage", 1)[0]
order = [run_connection.find(needle) for needle in (
    "Observer.Dispatch(EventRecoveryRequested)",
    "SubscribeToTheChannel(socket",
    "Observer.Dispatch(EventSubscriptionsReady)",
)]
if -1 in order or order != sorted(order):
    raise SystemExit("Recovery must run before subscribe and reconcile again after subscribe")

handle = INTEGRATION.split("private void HandleDonationData", 1)[1].split(
    "private void SetDonationRecoveryGap", 1)[0]
if handle.find("ValidateRetryableTextDonation") > handle.find("TryMarkDonationSeen"):
    raise SystemExit("Retryable text validation must precede mark-seen")
if -1 in (handle.find("ValidateRetryableTextDonation"), handle.find("TryMarkDonationSeen")):
    raise SystemExit("Missing retryable text donation validation")

trigger = INTEGRATION.split("private void TriggerDonationEventBySum", 1)[1].split(
    "public bool MediaCheckerLoop", 1)[0]
any_index = trigger.find("EmitTrigger(eventDonationAny")
range_parse_index = trigger.find("TryParseDonationAmount")
if -1 in (any_index, range_parse_index) or any_index > range_parse_index:
    raise SystemExit("DA Any must be emitted before exact/range routing")
if "EmitTrigger(bestMatch.HasValue" in trigger:
    raise SystemExit("DA Any must not remain an exact/range fallback")

# Mirror the specified SHA-256 construction to check its fixed wire format boundaries.
for event_key in ("", "a126e8a8-43f7-4a14-8990-e8c3feea76d8", "x" * 1000):
    digest = hashlib.sha256(("tip\0" + event_key).encode("utf-8")).hexdigest()[:28]
    external_id = "tip-" + digest
    if len(external_id) != 32 or not re.fullmatch(r"tip-[0-9a-f]{28}", external_id):
        raise SystemExit("Stable external ID format check failed")

wrappers = {
    "ChatMessageAction.cs": "ProcessChatMessage",
    "TipCommandAction.cs": "TipCommand",
    "BalanceCommandAction.cs": "BalanceCommand",
    "AdminGrantAction.cs": "AdminGrantCommand",
    "DonationAction.cs": "ProcessDonation",
    "OutboxRetryAction.cs": "RetryOutbox",
    "StartupAction.cs": "Startup",
    "BackupAction.cs": "OnlineBackup",
}
try:
    validate_central_isolation(SOURCE)
except ValueError as exc:
    raise SystemExit(str(exc))
for filename, method in wrappers.items():
    wrapper = (ROOT / "streamerbot" / filename).read_text(encoding="utf-8-sig")
    try:
        validate_minimal_wrapper(wrapper, method)
    except ValueError as exc:
        raise SystemExit(str(exc))

# Negative checks prove the validator rejects a regression rather than merely
# accepting the currently valid source text.
for invalid in (
    "using TipBot;", "using System.Data.SQLite;", "TipBotEngine typed;",
    "TipBot.TipBotEngine typed;", "System.Data.SQLite.SQLiteConnection typed;", "dynamic typed;",
):
    try:
        validate_central_isolation(SOURCE + "\n" + invalid)
    except ValueError:
        pass
    else:
        raise SystemExit("Isolation validator failed to reject: " + invalid)
reversed_loads = SOURCE.replace(
    "Assembly.LoadFrom(ManagedSqlitePath);\n            Assembly tipBotAssembly = Assembly.LoadFrom(TipBotAssemblyPath);",
    "Assembly.LoadFrom(TipBotAssemblyPath);\n            Assembly.LoadFrom(ManagedSqlitePath);",
)
try:
    validate_central_isolation(reversed_loads)
except ValueError:
    pass
else:
    raise SystemExit("Isolation validator failed to reject reversed assembly loading")

chat_wrapper = (ROOT / "streamerbot" / "ChatMessageAction.cs").read_text(encoding="utf-8-sig")
if "ProcessChatMessage" not in chat_wrapper or any(
        method in chat_wrapper for method in ("TipCommand", "BalanceCommand", "AdminGrantCommand")):
    raise SystemExit("Generic chat action must only process chat, never execute commands")

for project_name in ("AdapterSyntaxValidation.csproj", "WrapperSyntaxValidation.csproj", "HostLoaderSmoke.csproj"):
    project = (ROOT / "tools" / project_name).read_text(encoding="utf-8-sig")
    if ('<Reference Include="TipBot">' in project or '<Reference Include="System.Data.SQLite">' in project
            or "Microsoft.CSharp" in project):
        raise SystemExit("Host adapter compilation must not reference TipBot/SQLite/Microsoft.CSharp: " + project_name)

patch_script = (ROOT / "tools" / "patch_live_central_reflection.py").read_text(encoding="utf-8-sig")
for needle in (
    r'Path(r"C:\TipStreamers.bot\app\data\actions.json")',
    "ensure_host_closed()",
    "codecs.BOM_UTF8",
    "os.replace(temporary, ACTIONS)",
    "before_redacted != expected_redacted",
    "Wrapper byteCode changed:",
    "Central byteCode/references changed:",
    "46d839ea-2435-5e54-80a1-827f6706235a",
    "97f185b7-bb81-55ce-bc5b-1dfcf2f00e0b",
    "validate_central_isolation",
    "CURRENT_WRAPPERS",
    "deterministic actions verified: 9/9",
    "verified after write: 8/8",
):
    if needle not in patch_script:
        raise SystemExit("Offline live-patch safety contract missing: " + needle)
for name, (action_id, _method) in {
    "TipBot Chat Message": ("ee8f0f39-dde6-5617-ba16-8ba259d7b147", "ProcessChatMessage"),
    "TipBot Tip Command": ("0d3f039d-f47f-54ff-a099-f082db6c3788", "TipCommand"),
    "TipBot Balance Command": ("13e7152c-4e04-5d45-84e9-d30b1a5c4788", "BalanceCommand"),
    "TipBot Donation": ("46a99b45-42bc-5e5e-afc3-aac6872d5d0e", "ProcessDonation"),
    "TipBot Outbox Retry": ("743b71d6-b5bd-5ee7-93e9-bea196b5959f", "RetryOutbox"),
    "TipBot Startup": ("2f710dda-f930-5877-887b-8cb3dedeffef", "Startup"),
    "TipBot Online Backup": ("29c87511-f1b4-5e55-b3c0-d3ca34fd737b", "OnlineBackup"),
    "TipBot Admin Grant": ("a25d6603-0b4d-515c-96b5-e5280b3453c5", "AdminGrantCommand"),
}.items():
    if name not in patch_script or action_id not in patch_script:
        raise SystemExit("Offline live-patch deterministic target missing: " + name)

print("Adapter public methods, core calls, official argument names and CPH calls: OK")
print("Invariant decimal producer/parser and per-send outbox claim contracts: OK")
print("Baseline-before-subscribe plus second reconciliation, retryable conversion, paged gap logging: OK")
print("DA Any plus additional exact/range routing, retry/dead-letter cap, startup and backup: OK")
print("Stable external ID format: exactly 32 characters: OK")
print("No adapter worker threads/timers/tasks; exactly one TipBot.dll extension worker; no second process: OK")
print("Extension wss auth/64KiB fragmented transport, serialized sends, reconnect/dispose and token-safe logs: OK")
print("Reflection-only trusted extension identity, shared tip path/DTOs, local disabled config and direct error chat: OK")
print("Generic chat action has no command execution: OK")
print("Central has zero TipBot/SQLite compile types/references; negative isolation checks: OK")
print("Central explicitly loads native SQLite, managed SQLite, then TipBot; reflection unwraps exceptions: OK")
print("All eight wrappers are minimal one-dispatch actions without LoadFrom/reflection: OK")
combined_patch_script = (ROOT / "tools" / "patch_live_commands_and_chat.py").read_text(encoding="utf-8-sig")
for needle in (
    r'Path(r"C:\TipStreamers.bot\app\data\actions.json")',
    r'Path(r"C:\TipStreamers.bot\app\data\commands.json")',
    "ensure_host_closed()",
    "central_patch.load_new_code()",
    'OLD_TIP_ALIASES = "!tip\\n!тип\\n!t"',
    "b7dc294a-a8aa-56a1-9c93-6620ffb09840",
    "67943330-2639-5cbd-a281-01ba8a6c61a2",
    "2f39d8ea-465f-51cd-ba60-7332127eaf56",
    "45a20081-5626-5544-bd7a-ecf9e98021c7",
    "a4cb2ce4-4643-5bc0-a77c-a13ff13e8bfe",
    "ce3039d7-6dda-578c-a7ad-e7a6617eaacb",
    "27c283fb-8f3f-5962-818d-a67a74c4754a",
    '"type": 401',
    "expected_tip_triggers()",
    "before_redacted != expected_redacted",
    "before_other_commands != after_other_commands",
    "write_json_atomic(ACTIONS, expected_actions)",
    "write_json_atomic(COMMANDS, expected_commands)",
    "os.replace(temporary, path)",
    ".pre-tipbot-commands-chat-",
    "verified_actions != expected_actions or verified_commands != expected_commands",
):
    if needle not in combined_patch_script:
        raise SystemExit("Combined closed-host command/chat patch safety contract missing: " + needle)
if combined_patch_script.count("ensure_host_closed()") != 3:
    raise SystemExit("Combined patch must require a closed host before validation and before writing")
fixture_test = (ROOT / "tools" / "test_commands_and_chat_patch.py").read_text(encoding="utf-8-sig")
for needle in ("TemporaryDirectory", "patcher.ACTIONS = actions_path", "patcher.COMMANDS = commands_path",
               "Wrong current deterministic ID refused before writes"):
    if needle not in fixture_test:
        raise SystemExit("Combined patch disposable-fixture coverage missing: " + needle)
smoke_stubs = (ROOT / "tools" / "HostLoaderSmokeStubs.cs").read_text(encoding="utf-8-sig")
if ("DispatchNativeResponse" not in smoke_stubs or "string.IsNullOrWhiteSpace(message)" not in smoke_stubs
        or "TwitchGetBroadcaster" not in smoke_stubs or "BroadcasterReadCount" not in smoke_stubs
        or smoke_stubs.count("public void SendMessage(") != 1
        or "public void SendMessage(string message, bool useBot = true, bool fallback = true)" not in smoke_stubs
        or "DirectMessages" not in smoke_stubs or "if (!useBot || fallback)" not in smoke_stubs):
    raise SystemExit("Runtime smoke must model native empty guards and one recording-only bot/no-fallback extension send")
print("Combined closed-host two-file patch, exact command/trigger IDs and disposable fixture contracts: OK")
print("Response argument handoff, per-response sanitized Info bot/broadcaster diagnostics and native empty-message guard are enforced by static/runtime-smoke contracts: OK")
admin_patch = (ROOT / "tools" / "patch_live_admin_grant.py").read_text(encoding="utf-8-sig")
for needle in (
    r'Path(r"C:\TipStreamers.bot\app\data\actions.json")',
    r'Path(r"C:\TipStreamers.bot\app\data\commands.json")',
    "ensure_host_closed()", "central_patch.load_new_code()",
    "a25d6603-0b4d-515c-96b5-e5280b3453c5",
    "47375fb2-b039-539d-874c-23e290e78eac",
    "e5fa74f1-de76-5022-a2ad-e90a5e9c0b82",
    'ADMIN_GROUPS = ["Broadcaster", "Moderator"]',
    '"location": 0', '"type": 401', '"grantType": 0',
    "before_redacted != after_redacted", "before_other_commands != after_other_commands",
    "write_json_atomic(ACTIONS, expected_actions)",
    "write_json_atomic(COMMANDS, expected_commands)",
    ".pre-tipbot-admin-grant-", "verified_actions != expected_actions",
):
    if needle not in admin_patch:
        raise SystemExit("Admin-grant closed-host patch safety contract missing: " + needle)
if len(re.findall(r"(?m)^    ensure_host_closed\(\)$", admin_patch)) != 2:
    raise SystemExit("Admin-grant patch must require a closed host before validation and before writing")
admin_fixture = (ROOT / "tools" / "test_admin_grant_patch.py").read_text(encoding="utf-8-sig")
for needle in ("TemporaryDirectory", "patcher.ACTIONS = actions_path", "patcher.COMMANDS = commands_path",
               "open/locked host fixture was not refused", "Wrong current deterministic ID refused before writes"):
    if needle not in admin_fixture:
        raise SystemExit("Admin-grant disposable fixture coverage missing: " + needle)
print("Admin role/message/rawInput parsing without input0, paid-only transactional grant, no tip/user/outbox side effects: OK")
print("Closed-host admin two-file patch, native Start/permissions/trigger and fixture contracts: OK")
da_patch_script = (ROOT / "tools" / "patch_live_da_oauth.py").read_text(encoding="utf-8-sig")
for needle in (
    r'Path(r"C:\TipStreamers.bot\app\data\actions.json")',
    "ensure_host_closed()",
    "install.patched.sb.sha256",
    'ACTION_NAME = "-- DonationAlerts Code"',
    'CODE_NAME = "DonationAlert Method Collection"',
    'expected_block["byteCode"] = imported_block["byteCode"]',
    "before_redacted != expected_redacted",
    'for field in ("precompile", "references", "id", "name")',
    "codecs.BOM_UTF8",
    "os.replace(temporary, ACTIONS)",
    ".pre-da-oauth-",
    "verified != expected",
):
    if needle not in da_patch_script:
        raise SystemExit("DonationAlerts closed-host patch safety contract missing: " + needle)
if da_patch_script.count("ensure_host_closed()") != 3:  # definition plus two runtime checks
    raise SystemExit("DonationAlerts patch must require a closed host before validation and before writing")
build_patch_script = (ROOT / "tools" / "build_patched_sb.py").read_text(encoding="utf-8-sig")
if 'EXPECTED_RELEASE_SHA256 = "78086c76bafe37fc5b66658e6e2f1a91e5fc1016ba1a336783c2082c432fbea9"' not in build_patch_script:
    raise SystemExit("Approved release SHA256 must remain unchanged")
for needle in ("EXPECTED_PATCHED_SOURCE_SHA256", "Patched integration.cs SHA256 mismatch"):
    if needle not in build_patch_script:
        raise SystemExit("Patched source hash validation missing: " + needle)

combined_fix_patch = (ROOT / "tools" / "patch_live_roles_bot_alert.py").read_text(encoding="utf-8-sig")
for needle in (
    r'Path(r"C:\TipStreamers.bot\app\data\actions.json")',
    "ensure_host_closed()", "central_patch.load_new_code()", "da_patch.load_new_action()",
    "pre-tipbot-roles-bot-alert-",
    'ADMIN_ID = "a25d6603-0b4d-515c-96b5-e5280b3453c5"',
    'expected_da["byteCode"]', "before_redacted != after_redacted",
    "write_json_atomic(ACTIONS, expected)", "verified != expected",
):
    if needle not in combined_fix_patch:
        raise SystemExit("Combined roles/bot/alert closed-host patch safety contract missing: " + needle)
combined_fixture = (ROOT / "tools" / "test_roles_bot_alert_patch.py").read_text(encoding="utf-8-sig")
for needle in ("TemporaryDirectory", "patcher.ACTIONS = actions_path", "commands_path.read_bytes() == commands_bytes",
               "open/locked host fixture was not refused", "wrong deterministic ID was not refused"):
    if needle not in combined_fixture:
        raise SystemExit("Combined roles/bot/alert disposable fixture coverage missing: " + needle)
smoke_source = (ROOT / "tools" / "HostLoaderSmoke.cs").read_text(encoding="utf-8-sig")
for needle in ("smoke-admin-bool-broadcaster", "smoke-admin-bool-moderator",
               "smoke-admin-string-moderator", "smoke-admin-role-moderator",
               "smoke-admin-id-broadcaster", "smoke-admin-missing",
               "smoke-admin-raw-full", "smoke-admin-prefix-raw", "smoke-admin-prefix-message",
               'CPHHost.Args["input0"] = "ignored-input0"',
               'SetAdminCommand("smoke-admin-broadcaster", "4", null',
               "broadcaster-ready=true; login=smoke_broadcaster",
               "broadcaster-ready=false", "CPHHost.BroadcasterReadCount"):
    if needle not in smoke_source:
        raise SystemExit("Admin authorization/response diagnostic smoke coverage missing: " + needle)
print("Framework-only central/wrapper/smoke projects and closed-host central+wrapper patch safety: OK")
central_fixture = (ROOT / "tools" / "test_central_reflection_patch.py").read_text(encoding="utf-8-sig")
for needle in ("TemporaryDirectory", "patcher.ACTIONS = actions_path", "len(actions) == 13",
               'admin_command["userCooldown"] = 42', "commands_path.read_bytes() == commands_bytes",
               "deterministic actions verified: 9/9", "verified after write: 8/8",
               "wrong current deterministic ID was not refused"):
    if needle not in central_fixture:
        raise SystemExit("Clean 13-action central patch disposable-fixture coverage missing: " + needle)
print("Current central patch supports a clean 13-action/13-trigger production profile after diagnostics removal, current import hash, eight wrappers and preserved native responses/admin/config: OK")

import_document = decode_sb((ROOT / "streamerbot" / "tipbot.sb").read_bytes())
native_response_count = 0
for action in import_document["data"]["actions"]:
    native = [s for s in action["subActions"] if s.get("type") == 10]
    if action["name"] in RESPONSE_ACTIONS:
        if action["subActions"][1:] != [native_response_guard(action["name"]),
                                        native_chat_response(action["name"])] or len(native) != 1:
            raise SystemExit("Deterministic native response/guard/index mismatch: " + action["name"])
        response = native[0]
        if (response["text"] != "%tipBotResponse%" or response["useBot"] is not True
                or response["fallback"] is not False or response["pin"] is not False
                or response["pinToStreamEnd"] is not False or response["index"] != 2):
            raise SystemExit("Native type-10 response fields differ: " + action["name"])
        native_response_count += 1
    elif native:
        raise SystemExit("Non-response TipBot action has a native response: " + action["name"])
if native_response_count != 3:
    raise SystemExit("Exactly three deterministic native TipBot responses are required")

native_patch = (ROOT / "tools" / "patch_live_native_chat.py").read_text(encoding="utf-8-sig")
for needle in (
    r'Path(r"C:\TipStreamers.bot\app\data\actions.json")',
    "ensure_host_closed()", "central_patch.load_new_code()", "len(live[\"actions\"]) != 13",
    "!= 13", "CURRENT_WRAPPERS", "native_response_guard", "native_chat_response",
    "before_redacted != after_redacted", "write_json_atomic(ACTIONS, expected)",
    ".pre-tipbot-native-chat-", "verified != expected", "response_count != 3",
    "os.replace", "All other TipBot actions remain code-only",
):
    if needle not in native_patch and (needle != "os.replace" or needle not in
            (ROOT / "tools" / "patch_live_commands_and_chat.py").read_text(encoding="utf-8-sig")):
        raise SystemExit("Native-chat closed-host patch safety contract missing: " + needle)
if len(re.findall(r"(?m)^    ensure_host_closed\(\)$", native_patch)) != 2:
    raise SystemExit("Native-chat patch must require a closed host before validation and before writing")
native_fixture = (ROOT / "tools" / "test_native_chat_patch.py").read_text(encoding="utf-8-sig")
for needle in (
    "TemporaryDirectory", "patcher.ACTIONS = actions_path", "len(actions) == 13",
    "existing DA response", "commands_path.read_bytes() == commands_bytes",
    "open/locked host fixture was not refused", "wrong current deterministic ID was not refused",
    "wrong current action count was not refused", "len(tipbot_responses) == 3",
):
    if needle not in native_fixture:
        raise SystemExit("Native-chat disposable fixture coverage missing: " + needle)
print("Deterministic .sb has exactly three guarded native bot/no-fallback type-10 responses: OK")
print("Closed-host native-chat patch and 13-action disposable fixture preservation contracts: OK")
print("OAuth one-in-flight/120000 ms one-shot/disposal/stale-identity and token-flow retention contracts: OK")
print("Closed-host DonationAlerts-only byteCode patch and source/release hash safety contracts: OK")
print("DonationAlerts optional custom-alert API remains intact; production tips use only the local overlay: OK")
print("Chat color validation, avatar ID/login fallback, enqueue-without-ack and AppDomain disposal contracts: OK")
print("Combined roles/bot/alert code-only closed-host patch and disposable fixture contracts: OK")
print("Broadcaster/moderator bool/string/role/ID authorization smoke cases and fail-closed denials: OK")

# Admin panel: persisted pause, transactional paid adjustments, local API and self-contained UI.
admin_core = (ROOT / "src" / "TipBot" / "AdminPanelOperations.cs").read_text(encoding="utf-8-sig")
admin_html = (ROOT / "admin" / "index.html").read_text(encoding="utf-8-sig")
schema = (ROOT / "src" / "TipBot" / "Internal" / "SchemaMigrations.cs").read_text(encoding="utf-8-sig")
tip_core = (ROOT / "src" / "TipBot" / "TipOperations.cs").read_text(encoding="utf-8-sig")
for needle in (
    "CurrentVersion = 5", "CREATE TABLE IF NOT EXISTS app_state", "INSERT OR IGNORE INTO app_state",
    "CREATE TABLE IF NOT EXISTS donations", "free_granted BETWEEN 0 AND 3",
    "tips_paused", "ApplyVersion3", "ApplyVersion5", "admin_note TEXT NOT NULL DEFAULT ''",
):
    if needle not in schema:
        raise SystemExit("Missing additive admin pause schema contract: " + needle)
for needle in (
    "GetAdminPanelSnapshot", "GetTipsPaused", "SetTipsPaused", "AdjustPaidBalance",
    "SetAdminUserNote", "AdminPanelNoteEvent", "MaxAdminUserNoteLength = 1000",
    "AdminPanelAdjustEvent", "_database.Write", "event_type = 'donation' AND paid_delta > 0",
    "ORDER BY ledger.ledger_id DESC", "AdminPaidAdjustmentOutcome.NoBalance",
):
    if needle not in admin_core:
        raise SystemExit("Missing transactional admin panel core contract: " + needle)
if "outbox" in admin_core.lower():
    raise SystemExit("Admin paid/pause operations must not create outbox alerts")
if "TipOutcome.Paused" not in tip_core or "GetTipsPaused(connection)" not in tip_core:
    raise SystemExit("ConsumeTip must check pause inside the core transaction")
paused_branch = SOURCE.split('if (outcome == "Paused")', 1)[1].split('if (outcome == "NoBalance")', 1)[0]
if "приём типов приостановлен." not in paused_branch or "DispatchPending" in paused_branch:
    raise SystemExit("Paused adapter branch must respond without dispatch or spending")
for needle in (
    "/admin/api/snapshot", "/admin/api/pause", "/admin/api/paid", "/admin/api/avatar",
    "/admin/api/user/note", "TryReadAdminNote", "MaxAdminNoteBodyBytes = 4000",
    "new UTF8Encoding(false, true)", "X-TipBot-Local", "Sec-Fetch-Site", "same-origin",
    "AdminAvatarUrl", "_avatarSync",
):
    if needle not in OVERLAY_CORE:
        raise SystemExit("Missing local admin API/security/avatar contract: " + needle)
for needle in (
    "formatAmount", "100000n", "7ch", "crypto.randomUUID()", "X-TipBot-Local",
    "/admin/api/snapshot", "/admin/api/paid", "/admin/api/avatar", "/admin/api/user/note",
    "openNoteModal", "saveNote", "cancelNoteEdit", "noteOverrides", "snapshotStartedAtSave",
    "noteEdit", "noteSave", "noteCancel", "textContent",
):
    if needle not in admin_html:
        raise SystemExit("Missing production admin UI contract: " + needle)
for forbidden in ("innerHTML", "eval("):
    if forbidden in admin_html:
        raise SystemExit("Admin HTML must avoid HTML interpolation/eval: " + forbidden)
if re.search(r"<script[^>]+src\s*=", admin_html, re.I):
    raise SystemExit("Admin HTML must not load external script code")
for path, needle in (
    (ROOT / "tools" / "deploy_tipbot.ps1", "admin\\index.html"),
    (ROOT / "tools" / "package_friend_release.py", '"admin/index.html": "admin/index.html"'),
    (ROOT / "tools" / "prepare_host_loader_smoke.py", 'ROOT / "admin"'),
):
    if needle not in path.read_text(encoding="utf-8-sig"):
        raise SystemExit("Admin deployment/package contract missing in " + path.name)
if '"CHANGELOG_RU.md": "CHANGELOG_RU.md"' not in (ROOT / "tools" / "package_friend_release.py").read_text(encoding="utf-8-sig"):
    raise SystemExit("Friend package must include the Russian version changelog")
avatar_session = (ROOT / "src" / "TipBot" / "AvatarSessionOperations.cs").read_text(encoding="utf-8-sig")
donation_journal = (ROOT / "src" / "TipBot" / "DonationOperations.cs").read_text(encoding="utf-8-sig")
for needle in (
    "GetAvatarSession", "StartAvatarSession", "EndAvatarSession", "avatar_session_id",
    "avatar_session_started_utc", "avatar_session_active",
):
    if needle not in avatar_session:
        raise SystemExit("Missing persisted avatar stream-session contract: " + needle)
for needle in ("INSERT OR IGNORE INTO donations", "MarkDonationTest", "DonationCreatedUtc", "credited_paid"):
    if needle not in donation_journal and needle != "MarkDonationTest":
        raise SystemExit("Missing donation journal contract: " + needle)
for needle in ("MarkDonationTest", "is_test = 1", "donations", "/admin/api/donation/test"):
    if needle not in admin_core + OVERLAY_CORE:
        raise SystemExit("Missing donation test/statistics/API contract: " + needle)
for needle in ("state.donations", "renderDonations", "/admin/api/donation/test", "data-page=\"donations\""):
    if needle not in admin_html:
        raise SystemExit("Missing donation queue UI contract: " + needle)
for needle in ("UpdateAvatarSession", "StartAvatarSession", "EndAvatarSession", "CreatedUtc"):
    if needle not in SOURCE:
        raise SystemExit("Missing adapter avatar-session or donation timestamp contract: " + needle)
pricing_core = (ROOT / "src" / "TipBot" / "DonationPricingOperations.cs").read_text(encoding="utf-8-sig")
for needle in (
    "GetDonationPricing", "SetDonationPricing", "paid_tips_per_unit", "donation_unit_rub",
    "_database.Write", "DonationRevenueRub", "outcome = 'Credited' AND is_test = 0",
):
    if needle not in pricing_core + admin_core:
        raise SystemExit("Missing runtime donation pricing/revenue contract: " + needle)
for needle in (
    "GetDonationPricing(connection)", "DonationRevenueRub",
    "/admin/api/donation-rate", "SetDonationPricing",
):
    if needle not in donation_journal + OVERLAY_CORE + admin_core:
        raise SystemExit("Missing future-only donation pricing/API contract: " + needle)
for needle in (
    "data-page=\"settings\"", "donationRevenueRub", "paidTipsPerUnit", "donationUnitRub",
    "/admin/api/donation-rate", "minmax(0,", "renderDonations",
):
    if needle not in admin_html:
        raise SystemExit("Missing fifth pricing tab/revenue/compact UI contract: " + needle)
print("Admin v5 notes/pause, 3+3 initialization, paid/note idempotency, donation journal/test stats, runtime pricing, RUB revenue, lazy session avatars and compact five-tab UI contracts: OK")

updater = (ROOT / "tools" / "update_tipbot.ps1").read_text(encoding="utf-8-sig")
updater_test = (ROOT / "tools" / "test_update_tipbot.py").read_text(encoding="utf-8-sig")
for needle in (
    "Assert-HostClosed", "Read-VerifiedImport", "New-FullBackup", "deploy_tipbot.ps1",
    "Write-AtomicUtf8Bom", "Post-write", "Set-ExistingProperty", "NoStart",
):
    if needle not in updater:
        raise SystemExit("Missing one-click PowerShell updater safety contract: " + needle)
for needle in (
    "TemporaryDirectory", "semantic diff", "second normal update was not byte-idempotent",
    "checksum mismatch", "wrong deterministic ID/name", "host lock exists",
):
    if needle not in updater_test:
        raise SystemExit("Missing disposable updater fixture contract: " + needle)
print("One-click PowerShell updater backup, closed-host, deterministic patch, atomic verification and fixture contracts: OK")

version_text = (ROOT / "VERSION").read_text(encoding="ascii").strip()
if not re.fullmatch(r"\d+\.\d+\.\d+", version_text):
    raise SystemExit("VERSION must contain strict numeric X.Y.Z")
version_props = (ROOT / "Directory.Build.props").read_text(encoding="utf-8-sig")
for needle in ("InformationalVersion", "TipBotVersion", "AssemblyVersion"):
    if needle not in version_props:
        raise SystemExit("Missing single-source assembly version contract: " + needle)
for needle in (
    "versionLabel", "updateButton", "checkForUpdates", "6 * 60 * 60 * 1000",
    "serovnikmik/tipbot", "/admin/api/update/apply", "prerelease", "draft",
):
    if needle not in admin_html:
        raise SystemExit("Missing GitHub update UI/check contract: " + needle)
for needle in ("updater/TipBotUpdater.exe", "updater/TipBotUpdater.exe.config"):
    if needle not in (ROOT / "tools" / "package_friend_release.py").read_text(encoding="utf-8-sig"):
        raise SystemExit("Missing updater package allowlist entry: " + needle)
for needle in ("UpdaterProject", "TipBotUpdater.exe", "StagedUpdaterOutput"):
    if needle not in (ROOT / "tools" / "deploy_tipbot.ps1").read_text(encoding="utf-8-sig"):
        raise SystemExit("Missing updater deploy contract: " + needle)
print("Single-source version, GitHub stable check, six-hour UI deadline, icon states, updater package/deploy and isolated process contracts: OK")

# Release gate: the bridge facades must be explicit private references and every
# distribution path must carry the complete runtime plus only the public example.
private_references = {
    "System.Net.WebSockets.Client": r"$(WINDIR)\Microsoft.NET\Framework64\v4.0.30319\System.Net.WebSockets.Client.dll",
    "System.Net.WebSockets": r"$(WINDIR)\Microsoft.NET\Framework64\v4.0.30319\System.Net.WebSockets.dll",
    "System.Runtime.Serialization": r"$(WINDIR)\Microsoft.NET\Framework64\v4.0.30319\System.Runtime.Serialization.dll",
    "System.Runtime.Serialization.Formatters": r"$(RestorePackagesPath)\microsoft.netframework.referenceassemblies.net48\1.0.3\build\.NETFramework\v4.8\Facades\System.Runtime.Serialization.Formatters.dll",
    "System.Runtime.Serialization.Json": r"$(RestorePackagesPath)\microsoft.netframework.referenceassemblies.net48\1.0.3\build\.NETFramework\v4.8\Facades\System.Runtime.Serialization.Json.dll",
    "System.Runtime.Serialization.Primitives": r"$(RestorePackagesPath)\microsoft.netframework.referenceassemblies.net48\1.0.3\build\.NETFramework\v4.8\Facades\System.Runtime.Serialization.Primitives.dll",
    "System.Runtime.Serialization.Xml": r"$(RestorePackagesPath)\microsoft.netframework.referenceassemblies.net48\1.0.3\build\.NETFramework\v4.8\Facades\System.Runtime.Serialization.Xml.dll",
}
project_root = ET.parse(ROOT / "src" / "TipBot" / "TipBot.csproj").getroot()
references = project_root.findall(".//Reference")
references_by_name = {reference.get("Include"): reference for reference in references}
if len(references) != len(private_references) or len(references_by_name) != len(references):
    raise SystemExit("TipBot.csproj must contain exactly the seven explicit release-gate references")
for name, hint_path in private_references.items():
    reference = references_by_name.get(name)
    if (reference is None or reference.findtext("Private") != "true"
            or reference.findtext("HintPath") != hint_path):
        raise SystemExit("Missing exact Private=true reference/HintPath: " + name)

release_binaries = (
    "TipBot.dll", "System.Data.SQLite.dll", "e_sqlite3.dll",
    "System.Net.WebSockets.Client.dll", "System.Net.WebSockets.dll", "System.Runtime.Serialization.dll",
    "System.Runtime.Serialization.Formatters.dll", "System.Runtime.Serialization.Json.dll",
    "System.Runtime.Serialization.Primitives.dll", "System.Runtime.Serialization.Xml.dll",
)
package_source = (ROOT / "tools" / "package_friend_release.py").read_text(encoding="utf-8-sig")
package_tree = ast.parse(package_source)
package_files = next(
    ast.literal_eval(node.value) for node in package_tree.body
    if isinstance(node, ast.Assign)
    and any(isinstance(target, ast.Name) and target.id == "PACKAGE_FILES" for target in node.targets)
)
for name in release_binaries:
    source_name = "src/TipBot/bin/x64/Release/net48/" + name
    if package_files.get(source_name) != "bin/" + name:
        raise SystemExit("Friend package is missing exact runtime mapping: " + name)
if package_files.get("config/extension.local.example.json") != "config/extension.local.example.json":
    raise SystemExit("Friend package is missing the public extension config example")

deploy_source = (ROOT / "tools" / "deploy_tipbot.ps1").read_text(encoding="utf-8-sig")
smoke_prepare = (ROOT / "tools" / "prepare_host_loader_smoke.py").read_text(encoding="utf-8-sig")
package_verifier = (ROOT / "src" / "TipBotUpdater" / "PackageVerifier.cs").read_text(encoding="utf-8-sig")
for name in release_binaries:
    for label, text in (("deploy", deploy_source), ("host smoke", smoke_prepare),
                        ("updater verifier", package_verifier)):
        if name not in text:
            raise SystemExit(label + " is missing required runtime payload: " + name)
for name in ("config/settings.json", "config/extension.local.example.json"):
    if '"' + name + '"' not in package_verifier:
        raise SystemExit("Updater verifier is missing required config payload: " + name)
if ("config\\extension.local.example.json" not in deploy_source
        or "extension.local.json" in deploy_source):
    raise SystemExit("Deploy must copy only the public extension example, never real local credentials")
if ('ROOT / "config" / "extension.local.example.json"' not in smoke_prepare
        or 'RUNTIME / "config" / "extension.local.example.json"' not in smoke_prepare):
    raise SystemExit("Host smoke must copy the public extension example")

if import_document.get("meta", {}).get("version") != version_text:
    raise SystemExit("tipbot.sb metadata version is stale; rebuild it from VERSION")
export_sources = {
    "TipBot Code": "TipBotAdapter.cs",
    "TipBot Chat Message": "ChatMessageAction.cs",
    "TipBot Tip Command": "TipCommandAction.cs",
    "TipBot Balance Command": "BalanceCommandAction.cs",
    "TipBot Admin Grant": "AdminGrantAction.cs",
    "TipBot Donation": "DonationAction.cs",
    "TipBot Outbox Retry": "OutboxRetryAction.cs",
    "TipBot Startup": "StartupAction.cs",
    "TipBot Online Backup": "BackupAction.cs",
}
for action in import_document["data"]["actions"]:
    source_name = export_sources[action["name"]]
    embedded = base64.b64decode(action["subActions"][0]["byteCode"], validate=True).decode("utf-8-sig")
    source = (ROOT / "streamerbot" / source_name).read_text(encoding="utf-8-sig")
    if normalized(embedded) != normalized(source):
        raise SystemExit("tipbot.sb embedded C# is stale: " + source_name)
sb_bytes = (ROOT / "streamerbot" / "tipbot.sb").read_bytes()
sb_sidecar = (ROOT / "streamerbot" / "tipbot.sb.sha256").read_text(encoding="ascii")
if sb_sidecar != hashlib.sha256(sb_bytes).hexdigest() + "  tipbot.sb\n":
    raise SystemExit("tipbot.sb checksum sidecar is stale")
print("Release gate: seven Private=true references, ten-DLL/package/deploy/smoke/updater payloads, public example and fresh .sb export: OK")
