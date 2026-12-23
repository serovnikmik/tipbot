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
SOUND_CORE = (ROOT / "src" / "TipBot" / "TipSoundOperations.cs").read_text(encoding="utf-8-sig")
SOUND_STORE = (ROOT / "src" / "TipBot" / "TipSoundStore.cs").read_text(encoding="utf-8-sig")
OVERLAY_HTML = (ROOT / "overlay" / "index.html").read_text(encoding="utf-8-sig")
INTEGRATION = (ROOT / "third_party" / "streamer.bot-donationAlerts" / "integration.cs").read_text(encoding="utf-8-sig")


def require(needle: str, label: str) -> None:
    if needle not in SOURCE:
        raise SystemExit("Missing adapter contract: " + label)


for method in (
    "ProcessChatMessage", "TipCommand", "BalanceCommand", "AdminGrantCommand",
    "BlockTipsCommand", "UnblockTipsCommand", "ProcessDonation", "RetryOutbox", "Startup", "OnlineBackup",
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
    ('InvokeEngine(GetEngine(), "SetUserTipBlocked", request)', "reflection-only per-user tip-block operation"),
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
        or SOURCE.count('CPH.SetArgument("tipBotResponse", "");') != 5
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
    'case "Blocked": wireOutcome = "blocked"; break;',
    'Get(result, "SpentBalance").ToString().ToLowerInvariant()',
):
    if needle not in shared_tip:
        raise SystemExit("Explicit extension result DTO mapping missing: " + needle)
if SOURCE.count("ProcessTip(") < 3:
    raise SystemExit("Both native and extension handlers must call the shared tip path")
blocked_response = SOURCE.split("private static string TipResponseMessage", 1)[1].split(
    "private static string TipFailureMessage", 1)[0]
blocked_return = SOURCE.split(
    'if (outcome == "Paused" || outcome == "NoBalance" || outcome == "Blocked") return true;', 1
)[1].split("// ConsumeTip has committed", 1)[0]
if ('if (outcome == "Blocked") return "ты типать не можешь";' not in blocked_response
        or "DispatchPending" in blocked_return):
    raise SystemExit("Blocked chat/Extension tips must return the exact refusal before any outbox dispatch")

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

ebs_hub = (ROOT / "ebs" / "hub.py").read_text(encoding="utf-8-sig")
extension_frontend = (ROOT / "extension" / "js" / "overlay.js").read_text(encoding="utf-8-sig")
allowed_outcomes = None
for node in ast.walk(ast.parse(ebs_hub)):
    if (isinstance(node, ast.Assign)
            and any(isinstance(target, ast.Name) and target.id == "ALLOWED_OUTCOMES" for target in node.targets)
            and isinstance(node.value, ast.Call) and isinstance(node.value.func, ast.Name)
            and node.value.func.id == "frozenset" and len(node.value.args) == 1):
        allowed_outcomes = ast.literal_eval(node.value.args[0])
        break
expected_outcomes = {"success", "user_not_found", "no_balance", "paused", "blocked", "error"}
if (allowed_outcomes != expected_outcomes
        or "outcome not in ALLOWED_OUTCOMES" not in ebs_hub
        or 'case "blocked": return "You cannot use tips on this channel.";' not in extension_frontend):
    raise SystemExit("EBS must allowlist blocked and the Extension frontend must render its explicit blocked text")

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
    "BlockTipsAction.cs": "BlockTipsCommand",
    "UnblockTipsAction.cs": "UnblockTipsCommand",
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

# Historical one-off patchers stay pinned to their original disposable fixtures.
# The current 11-action/10-wrapper/7-command/5-response contract is enforced on
# the configured updater and tipbot.sb below, without rewriting legacy fixtures.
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
print("Reflection-only trusted extension identity, shared blocked/chat/DTO path, EBS allowlist/frontend text and safe local config: OK")
print("Generic chat action is the sole runtime command dispatcher: OK")
print("Central has zero TipBot/SQLite compile types/references; negative isolation checks: OK")
print("Central explicitly loads native SQLite, managed SQLite, then TipBot; reflection unwraps exceptions: OK")
print("All ten wrappers are minimal one-dispatch actions without LoadFrom/reflection: OK")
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
print("Legacy central patch retains its historical 13-action fixture, nine deterministic actions and eight wrappers: OK")

import_document = decode_sb((ROOT / "streamerbot" / "tipbot.sb").read_bytes())
if (len(import_document["data"]["actions"]) != 11
        or len(import_document["data"]["commands"]) != 0
        or len(wrappers) != 10):
    raise SystemExit("Current import must contain eleven actions, ten wrappers and zero native commands")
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
if native_response_count != 1 or len(RESPONSE_ACTIONS) != 1:
    raise SystemExit("Exactly one generic native TipBot response is required")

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
print("Deterministic .sb has one guarded generic bot/no-fallback type-10 response: OK")
print("Closed-host legacy native-chat patch retains its historical 13-action/3-response disposable fixture: OK")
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
tip_block_core = (ROOT / "src" / "TipBot" / "UserTipBlockOperations.cs").read_text(encoding="utf-8-sig")
settings_core = (ROOT / "src" / "TipBot" / "AdminSettingsOperations.cs").read_text(encoding="utf-8-sig")
user_store_core = (ROOT / "src" / "TipBot" / "Internal" / "UserStore.cs").read_text(encoding="utf-8-sig")
engine_core = (ROOT / "src" / "TipBot" / "TipBotEngine.cs").read_text(encoding="utf-8-sig")
balance_core = (ROOT / "src" / "TipBot" / "BalanceOperations.cs").read_text(encoding="utf-8-sig")
results_core = (ROOT / "src" / "TipBot" / "Results.cs").read_text(encoding="utf-8-sig")
sqlite_core = (ROOT / "src" / "TipBot" / "Internal" / "SqliteDatabase.cs").read_text(encoding="utf-8-sig")
for needle in (
    "CurrentVersion = 8", "CREATE TABLE IF NOT EXISTS app_state", "INSERT OR IGNORE INTO app_state",
    "CREATE TABLE IF NOT EXISTS donations", "free_granted BETWEEN 0 AND 3",
    "tips_paused", "ApplyVersion3", "ApplyVersion5", "ApplyVersion6", "ApplyVersion7", "ApplyVersion8",
    "CREATE INDEX IF NOT EXISTS ix_ledger_user_event_id ON ledger(twitch_user_id, event_type, ledger_id);",
    "INSERT OR IGNORE INTO schema_migrations(version, applied_utc) VALUES (8, $now);",
    "admin_note TEXT NOT NULL DEFAULT ''",
    "ALTER TABLE users ADD COLUMN tip_blocked INTEGER NOT NULL DEFAULT 0 CHECK (tip_blocked IN (0, 1));",
    "INSERT OR IGNORE INTO schema_migrations(version, applied_utc) VALUES (6, $now);",
):
    if needle not in schema:
        raise SystemExit("Missing additive admin pause schema contract: " + needle)

# Schema7 rebuilds only daily_grants so initial grants may use the full Int32
# range. The historical v4 0..3 definition above remains pinned unchanged.
schema_v7 = schema.split("private static void ApplyVersion7", 1)[1].split(
    "private static void ApplyVersion6", 1)[0]
for needle in (
    "CREATE TABLE daily_grants_v7",
    "twitch_user_id TEXT NOT NULL REFERENCES users(twitch_user_id) ON DELETE CASCADE",
    "free_granted INTEGER NOT NULL CHECK (free_granted BETWEEN 0 AND 2147483647)",
    "PRIMARY KEY (twitch_user_id, local_date)",
    "SELECT twitch_user_id, local_date, grant_type, free_granted, created_utc FROM daily_grants;",
    "DROP TABLE daily_grants;", "ALTER TABLE daily_grants_v7 RENAME TO daily_grants;",
    "INSERT OR IGNORE INTO schema_migrations(version, applied_utc) VALUES (7, $now);",
):
    if needle not in schema_v7:
        raise SystemExit("Missing schema7 Int32 daily_grants migration contract: " + needle)
if "if (version < 7) ApplyVersion7(connection, nowUtc);" not in schema:
    raise SystemExit("Schema7 migration must be called for older databases")
schema_v7_order = [schema_v7.find(needle) for needle in (
    "CREATE TABLE daily_grants_v7", "INSERT INTO daily_grants_v7",
    "DROP TABLE daily_grants;", "ALTER TABLE daily_grants_v7 RENAME TO daily_grants;",
)]
if -1 in schema_v7_order or schema_v7_order != sorted(schema_v7_order):
    raise SystemExit("Schema7 must copy daily grants before atomically replacing only that table")
if "if (version < 8) ApplyVersion8(connection, nowUtc);" not in schema:
    raise SystemExit("Schema8 composite ledger index migration must be called for older databases")
for needle in (
    "SELECT MAX(ledger.ledger_id) FROM ledger", "ledger.twitch_user_id = users.twitch_user_id",
    "ledger.event_type = 'tip'", "last_tip_ledger_id IS NULL", "last_tip_ledger_id DESC",
    "users.normalized_display_name", "users.normalized_login", "users.twitch_user_id",
):
    if needle not in user_store_core:
        raise SystemExit("Missing indexed latest-successful-tip user ordering contract: " + needle)
for needle in ("UserStore.FindAll(connection)",):
    if needle not in admin_core or needle not in settings_core:
        raise SystemExit("Snapshot and settings responses must share the canonical ordered user reader")
for needle in (
    "GetAdminPanelSnapshot", "GetTipsPaused", "SetTipsPaused", "AdjustPaidBalance",
    "SetAdminUserNote", "AdminPanelNoteEvent", "MaxAdminUserNoteLength = 1000",
    "AdminPanelAdjustEvent", "_database.Write", "event_type = 'donation' AND paid_delta > 0",
    "ORDER BY ledger.ledger_id DESC", "AdminPaidAdjustmentOutcome.NoBalance",
    "TipBlocked = user.TipBlocked",
):
    if needle not in admin_core:
        raise SystemExit("Missing transactional admin panel core contract: " + needle)
admin_mutation_core = admin_core.split("public void SetTipsPaused", 1)[1]
if "outbox" in admin_mutation_core.lower():
    raise SystemExit("Admin paid/pause operations must not create outbox alerts")
for needle in (
    "public UserTipBlockResult SetUserTipBlocked(UserTipBlockRequest request)",
    "public bool TipBlocked { get; set; }", "Exactly one of TwitchUserId or TargetName is required.",
    "_database.Write", "SqliteDatabase.UserTipBlockEvent", "EventStore.TryGet", "EventStore.Save",
    "UserStore.UpdateTipBlocked", "duplicate.IsDuplicate = true", "TipBlocked = user.TipBlocked",
):
    if needle not in tip_block_core:
        raise SystemExit("Missing transactional/idempotent SetUserTipBlocked contract: " + needle)
for forbidden in ("outbox", "AddLedger", "UpdateBalances", "EnsureUser", "INSERT INTO donations"):
    if forbidden in tip_block_core:
        raise SystemExit("SetUserTipBlocked must not create users, spend balances, or produce ledger/outbox/donation effects")
if "TipOutcome.Paused" not in tip_core or "GetTipsPaused(connection)" not in tip_core:
    raise SystemExit("ConsumeTip must check pause inside the core transaction")
pause_index = tip_core.find("if (GetTipsPaused(connection))")
blocked_index = tip_core.find("if (user.TipBlocked)")
spend_index = tip_core.find("UserStore.UpdateBalances")
if not 0 <= pause_index < blocked_index < spend_index:
    raise SystemExit("ConsumeTip must check global pause before personal blocked state and before spending")
paused_core = tip_core[pause_index:blocked_index]
blocked_core = tip_core[blocked_index:tip_core.find("UserStore.UpdateChatColor", blocked_index)]
for needle in (
    "Outcome = TipOutcome.Blocked", "SpentBalance = BalanceKind.None",
    "FreeBalance = user.FreeBalance", "PaidBalance = user.PaidBalance",
    "EventStore.Save", "return blocked;",
):
    if needle not in blocked_core:
        raise SystemExit("Blocked ConsumeTip result must preserve balances and persist its replay outcome: " + needle)
for branch in (paused_core, blocked_core):
    if any(forbidden in branch for forbidden in (
            "UpdateBalances", "AddLedger", "INSERT INTO outbox", "UpdateChatColor", "ChatColorPalette.Next")):
        raise SystemExit("Paused/blocked ConsumeTip branches must not spend, mutate color, or create ledger/outbox rows")
paused_branch = SOURCE.split('if (outcome == "Paused")', 1)[1].split('if (outcome == "NoBalance")', 1)[0]
if ("приём типов приостановлен." not in paused_branch and "tip.paused" not in paused_branch) or "DispatchPending" in paused_branch:
    raise SystemExit("Paused adapter branch must respond without dispatch or spending")
for needle in (
    "/admin/api/snapshot", "/admin/api/pause", "/admin/api/paid", "/admin/api/avatar",
    "/admin/api/user/note", "TryReadAdminNote", "MaxAdminNoteBodyBytes = 4000",
    "/admin/api/user/tip-block", "ProcessAdminUserTipBlock", "AdminUserTipBlockResponse",
    "_engine.SetUserTipBlocked(new UserTipBlockRequest", "Guid.TryParseExact(requestId, \"D\", out parsedRequestId)",
    "blockedValue == \"1\"", "TipBlocked = result.TipBlocked",
    '[DataMember(Name = "tipBlocked", Order = 8)]', "public bool TipBlocked { get; set; }",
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
    ".tip-block { position: absolute; top: -5px; left: -6px;",
    ".tip-block[aria-pressed=\"true\"]", ".user.tip-blocked .avatar", "filter: grayscale(1)",
    ".user.tip-blocked .nick", ".tip-blocked-badge", "row.classList.toggle('tip-blocked', user.tipBlocked)",
    "tipBlock.setAttribute('aria-pressed', String(user.tipBlocked))", "tipBlock.dataset.userId = id",
    "'Типы заблокированы'", "const tipBlockOverrides = new Map();", "tipBlockOverride.snapshotStartedAtSave",
    "tipBlockOverrides.set(userId, { tipBlocked: canonicalBlocked, snapshotStartedAtSave: currentStartedSequence });",
    "post('/admin/api/user/tip-block', parameters)", "const restoreFocus", "freshButton.focus()",
):
    if needle not in admin_html:
        raise SystemExit("Missing production admin UI contract: " + needle)
tip_block_route = OVERLAY_CORE.split(
    'if (string.Equals(path, "/admin/api/user/tip-block", StringComparison.Ordinal))', 1
)[1].split('if (string.Equals(path, "/admin/api/update/status"', 1)[0]
if ('RequireMethod(context, "POST")' not in tip_block_route
        or "RequireAdminPost(context)" not in tip_block_route
        or "ProcessAdminUserTipBlock(context);" not in tip_block_route):
    raise SystemExit("Tip-block admin endpoint must retain the protected local POST route")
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
    "minmax(0,", "renderDonations",
):
    if needle not in admin_html:
        raise SystemExit("Missing fifth pricing tab/revenue/compact UI contract: " + needle)

# Approved 2.0.11 runtime economy: missing app_state values retain compatible
# defaults, while every ensure/daily/balance/grant path reads current settings.
for needle in (
    'private const string DailyCapKey = "daily_cap";',
    'private const string InitialFreeKey = "initial_free";',
    'private const string InitialPaidKey = "initial_paid";',
    'private const string DailyGrantKey = "daily_grant";',
    "private AdminSettingsInfo GetAdminSettings(SQLiteConnection connection)",
    "StrictAppStateValue(connection, DailyCapKey, _settings.FreeBalanceCap, 1)",
    "DonationPricingValue(connection, PaidTipsPerUnitKey, _settings.PaidTipsPerUnit)",
    "DonationPricingValue(connection, DonationUnitRubKey, _settings.DonationUnitRub)",
    "InitialFree = StrictAppStateValue(connection, InitialFreeKey, Math.Min(3, dailyCap), 0)",
    "InitialPaid = StrictAppStateValue(connection, InitialPaidKey, 3, 0)",
    "DailyGrant = StrictAppStateValue(connection, DailyGrantKey, 1, 0)",
    "if (stored == null) return fallback;", "NumberStyles.None,",
    "CultureInfo.InvariantCulture, out value) || value < minimum",
    "if (result.InitialFree > result.DailyCap)",
):
    if needle not in settings_core:
        raise SystemExit("Missing strict runtime daily_cap/initial/daily_grant fallback contract: " + needle)
settings_request = settings_core.split("public sealed class AdminSettingsRequest", 1)[1].split(
    "public sealed class AdminSettingsInfo", 1)[0]
settings_info = settings_core.split("public sealed class AdminSettingsInfo", 1)[1].split(
    "public sealed class AdminSettingsResult", 1)[0]
settings_result = settings_core.split("public sealed class AdminSettingsResult", 1)[1].split(
    "public sealed partial class TipBotEngine", 1)[0]
if "public int? DailyGrant { get; set; }" not in settings_request:
    raise SystemExit("AdminSettingsRequest.DailyGrant must be nullable for legacy requests")
for section, name in ((settings_info, "AdminSettingsInfo"), (settings_result, "AdminSettingsResult")):
    if "public int DailyGrant { get; set; }" not in section:
        raise SystemExit(name + " must expose the effective DailyGrant")
if ("[DataMember(Order = 9)] public int DailyGrant { get; set; }" not in settings_result
        or "DailyGrant = settings.DailyGrant" not in settings_core):
    raise SystemExit("AdminSettingsResult must expose and populate its trailing Order=9 DailyGrant field")
ensure_core = engine_core.split("private ChatResult EnsureCore", 1)[1].split(
    "private static ChatResult ChatResult", 1)[0]
new_user_core = ensure_core.split("if (user == null)", 1)[1].split(
    "UserStore.UpdateIdentity", 1)[0]
for needle in (
    "settings.InitialFree, settings.InitialPaid, nowUtc, chatColor",
    'InsertDailyGrant(connection, id, localDate, "initial", settings.InitialFree, nowUtc)',
    "settings.InitialFree, settings.InitialPaid, \"initial\", nowUtc",
    "settings.InitialFree, settings.InitialFree, settings.InitialPaid",
):
    if needle not in new_user_core:
        raise SystemExit("EnsureCore must use configured initial values exactly once: " + needle)
if "AdminSettingsInfo settings = GetAdminSettings(connection);" not in ensure_core:
    raise SystemExit("EnsureCore must read all runtime settings inside its transaction")
daily_core = ensure_core.split("if (!isLive)", 1)[1]
for needle in (
    "int granted = user.FreeBalance >= settings.DailyCap",
    ": (int)Math.Min(settings.DailyGrant, settings.DailyCap - user.FreeBalance);",
    'InsertDailyGrant(connection, id, localDate, "daily", granted, nowUtc)',
    "if (granted > 0)", "user.FreeBalance += granted;",
    'EventStore.AddLedger(connection, id, eventType + "-daily", eventKey, granted, 0, "daily", nowUtc)',
    "granted > 0 ? ChatOutcome.DailyGranted : ChatOutcome.DailyCapReached",
):
    if needle not in daily_core:
        raise SystemExit("EnsureCore must clamp the configured grant and record its actual amount: " + needle)
daily_before_positive = daily_core.split("if (granted > 0)", 1)[0]
daily_positive = daily_core.split("if (granted > 0)", 1)[1].split("return ChatResult", 1)[0]
if ('InsertDailyGrant(connection, id, localDate, "daily", granted, nowUtc)' not in daily_before_positive
        or 'eventType + "-daily"' in daily_before_positive
        or "user.FreeBalance += granted;" not in daily_positive
        or 'EventStore.AddLedger(connection, id, eventType + "-daily", eventKey, granted, 0, "daily", nowUtc);'
        not in daily_positive):
    raise SystemExit("EnsureCore must always write the zero/daily_grants marker but write balances/ledger only for positive grants")
if (daily_core.count('InsertDailyGrant(connection, id, localDate, "daily", granted, nowUtc)') != 1
        or daily_core.count('eventType + "-daily"') != 1):
    raise SystemExit("EnsureCore must have exactly one actual daily marker and one positive-only daily ledger path")
if "_settings.FreeBalanceCap" in ensure_core or "user.FreeBalance++;" in ensure_core:
    raise SystemExit("EnsureCore must not bypass runtime settings or hardcode a +1 grant")

# One BEGIN IMMEDIATE transaction dedupes the request before conversion, preflights
# every paid overflow before writes, and records one signed ledger row per user.
set_admin_settings = settings_core.split("public AdminSettingsResult SetAdminSettings", 1)[1].split(
    "private static void ValidateAdminSettings", 1)[0]
for needle in (
    "return _database.Write(connection =>", "AdminSettingsInfo current = GetAdminSettings(connection);",
    "int dailyGrant = request.DailyGrant ?? current.DailyGrant;",
    "EventStore.TryGet(connection, SqliteDatabase.AdminPanelSettingsEvent, requestId, out stored)",
    "return AdminSettingsResult(connection, current, true);",
    "if (request.DailyCap < current.DailyCap)",
    "UserStore.FindWithFreeBalanceAbove(connection, request.DailyCap)",
    "long excess = user.FreeBalance - request.DailyCap;",
    "if (user.PaidBalance > long.MaxValue - excess)",
    'throw new OverflowException("Paid balance overflow during daily cap conversion.")',
    "SetAppStateValue(connection, PaidTipsPerUnitKey, request.PaidTipsPerUnit, nowUtc);",
    "SetAppStateValue(connection, DonationUnitRubKey, request.DonationUnitRub, nowUtc);",
    "SetAppStateValue(connection, DailyCapKey, request.DailyCap, nowUtc);",
    "SetAppStateValue(connection, InitialFreeKey, request.InitialFree, nowUtc);",
    "SetAppStateValue(connection, InitialPaidKey, request.InitialPaid, nowUtc);",
    "SetAppStateValue(connection, DailyGrantKey, dailyGrant, nowUtc);",
    "DailyGrant = dailyGrant",
    "user.FreeBalance = request.DailyCap;", "user.PaidBalance += excess;",
    "UserStore.UpdateBalances(connection, user.TwitchUserId, user.FreeBalance, user.PaidBalance, nowUtc);",
    'requestId + ":" + user.TwitchUserId, -excess, excess, "daily-cap-decrease", nowUtc',
    "EventStore.Save(connection, SqliteDatabase.AdminPanelSettingsEvent, requestId, result, nowUtc);",
):
    if needle not in set_admin_settings:
        raise SystemExit("Missing atomic SetAdminSettings conversion/dedupe contract: " + needle)
settings_order = [set_admin_settings.find(needle) for needle in (
    "EventStore.TryGet(connection, SqliteDatabase.AdminPanelSettingsEvent",
    "UserStore.FindWithFreeBalanceAbove(connection, request.DailyCap)",
    "if (user.PaidBalance > long.MaxValue - excess)",
    "SetAppStateValue(connection, PaidTipsPerUnitKey",
    "UserStore.UpdateBalances(connection, user.TwitchUserId",
    "EventStore.AddLedger(connection, user.TwitchUserId",
    "EventStore.Save(connection, SqliteDatabase.AdminPanelSettingsEvent",
)]
if -1 in settings_order or settings_order != sorted(settings_order):
    raise SystemExit("SetAdminSettings must dedupe/preflight before writes and save its event after conversion")
if set_admin_settings.count("_database.Write") != 1 or "outbox" in settings_core.lower():
    raise SystemExit("SetAdminSettings must use one transaction and never create outbox rows")
for needle in (
    'internal const string AdminPanelSettingsEvent = "admin-panel-settings";',
    'Execute(connection, "BEGIN IMMEDIATE;")', "T result = action(connection);",
    'Execute(connection, "COMMIT;")', 'if (!committed) Execute(connection, "ROLLBACK;")',
):
    if needle not in sqlite_core:
        raise SystemExit("Settings overflow/failure rollback requires the existing write transaction: " + needle)
for needle in (
    "if (request.DailyCap <= 0)", "if (request.InitialFree < 0)",
    "if (request.InitialPaid < 0)", "if (request.DailyGrant < 0)",
    "if (request.InitialFree > request.DailyCap)",
):
    if needle not in settings_core:
        raise SystemExit("Admin settings validation must remain fail-closed: " + needle)

# The new protected endpoint returns canonical settings plus converted users;
# the legacy pricing endpoint remains independent and cannot reset the economy.
settings_route = OVERLAY_CORE.split(
    'if (string.Equals(path, "/admin/api/settings", StringComparison.Ordinal))', 1
)[1].split('if (string.Equals(path, "/admin/api/donation-rate"', 1)[0]
legacy_rate_route = OVERLAY_CORE.split(
    'if (string.Equals(path, "/admin/api/donation-rate", StringComparison.Ordinal))', 1
)[1].split('if (string.Equals(path, "/admin/api/donation/test"', 1)[0]
for route, name in ((settings_route, "settings"), (legacy_rate_route, "legacy donation-rate")):
    for needle in ('RequireMethod(context, "POST")', "RequireAdminPost(context)"):
        if needle not in route:
            raise SystemExit("Protected POST route missing for " + name + ": " + needle)
if "ProcessAdminSettings(context);" not in settings_route or "ProcessAdminDonationRate(context);" not in legacy_rate_route:
    raise SystemExit("Settings and legacy donation-rate routes must retain their distinct handlers")
process_settings = OVERLAY_CORE.split("private void ProcessAdminSettings", 1)[1].split(
    "private static bool TryStrictSetting", 1)[0]
for needle in (
    'Guid.TryParseExact(context.Request.QueryString["requestId"], "D", out requestId)',
    'TryStrictSetting(context.Request.QueryString["paidTipsPerUnit"], 1, out paidTipsPerUnit)',
    'TryStrictSetting(context.Request.QueryString["donationUnitRub"], 1, out donationUnitRub)',
    'TryStrictSetting(context.Request.QueryString["dailyCap"], 1, out dailyCap)',
    'TryStrictSetting(context.Request.QueryString["initialFree"], 0, out initialFree)',
    'TryStrictSetting(context.Request.QueryString["initialPaid"], 0, out initialPaid)',
    'TryOptionalStrictSetting(context.Request.QueryString["dailyGrant"], 0, out dailyGrant)',
    "int? dailyGrant;", "|| initialFree > dailyCap", "result = _engine.SetAdminSettings(new AdminSettingsRequest",
    'RequestId = requestId.ToString("D")', "DailyCap = dailyCap", "InitialFree = initialFree",
    "InitialPaid = initialPaid", "DailyGrant = dailyGrant", "catch (OverflowException)",
    "WriteAdminError(context.Response, 409,",
    "WriteAdminJson(context.Response, CreateAdminSettingsResponse(result), 200);",
):
    if needle not in process_settings:
        raise SystemExit("Strict /admin/api/settings request/canonical-response/overflow contract missing: " + needle)
if "int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out parsed) && parsed >= minimum" not in OVERLAY_CORE:
    raise SystemExit("Admin settings HTTP values must be canonical Int32 decimal strings")
optional_setting = OVERLAY_CORE.split("private static bool TryOptionalStrictSetting", 1)[1].split(
    "private AdminSettingsResponse CreateAdminSettingsResponse", 1)[0]
for needle in ("parsed = null;", "if (value == null) return true;",
               "if (!TryStrictSetting(value, minimum, out parsedValue)) return false;", "parsed = parsedValue;"):
    if needle not in optional_setting:
        raise SystemExit("Missing dailyGrant must remain null while present values stay strict: " + needle)
legacy_rate_handler = OVERLAY_CORE.split("private void ProcessAdminDonationRate", 1)[1].split(
    "private void ProcessAdminDonationTest", 1)[0]
if ("_engine.SetDonationPricing(paidTipsPerUnit, donationUnitRub);" not in legacy_rate_handler
        or "SetAdminSettings" in legacy_rate_handler or "DailyCap" in legacy_rate_handler
        or "DailyGrant" in legacy_rate_handler):
    raise SystemExit("Legacy donation-rate must update only pricing without resetting daily economy")
for needle in (
    '[DataMember(Name = "dailyCap", Order = 5)]', '[DataMember(Name = "initialFree", Order = 6)]',
    '[DataMember(Name = "initialPaid", Order = 7)]', '[DataMember(Name = "users", Order = 8)]',
    '[DataMember(Name = "dailyGrant", Order = 9)]', "DailyGrant = result.DailyGrant",
    "Duplicate = result.IsDuplicate", "FreeBalance = user.FreeBalance.ToString(CultureInfo.InvariantCulture)",
    "PaidBalance = user.PaidBalance.ToString(CultureInfo.InvariantCulture)",
):
    if needle not in OVERLAY_CORE:
        raise SystemExit("Admin settings DTO must expose canonical settings and current user balances: " + needle)

# DailyCap is additive/trailing in core results and is refreshed even for missing
# users and duplicate/unknown admin grants, so adapters never need a literal /3.
for needle in (
    "public int DailyCap { get; set; }", "public int InitialFree { get; set; }",
    "public int InitialPaid { get; set; }", "public int DailyGrant { get; set; }",
    "AdminSettingsInfo settings = GetAdminSettings(connection);",
    "DailyCap = settings.DailyCap", "InitialFree = settings.InitialFree", "InitialPaid = settings.InitialPaid",
    "DailyGrant = settings.DailyGrant",
):
    if needle not in admin_core:
        raise SystemExit("Admin snapshot must include runtime dailyCap and initial settings: " + needle)
for needle in (
    '[DataMember(Name = "dailyCap", Order = 9)]', '[DataMember(Name = "dailyGrant", Order = 13)]',
    "DailyCap = snapshot.DailyCap", "DailyGrant = snapshot.DailyGrant",
    "InitialFree = snapshot.InitialFree", "InitialPaid = snapshot.InitialPaid",
):
    if needle not in OVERLAY_CORE:
        raise SystemExit("Admin snapshot HTTP DTO must expose dailyCap/initial settings: " + needle)
balance_result = results_core.split("public sealed class BalanceResult", 1)[1].split(
    "[DataContract]", 1)[0]
admin_grant_result = results_core.split("public sealed class AdminGrantResult", 1)[1].split(
    "public sealed class DonationResult", 1)[0]
if (balance_result.rfind("public int DailyCap { get; set; }") < balance_result.rfind("public long PaidBalance")
        or "[DataMember(Order = 8)] public int DailyCap { get; set; }" not in admin_grant_result
        or admin_grant_result.rfind("DailyCap") < admin_grant_result.rfind("PaidBalance")):
    raise SystemExit("BalanceResult/AdminGrantResult must retain trailing DailyCap fields")
for needle in (
    "int dailyCap = GetAdminSettings(connection).DailyCap;",
    "new BalanceResult { Exists = false, TwitchUserId = id, DailyCap = dailyCap }",
    "DailyCap = dailyCap",
):
    if needle not in balance_core:
        raise SystemExit("GetBalances must return the current cap for known and missing users: " + needle)
for needle in (
    "int dailyCap = GetAdminSettings(connection).DailyCap;", "duplicate.DailyCap = dailyCap;",
    "result.DailyCap = dailyCap;",
):
    if needle not in ADMIN_CORE:
        raise SystemExit("AdminGrant must return the current cap for success/duplicate/unknown outcomes: " + needle)
if not 0 <= ADMIN_CORE.find("result.DailyCap = dailyCap;") < ADMIN_CORE.find(
        "EventStore.Save(connection, SqliteDatabase.AdminGrantEvent"):
    raise SystemExit("AdminGrant must attach the current cap before saving every nonduplicate result")
balance_command = SOURCE.split("public bool BalanceCommand()", 1)[1].split(
    "public bool AdminGrantCommand()", 1)[0]
for method, result_name in ((balance_command, "balance"), (admin_method, "result")):
    if '((int)Get(' + result_name + ', "DailyCap")).ToString(CultureInfo.InvariantCulture)' not in method:
        raise SystemExit("Adapter balance/grant response must use the returned dynamic DailyCap")
    if re.search(r'"/\s*3"', method):
        raise SystemExit("Adapter balance/grant response must not hardcode /3")

# Settings UI keeps all six values editable without snapshot clobbering, retries
# one safe request, confirms destructive conversion, and rejects stale snapshots.
if ('data-page="settings"><span class="icon">⚙</span>Настройки' not in admin_html
        or "<h2>Настройки</h2>" not in admin_html):
    raise SystemExit("Admin fifth tab and page must be named Настройки")
settings_fields = ast.literal_eval(admin_html.split("const settingsInputIds = ", 1)[1].split(";", 1)[0])
if settings_fields != ["paidTipsPerUnit", "donationUnitRub", "dailyCap", "dailyGrant", "initialFree", "initialPaid"]:
    raise SystemExit("Admin settings must contain exactly the six approved fields in canonical order")
for field in settings_fields:
    if 'id="' + field + '"' not in admin_html or field + ": String(settings." + field + ")" not in admin_html:
        raise SystemExit("Admin settings input/payload missing approved field: " + field)
for needle in (
    'for="dailyGrant"', 'id="dailyGrant" type="number" min="0" max="2147483647" step="1"',
    'inputmode="numeric" value="1" required', "dailyGrant: 1,",
    "state.dailyGrant = Number(data.dailyGrant);",
):
    if needle not in admin_html:
        raise SystemExit("Admin dailyGrant input/default/canonical state contract missing: " + needle)
render_settings = admin_html.split("function renderSettings", 1)[1].split("function renderAll", 1)[0]
for needle in (
    "if (forceValues || (!settingsDirty && !settingsPending))",
    "inputs.forEach(input => { input.disabled = settingsPending || !state.loaded; });",
    "document.getElementById('saveRate').disabled = settingsPending || !state.loaded;",
):
    if needle not in render_settings:
        raise SystemExit("Settings dirty/pending inputs must not be overwritten or double-submitted: " + needle)
for needle in (
    "settings-v2-card settings-donations", "settings-v2-card settings-daily", "settings-v2-card settings-new",
    "Типы за донат", "Ежедневное пополнение", "Новый пользователь",
    "settings-v2-formula", "settings-v2-example", "settings-v2-save", "settingsDirtyBadge",
    "function updateSettingsPreview()", "Math.floor(120 / unit) * paid", "Math.min(cap, start + grant)",
    "settingsDirtyBadge').classList.toggle('visible', settingsDirty)", "updateSettingsPreview();",
):
    if needle not in admin_html:
        raise SystemExit("Settings card/formula/preview UI contract missing: " + needle)
for needle in (
    "let settingsPending = false;", "let settingsDirty = false;",
    "settingsInputIds.forEach(id => document.getElementById(id).addEventListener('input', () => {",
    "settingsDirty = true;\n  updateSettingsPreview();", "}));",
):
    if needle not in admin_html:
        raise SystemExit("Settings dirty/pending state contract missing: " + needle)
send_settings = admin_html.split("async function sendSettings", 1)[1].split(
    "async function saveSettings", 1)[0]
for needle in (
    "const parameters = new URLSearchParams({", "requestId,", "for (let attempt = 0; attempt < 2; attempt++)",
    "return await post('/admin/api/settings', parameters);", "const retryable = !error.status || error.status >= 500;",
    "if (attempt || !retryable) throw error;", "setTimeout(resolve, 350)",
):
    if needle not in send_settings:
        raise SystemExit("Settings save must retry only transient failures with the same request/payload: " + needle)
if not 0 <= send_settings.find("const parameters = new URLSearchParams({") < send_settings.find(
        "for (let attempt = 0; attempt < 2; attempt++)"):
    raise SystemExit("Settings retry must construct its requestId and all six values only once")
save_settings = admin_html.split("async function saveSettings", 1)[1].split(
    "document.getElementById('rateForm')", 1)[0]
for needle in (
    "if (settingsPending || !state.loaded) return;", "readSettingsInput('dailyCap', 1)",
    "readSettingsInput('dailyGrant', 0)", "if (dailyGrant === null)",
    "readSettingsInput('initialFree', 0)", "readSettingsInput('initialPaid', 0)",
    "if (initialFree > dailyCap)", "const affectedUsers = dailyCap < state.dailyCap ? state.users.filter",
    "BigInt(user.freeBalance) > BigInt(dailyCap)", "if (affectedUsers.length && !confirm(",
    "излишек перенесён в дополнительные типы", "const requestId = crypto.randomUUID();",
    "const settings = { paidTipsPerUnit, donationUnitRub, dailyCap, dailyGrant, initialFree, initialPaid };",
    "settingsDirty = true;", "settingsPending = true;", "const data = await sendSettings(settings, requestId);",
    "settingsSaveSequenceBarrier = currentStartedSequence;", "applyCanonicalSettings(data);",
    "state.users = data.users.map(user => normalizeUser(user));", "settingsDirty = false;",
    "settingsPending = false;",
):
    if needle not in save_settings:
        raise SystemExit("Settings validation/confirmation/canonical-save contract missing: " + needle)
if not 0 <= save_settings.find("settingsSaveSequenceBarrier = currentStartedSequence;") < save_settings.find(
        "state.users = data.users.map(user => normalizeUser(user));"):
    raise SystemExit("Successful settings save must establish its stale-snapshot barrier before rendering canonical users")
load_snapshot = admin_html.split("async function loadSnapshot()", 1)[1].split(
    "async function togglePause", 1)[0]
if ("let settingsSaveSequenceBarrier = 0;" not in admin_html
        or "if (snapshotRequestId <= settingsSaveSequenceBarrier) return;" not in load_snapshot
        or not 0 <= load_snapshot.find("if (snapshotRequestId <= settingsSaveSequenceBarrier) return;")
        < load_snapshot.find("applyCanonicalSettings(data);")):
    raise SystemExit("settingsSaveSequenceBarrier must reject every stale in-flight snapshot before state mutation")
normalize_user = admin_html.split("function normalizeUser", 1)[1].split("function renderPause", 1)[0]
for needle in (
    "const paidOverrides = new Map();", "const paidOverride = paidOverrides.get(id);",
    "snapshotRequestId > paidOverride.snapshotStartedAtSave", "paidOverrides.delete(id);",
    "freeBalance = paidOverride.freeBalance;", "paidBalance = paidOverride.paidBalance;",
    "paidOverrides.set(userId, {", "freeBalance: String(data.user.freeBalance)",
    "paidBalance: String(data.user.paidBalance)", "snapshotStartedAtSave: currentStartedSequence",
):
    if needle not in admin_html and needle not in normalize_user:
        raise SystemExit("paidOverrides must preserve canonical paid/free balances across stale snapshots: " + needle)
if ("if (daily) display.append(element('span', '', '/' + state.dailyCap));" not in admin_html
        or "element('span', '', '/3')" in admin_html):
    raise SystemExit("Admin user rows must use state.dailyCap as their dynamic denominator")
print("Admin v7 notes/pause/tip_blocked, transactional SetUserTipBlocked, blocked no-spend/no-outbox, protected DTO/API and lock/override/focus UI contracts: OK")
print("Runtime paid/note idempotency, donation journal/test stats, pricing, RUB revenue and lazy avatar contracts: OK")
print("Schema7 Int32 grants, daily_grant default/nullable preservation, clamped actual grants/zero markers and trailing result/snapshot/API DailyGrant: OK")
print("Atomic deduped cap conversion with per-user ledger, overflow rollback/no outbox, protected settings+legacy APIs and dynamic adapter/UI: OK")

# Approved 2.0.12 recent-tip status projection: every tip ledger row survives a
# missing outbox row, and its event key determines the read-only queue status.
recent_tip_query = admin_core.split(
    "SELECT users.display_name, ledger.created_utc, COALESCE(outbox.status, '') FROM ledger", 1
)[1].split('using (SQLiteCommand command = SqliteDatabase.Command(connection, @"\nSELECT donation_id', 1)[0]
for needle in (
    "INNER JOIN users ON users.twitch_user_id = ledger.twitch_user_id",
    "LEFT JOIN outbox ON outbox.source_event_type = 'tip' AND outbox.source_event_key = ledger.event_key",
    "WHERE ledger.event_type = 'tip'", "ORDER BY ledger.ledger_id DESC LIMIT $limit;",
    "snapshot.RecentTips.Add(new AdminRecentTip", "OutboxStatus = reader.GetString(2)",
):
    if needle not in recent_tip_query:
        raise SystemExit("Recent tips must LEFT JOIN outbox by tip event key and project COALESCE status: " + needle)
admin_recent_tip = admin_core.split("public sealed class AdminRecentTip", 1)[1].split(
    "public sealed class AdminDonationEntry", 1)[0]
if ("public string OutboxStatus { get; set; }" not in admin_recent_tip
        or admin_recent_tip.find("OutboxStatus") < admin_recent_tip.find("CreatedUtc")):
    raise SystemExit("AdminRecentTip.OutboxStatus must trail display name and timestamp")
admin_recent_response = OVERLAY_CORE.split("public sealed class AdminRecentResponse", 1)[1].split(
    "public sealed class AdminDonationResponse", 1)[0]
for needle in (
    '[DataMember(Name = "displayName", Order = 1)]', '[DataMember(Name = "createdUtc", Order = 2)]',
    '[DataMember(Name = "status", Order = 3)]', "public string Status { get; set; }",
):
    if needle not in admin_recent_response:
        raise SystemExit("Recent-tip HTTP response must expose trailing Order=3 status: " + needle)
if (admin_recent_response.find("Status") < admin_recent_response.find("CreatedUtc")
        or "Status = tip.OutboxStatus" not in OVERLAY_CORE):
    raise SystemExit("Recent-tip snapshot mapping must populate trailing status from OutboxStatus")

# Tips are a compact responsive read-only view. Known states have short Russian
# labels; empty and unknown values use the same safe missing-state fallback.
recent_status_labels = admin_html.split("const recentStatusLabels = {", 1)[1].split("};", 1)[0]
for needle in (
    "pending: 'Очередь'", "claimed: 'Очередь'", "acknowledged: 'Готово'",
    "dead: 'Ошибка'", "missing: '—'",
):
    if needle not in recent_status_labels:
        raise SystemExit("Recent-tip short Russian status label missing: " + needle)
render_recent = admin_html.split("function renderRecent()", 1)[1].split("function renderDonations()", 1)[0]
for needle in (
    "Object.prototype.hasOwnProperty.call(recentStatusLabels, item.status) ? item.status : 'missing'",
    "element('div', 'queue-name', String(item.displayName))",
    "element('span', 'queue-status ' + status, recentStatusLabels[status])",
    "element('time', 'queue-time', time)", "container.textContent = '';",
):
    if needle not in render_recent:
        raise SystemExit("Recent-tip safe text/status fallback rendering contract missing: " + needle)
if any(forbidden in render_recent for forbidden in ("addEventListener", "fetch(", "post(", "<button", "<input")):
    raise SystemExit("Recent-tip renderer must remain read-only and must not mutate the queue")
recent_section = admin_html.split('<section class="page" id="recent">', 1)[1].split(
    '<section class="page" id="donations">', 1)[0]
if re.search(r"<(?:button|input|select|textarea)\b|contenteditable", recent_section, re.I):
    raise SystemExit("Recent Tips section must not contain editable or queue-mutating controls")
for needle in (
    ".queue-item { display: grid; grid-template-columns: minmax(0, 1fr) auto auto;",
    ".queue-item > * { min-width: 0; }", ".queue-name { overflow: hidden;",
    "text-overflow: ellipsis;", ".queue-status { display: inline-block;",
    "@media (max-width: 600px)", ".queue-item { gap: 8px; padding: 12px 10px; }",
):
    if needle not in admin_html:
        raise SystemExit("Recent-tip responsive three-column grid/compact mobile CSS missing: " + needle)
print("Recent50 tip LEFT JOIN/COALESCE event-key status, trailing response DTO, five Russian labels and responsive read-only UI: OK")

# Absolute paid/daily values extend the existing transactional operations without
# changing their legacy delta paths or creating a second event/outbox mechanism.
paid_adjust_absolute = admin_core.split("public AdminPaidAdjustmentResult AdjustPaidBalance", 1)[1].split(
    "private static AdminPaidAdjustmentResult AdjustmentResult", 1)[0]
for needle in (
    "request.Value.HasValue", "request.Value.Value < 0", "Specify either Delta or Value, not both.",
    "long delta = request.Value.HasValue ? request.Value.Value - user.PaidBalance : request.Delta;",
    "if (delta != 0)", "user.PaidBalance += delta;", "0, delta, SqliteDatabase.AdminPanelAdjustEvent, nowUtc);",
):
    if needle not in paid_adjust_absolute:
        raise SystemExit("Paid absolute Int64 value/delta/no-op ledger contract missing: " + needle)
process_paid_absolute = OVERLAY_CORE.split("private void ProcessAdminPaid", 1)[1].split(
    "private void ProcessAdminDaily", 1)[0]
for needle in (
    'context.Request.QueryString["value"]', "hasDelta == hasValue",
    "long.TryParse(absoluteValue, NumberStyles.None, CultureInfo.InvariantCulture, out parsedValue)",
    "Value = hasValue ? parsedValue : (long?)null",
):
    if needle not in process_paid_absolute:
        raise SystemExit("Paid absolute-value HTTP validation contract missing: " + needle)

# Approved 2.0.13 admin daily +/-1: one deduped transaction adjusts only the
# existing user's free balance, bounded by zero and the current runtime cap.
daily_request = admin_core.split("public sealed class AdminDailyAdjustmentRequest", 1)[1].split(
    "public sealed class AdminUserNoteRequest", 1)[0]
for needle in (
    "public string RequestId { get; set; }", "public string TwitchUserId { get; set; }",
    "public int Delta { get; set; }", "public long? Value { get; set; }",
):
    if needle not in daily_request:
        raise SystemExit("Admin daily request must contain requestId, numeric user ID and delta: " + needle)
daily_result = admin_core.split("public sealed class AdminDailyAdjustmentResult", 1)[1].split(
    "public enum AdminDailyAdjustmentOutcome", 1)[0]
for needle in (
    "[DataMember(Order = 1)] public AdminDailyAdjustmentOutcome Outcome { get; set; }",
    "[DataMember(Order = 2)] public bool IsDuplicate { get; set; }",
    "[DataMember(Order = 3)] public string TwitchUserId { get; set; }",
    "[DataMember(Order = 4)] public string Login { get; set; }",
    "[DataMember(Order = 5)] public string TargetDisplayName { get; set; }",
    "[DataMember(Order = 6)] public long FreeBalance { get; set; }",
    "[DataMember(Order = 7)] public long PaidBalance { get; set; }",
    "[DataMember(Order = 8)] public string Note { get; set; }",
    "[DataMember(Order = 9)] public bool TipBlocked { get; set; }",
):
    if needle not in daily_result:
        raise SystemExit("Admin daily result must retain the complete canonical user: " + needle)
daily_outcomes = admin_core.split("public enum AdminDailyAdjustmentOutcome", 1)[1].split(
    "public sealed partial class TipBotEngine", 1)[0]
for needle in ("Success", "UnknownUser", "NoBalance", "CapReached"):
    if needle not in daily_outcomes:
        raise SystemExit("Admin daily outcome missing: " + needle)

daily_adjust = admin_core.split("public AdminDailyAdjustmentResult AdjustDailyBalance", 1)[1].split(
    "private static AdminDailyAdjustmentResult DailyAdjustmentResult", 1)[0]
for needle in (
    "Guard.Required(request.RequestId, \"RequestId\")",
    "Guid.TryParseExact(requestId, \"D\", out parsedRequestId)",
    "requestId = parsedRequestId.ToString(\"D\")",
    "Guard.TwitchId(request.TwitchUserId)",
    "if (c < '0' || c > '9')",
    "if (request.Delta != 1 && request.Delta != -1)", "request.Value.HasValue",
    "if (request.Value.Value < 0)", "Specify either Delta or Value, not both.",
    "return _database.Write(connection =>",
    "EventStore.TryGet(connection, SqliteDatabase.AdminPanelDailyEvent, requestId, out duplicate)",
    "duplicate.IsDuplicate = true;", "return duplicate;",
    "UserStore.FindById(connection, userId)",
    "Outcome = AdminDailyAdjustmentOutcome.UnknownUser",
    "else if (!request.Value.HasValue && request.Delta < 0 && user.FreeBalance == 0)",
    "DailyAdjustmentResult(AdminDailyAdjustmentOutcome.NoBalance, user)",
    "request.Value.Value > GetAdminSettings(connection).DailyCap",
    "!request.Value.HasValue && request.Delta > 0 && user.FreeBalance >= GetAdminSettings(connection).DailyCap",
    "DailyAdjustmentResult(AdminDailyAdjustmentOutcome.CapReached, user)",
    "long delta = request.Value.HasValue ? request.Value.Value - user.FreeBalance : request.Delta;",
    "if (delta != 0)", "user.FreeBalance += delta;",
    "UserStore.UpdateBalances(connection, userId, user.FreeBalance, user.PaidBalance, nowUtc);",
    "EventStore.AddLedger(connection, userId, SqliteDatabase.AdminPanelDailyEvent, requestId,",
    "delta, 0, SqliteDatabase.AdminPanelDailyEvent, nowUtc);",
    "DailyAdjustmentResult(AdminDailyAdjustmentOutcome.Success, user)",
    "EventStore.Save(connection, SqliteDatabase.AdminPanelDailyEvent, requestId, result, nowUtc);",
):
    if needle not in daily_adjust:
        raise SystemExit("Transactional daily delta/zero/runtime-cap/ledger contract missing: " + needle)
if daily_adjust.count("_database.Write") != 1 or daily_adjust.count("EventStore.Save(") != 1:
    raise SystemExit("AdjustDailyBalance must use exactly one write transaction and one processed-event save path")
daily_order = [daily_adjust.find(needle) for needle in (
    "EventStore.TryGet(connection, SqliteDatabase.AdminPanelDailyEvent",
    "UserStore.FindById(connection, userId)",
    "else if (!request.Value.HasValue && request.Delta < 0 && user.FreeBalance == 0)",
    "GetAdminSettings(connection).DailyCap",
    "user.FreeBalance += delta;",
    "EventStore.AddLedger(connection, userId, SqliteDatabase.AdminPanelDailyEvent",
    "EventStore.Save(connection, SqliteDatabase.AdminPanelDailyEvent",
)]
if -1 in daily_order or daily_order != sorted(daily_order):
    raise SystemExit("Daily adjustment must dedupe before lookup/writes and save its outcome after the signed ledger")
if daily_adjust.find("return duplicate;") > daily_adjust.find("UserStore.FindById(connection, userId)"):
    raise SystemExit("Duplicate daily requests must return before user lookup or any mutation")
for forbidden in ("outbox", "INSERT INTO donations", "MarkDonationTest", "credited_paid"):
    if forbidden in daily_adjust:
        raise SystemExit("Daily adjustment must not create outbox or donation-stat side effects: " + forbidden)
daily_projection = admin_core.split("private static AdminDailyAdjustmentResult DailyAdjustmentResult", 1)[1].split(
    "private static string ReadDonationRevenue", 1)[0]
for needle in (
    "TwitchUserId = user.TwitchUserId", "Login = user.Login",
    "TargetDisplayName = user.DisplayName", "FreeBalance = user.FreeBalance",
    "PaidBalance = user.PaidBalance", "Note = user.Note", "TipBlocked = user.TipBlocked",
):
    if needle not in daily_projection:
        raise SystemExit("Daily result projection must return canonical identity/balances/note/block: " + needle)
if 'internal const string AdminPanelDailyEvent = "admin-panel-daily";' not in sqlite_core:
    raise SystemExit("Daily adjustment must use the dedicated admin-panel-daily event/ledger type")

# The protected endpoint rejects malformed input and exposes stable 400/404/409
# errors; success and duplicates return the same complete AdminUserResponse DTO.
daily_route = OVERLAY_CORE.split(
    'if (string.Equals(path, "/admin/api/daily", StringComparison.Ordinal))', 1
)[1].split('if (string.Equals(path, "/admin/api/user/note"', 1)[0]
for needle in ('RequireMethod(context, "POST")', "RequireAdminPost(context)", "ProcessAdminDaily(context);"):
    if needle not in daily_route:
        raise SystemExit("Protected /admin/api/daily POST route missing: " + needle)
process_daily = OVERLAY_CORE.split("private void ProcessAdminDaily", 1)[1].split(
    "private void ProcessAdminUserNote", 1)[0]
for needle in (
    'context.Request.QueryString["userId"]', 'context.Request.QueryString["delta"]',
    'context.Request.QueryString["requestId"]', "ValidTwitchId(userId)",
    'string.Equals(deltaValue, "1", StringComparison.Ordinal)',
    'string.Equals(deltaValue, "-1", StringComparison.Ordinal)',
    'Guid.TryParseExact(requestId, "D", out parsedRequestId)',
    'context.Request.QueryString["value"]',
    "long.TryParse(absoluteValue, NumberStyles.None, CultureInfo.InvariantCulture, out parsedValue)",
    "hasDelta == hasValue", "hasValue ? parsedValue : (long?)null",
    "_engine.AdjustDailyBalance(new AdminDailyAdjustmentRequest",
    "TwitchUserId = userId", 'Delta = hasDelta ? (deltaValue == "1" ? 1 : -1) : 0',
    'RequestId = parsedRequestId.ToString("D")',
    "AdminDailyAdjustmentOutcome.UnknownUser", 'WriteAdminError(context.Response, 404, "Unknown Twitch user.")',
    "AdminDailyAdjustmentOutcome.NoBalance", 'WriteAdminError(context.Response, 409, "Daily balance is already zero.")',
    "AdminDailyAdjustmentOutcome.CapReached",
    'WriteAdminError(context.Response, 409, "Daily balance has reached the current cap.")',
    "new AdminDailyResponse", "Ok = true", "Duplicate = result.IsDuplicate", "User = new AdminUserResponse",
    "TwitchUserId = result.TwitchUserId", "Login = result.Login", "DisplayName = result.TargetDisplayName",
    "FreeBalance = result.FreeBalance.ToString(CultureInfo.InvariantCulture)",
    "PaidBalance = result.PaidBalance.ToString(CultureInfo.InvariantCulture)",
    "Note = result.Note", "TipBlocked = result.TipBlocked", "AvatarUrl = AdminAvatarUrl(result.TwitchUserId)",
):
    if needle not in process_daily:
        raise SystemExit("/admin/api/daily validation/error/canonical-user contract missing: " + needle)
daily_response = OVERLAY_CORE.split("public sealed class AdminDailyResponse", 1)[1].split(
    "public sealed class AdminUserNoteResponse", 1)[0]
for needle in (
    '[DataMember(Name = "ok", Order = 1)]', '[DataMember(Name = "duplicate", Order = 2)]',
    '[DataMember(Name = "user", Order = 3)]', "public AdminUserResponse User { get; set; }",
):
    if needle not in daily_response:
        raise SystemExit("AdminDailyResponse must expose ok/duplicate/full user in stable order: " + needle)

# The daily stepper uses BigInt-safe zero/cap guards and the shared per-user
# pending lock. It retries only transient failures with the original requestId,
# then installs a bounded paidOverrides balance override from the canonical DTO.
daily_cap_guard = admin_html.split("function isAtDailyCap", 1)[1].split("function toast", 1)[0]
if "BigInt(String(value)) >= BigInt(String(state.dailyCap))" not in daily_cap_guard:
    raise SystemExit("Daily plus control must compare arbitrary-size balances with the runtime cap using BigInt")
daily_row = admin_html.split("function createUserRow", 1)[1].split("function renderUsers", 1)[0]
balance_editor = admin_html.split("const maxPaidBalance = 9223372036854775807n;", 1)[1].split("function createUserRow", 1)[0]
for needle in (
    "const daily = createBalanceStepper(user, 'daily');", "const stepper = createBalanceStepper(user, 'paid');",
):
    if needle not in daily_row:
        raise SystemExit("Users must create daily and paid inputs through the shared balance editor: " + needle)
for needle in (
    "const pending = pendingUsers.has(id);", "minus.disabled = pending || isZero(raw);",
    "plus.disabled = pending || (daily ? isAtDailyCap(raw) : BigInt(raw) === maxPaidBalance);",
    "input.inputMode = 'numeric';", "input.maxLength = 19;", "input.readOnly = true;",
    "input.value = daily ? raw : formatAmount(raw);", "if (event.data && /\\D/.test(event.data)) event.preventDefault();",
    "input.value.replace(/[^0-9]/g, '')", "beginBalanceEdit(user, kind, input)", "input.select();",
    "stepper.classList.add('editing');", "if (balanceEdit) return;", "commitBalanceEdit(id, kind, input, true)",
    "commitBalanceEdit(id, kind, input, false)", "cancelBalanceEdit();", "parseBalanceDraft(input, kind)",
    "if (target < 0n || target > maximum) return;", "adjustBalanceDraft(input, kind, -1)",
    "adjustBalanceDraft(input, kind, 1)", "event.preventDefault();",
    ".stepper button:disabled { cursor: default; }", ".stepper.editing",
    ".daily .balance-value { text-align: right; }", "margin-left: 3px; margin-right: 7px;",
    "if (daily) changeDaily(id, -1);", "if (daily) changeDaily(id, 1);",
):
    if needle not in balance_editor and needle not in admin_html:
        raise SystemExit("Numeric balance editing/local-stepper/snapshot/cursor contract missing: " + needle)
send_daily = admin_html.split("async function sendDaily", 1)[1].split("async function changeDaily", 1)[0]
for needle in (
    "const parameters = new URLSearchParams({ userId, delta: String(delta), requestId });",
    "for (let attempt = 0; attempt < 2; attempt++)", "return await post('/admin/api/daily', parameters);",
    "const retryable = !error.status || error.status >= 500;", "if (attempt || !retryable) throw error;",
    "await new Promise(resolve => setTimeout(resolve, 350));",
    "const parameters = new URLSearchParams({ userId, value, requestId });",
):
    if needle not in send_daily:
        raise SystemExit("Daily UI one-retry/same-requestId/transient-only contract missing: " + needle)
if not 0 <= send_daily.find("const parameters = new URLSearchParams({") < send_daily.find(
        "for (let attempt = 0; attempt < 2; attempt++)"):
    raise SystemExit("Daily retry must construct its requestId and payload once before the retry loop")
change_daily = admin_html.split("async function changeDaily", 1)[1].split("async function changePaid", 1)[0]
for needle in (
    "if (pendingUsers.has(userId)) return;", "const requestId = crypto.randomUUID();",
    "pendingUsers.set(userId, 'daily');", "renderUsers();", "await sendDaily(userId, delta, requestId)",
    "await sendDailyValue(userId, absoluteValue, requestId);",
    "if (!data || data.ok !== true || !data.user) throw new Error('Некорректный ответ сервера');",
    "paidOverrides.set(userId, {", "freeBalance: String(data.user.freeBalance)",
    "paidBalance: String(data.user.paidBalance)", "snapshotStartedAtSave: currentStartedSequence",
    "replaceUser(data.user);", "data.duplicate", "pendingUsers.delete(userId);",
):
    if needle not in change_daily:
        raise SystemExit("Daily UI pending/canonical-response/paidOverrides lifecycle missing: " + needle)
for needle in (
    ".table { overflow: hidden; overflow-x: auto;", "minmax(max-content, .75fr)", "min-width: max-content;",
    ".daily.stepper { min-width: max-content; max-width: none; padding: 0; }",
    "grid-template-columns: 32px minmax(7ch, max-content) 32px", "width: max-content; overflow: hidden;",
    "@media (max-width: 800px)", "grid-template-columns: minmax(180px, 1.4fr) minmax(122px, max-content) 128px",
    "grid-template-columns: 30px minmax(7ch, max-content) 30px",
):
    if needle not in admin_html:
        raise SystemExit("Daily max-content responsive/no-clipping layout contract missing: " + needle)
print("Admin daily +/-1 transactional dedupe/runtime cap/signed ledger/no outbox, protected 400/404/409 API and full canonical user: OK")
print("Daily BigInt zero/cap stepper, shared pending lock, one transient retry, bounded paidOverrides and max-content responsive layout: OK")

# Approved 2.0.14 long-nick UI: only nicks over twelve Unicode code points become
# accessible buttons; the full value remains text and the popover survives rerenders.
nick_long_style = re.search(r"(?m)^\.nick-long\s*\{(?P<body>[^}]*)\}", admin_html)
nick_popover_style = re.search(r"(?m)^\.nick-popover\s*\{(?P<body>[^}]*)\}", admin_html)
if nick_long_style is None or nick_popover_style is None:
    raise SystemExit("Long-nick button and fixed popover CSS blocks are required")
for needle in (
    "display: block;", "width: 12ch;", "max-width: 100%;", "text-overflow: clip;",
    "-webkit-mask-image: linear-gradient(to right, #000 calc(100% - 2.5ch), transparent);",
    "mask-image: linear-gradient(to right, #000 calc(100% - 2.5ch), transparent);",
):
    if needle not in nick_long_style.group("body"):
        raise SystemExit("Long-nick 12ch gradient-mask CSS contract missing: " + needle)
for needle in ("position: fixed;", "max-width: calc(100vw - 16px);", "overflow-wrap: anywhere;"):
    if needle not in nick_popover_style.group("body"):
        raise SystemExit("Nick popover fixed/viewport-safe CSS contract missing: " + needle)
if ("<div class=\"nick-popover\" id=\"nickPopover\" role=\"dialog\" aria-label=\"Полный ник\" tabindex=\"-1\" hidden></div>"
        not in admin_html or ".nick-popover[hidden] { display: none; }" not in admin_html):
    raise SystemExit("Nick popover must be one labelled, hidden dialog outside the clipped user table")
for needle in (
    "const isLongNick = Array.from(user.displayName).length > 12;",
    "const nick = element(isLongNick ? 'button' : 'div', isLongNick ? 'nick nick-long' : 'nick', user.displayName);",
    "nick.type = 'button';", "nick.dataset.userId = id;",
    "nick.title = 'Показать полный ник ' + user.displayName;",
    "nick.setAttribute('aria-label', 'Показать полный ник ' + user.displayName);",
    "nick.setAttribute('aria-expanded', 'false');", "nick.setAttribute('aria-controls', 'nickPopover');",
    "nick.addEventListener('click', () => toggleNickPopover(user, nick));",
):
    if needle not in daily_row:
        raise SystemExit("Long Unicode nick accessible-button/full-text contract missing: " + needle)

close_nick = admin_html.split("function closeNickPopover(restoreFocus = false)", 1)[1].split(
    "function positionNickPopover()", 1)[0]
for needle in (
    "nickPopover.hidden = true;", "nickPopoverAnchor = null;",
    "rows.querySelectorAll('.nick-long[aria-expanded=\"true\"]').forEach(button => button.setAttribute('aria-expanded', 'false'));",
    "const freshButton = findNickButton(userId);", "if (freshButton) freshButton.focus();",
):
    if needle not in close_nick:
        raise SystemExit("Nick popover close/ARIA/fresh-focus restoration contract missing: " + needle)
position_nick = admin_html.split("function positionNickPopover()", 1)[1].split(
    "function toggleNickPopover", 1)[0]
for needle in (
    "if (!nickPopoverAnchor.isConnected || !nickPopoverAnchor.getClientRects().length)",
    "const anchorRect = nickPopoverAnchor.getBoundingClientRect();",
    "const popoverRect = nickPopover.getBoundingClientRect();",
    "const viewportWidth = document.documentElement.clientWidth;", "const viewportHeight = window.innerHeight;",
    "const left = Math.min(Math.max(margin, anchorRect.left), Math.max(margin, viewportWidth - popoverRect.width - margin));",
    "if (top + popoverRect.height > viewportHeight - margin) top = anchorRect.top - popoverRect.height - gap;",
    "top = Math.min(Math.max(margin, top), Math.max(margin, viewportHeight - popoverRect.height - margin));",
    "nickPopover.style.left = left + 'px';", "nickPopover.style.top = top + 'px';",
):
    if needle not in position_nick:
        raise SystemExit("Nick popover fresh-anchor/viewport-clamping contract missing: " + needle)
toggle_nick = admin_html.split("function toggleNickPopover(user, button)", 1)[1].split(
    "function createUserRow", 1)[0]
for needle in (
    "if (nickPopoverUserId === user.twitchUserId && !nickPopover.hidden)", "closeNickPopover(true);",
    "nickPopoverAnchor = button;", "nickPopover.textContent = user.displayName;",
    "nickPopover.hidden = false;", "button.setAttribute('aria-expanded', 'true');", "positionNickPopover();",
):
    if needle not in toggle_nick:
        raise SystemExit("Same-nick toggle/safe-text/expanded-state contract missing: " + needle)
if not 0 <= toggle_nick.find("if (nickPopoverUserId === user.twitchUserId && !nickPopover.hidden)") < toggle_nick.find(
        "closeNickPopover(true);"):
    raise SystemExit("Clicking the same open nick must close the popover and restore focus")

render_users = admin_html.split("function renderUsers()", 1)[1].split("const recentStatusLabels", 1)[0]
for needle in (
    "const activeElement = document.activeElement;",
    "const focusedNickId = activeElement && activeElement.classList.contains('nick-long') ? activeElement.dataset.userId : null;",
    "rows.textContent = '';", "const freshButton = findNickButton(nickPopoverUserId);",
    "nickPopoverAnchor = freshButton;", "nickPopover.textContent = user.displayName;",
    "freshButton.setAttribute('aria-expanded', 'true');", "positionNickPopover();",
    "const freshButton = findNickButton(focusedNickId);", "if (freshButton) freshButton.focus();",
):
    if needle not in render_users:
        raise SystemExit("Snapshot fresh-anchor/focus/safe-text contract missing: " + needle)
if not 0 <= render_users.find("const focusedNickId") < render_users.find("rows.textContent = '';") < render_users.find(
        "nickPopoverAnchor = freshButton;") < render_users.find("const freshButton = findNickButton(focusedNickId);"):
    raise SystemExit("Snapshot must capture focus before rerender, then refresh the anchor and restore focus")
for needle in (
    "nickPopover.addEventListener('click', () => closeNickPopover(true));",
    "if (nickPopoverUserId === null || nickPopover.contains(event.target)) return;",
    "if (event.target instanceof Element && event.target.closest('.nick-long')) return;",
    "closeNickPopover();", "else if (nickPopoverUserId !== null) closeNickPopover(true);",
    "window.addEventListener('resize', positionNickPopover);",
    "document.addEventListener('scroll', positionNickPopover, true);",
):
    if needle not in admin_html:
        raise SystemExit("Nick popover same-popover/outside/Escape/resize/scroll contract missing: " + needle)
print("Long Unicode nick 12ch gradient buttons, fixed clamped popover, ARIA toggling, snapshot-safe text/anchor/focus and close events: OK")

updater = (ROOT / "tools" / "update_tipbot.ps1").read_text(encoding="utf-8-sig")
updater_test = (ROOT / "tools" / "test_update_tipbot.py").read_text(encoding="utf-8-sig")
for needle in (
    "Assert-HostClosed", "Read-VerifiedImport", "New-FullBackup", "deploy_tipbot.ps1",
    "Write-AtomicUtf8Bom", "Post-write", "Set-ExistingProperty", "NoStart",
    "$NewTipBlockActions = [ordered]@{", "TipBot Block Tips", "TipBot Unblock Tips",
    "bba1b0a9-fb96-5a63-8078-ac244af0ed1c", "BlockTipsCommand", "!остудить",
    "ab00fee9-b6d4-5bbb-9c25-b44643796f05", "UnblockTipsCommand", "!помиловать",
    "$imported.Count -ne 11", "@($document.data.commands).Count -ne 0",
    "Assert-CodeOnlyAction", "Assert-NativeResponseTail",
    "New-ExpectedNativeGuard", "New-ExpectedNativeChatResponse",
    "commands/triggers removed", "old response tails removed", "generic responses added",
    "Internal safety diff detected an unrelated action/trigger mutation.",
    "Internal safety diff detected an actions.json root/timer/queue mutation.",
    "Internal safety diff detected an unrelated command mutation.",
    "Write-ProfileDocumentsWithRollback", "Restore-FullBackup", "Assert-RestoredDirectory",
    "app data and TipBot were restored byte-exactly", "wrapper byteCode changed $($info.WrappersChanged)/10",
):
    if needle not in updater:
        raise SystemExit("Missing one-click PowerShell updater safety contract: " + needle)
for needle in (
    "TemporaryDirectory", "semantically identical", "second commands write was not byte-idempotent",
    "checksum mismatch", "wrong deterministic ID/name", "host lock exists",
    'len(imported["data"]["actions"]) == 11', 'imported["data"]["commands"] == []',
    "commands/triggers removed 7/7", "old response tails removed 5; generic responses added 1",
    "commands/triggers removed 0/0", "old response tails removed 0; generic responses added 0",
    "Normal update: final 0 native commands/0 type-401, unrelated preserved, byte-idempotent: PASS",
    "Malformed import command/trigger/old tail/generic response contracts refused: PASS",
    "Partial commands, duplicate manual Chat trigger, unknown legacy response refused before writes: PASS",
    'snapshot_tree(app / "data") == before_data', 'snapshot_tree(tipbot) == before_tipbot',
    "Post-deploy failure: complete data + TipBot/profile byte-exact rollback: PASS",
):
    if needle not in updater_test:
        raise SystemExit("Missing disposable updater fixture contract: " + needle)
normal_update = updater.split("function Invoke-NormalUpdate", 1)[1].split("function Invoke-Migration", 1)[0]
update_order = [normal_update.find(needle) for needle in (
    "New-FullBackup", "Invoke-StagedDeploy", "Write-ProfileDocumentsWithRollback", "Restore-FullBackup",
)]
if -1 in update_order or update_order != sorted(update_order):
    raise SystemExit("Configured updater must back up before deploy/profile writes and fully restore data+TipBot on failure")
print("Configured updater removes seven native commands/401 bindings/five tails, adds one generic response and rolls back data+TipBot: OK")

# Streamer avatar: full original + server-derived 206:117 output, atomic data
# generations, protected replacement/recrop and snapshot-driven OBS updates.
avatar_store = (ROOT / "src" / "TipBot" / "StreamerAvatarStore.cs").read_text(encoding="utf-8-sig")
tip_overlay_html = (ROOT / "overlay" / "index.html").read_text(encoding="utf-8-sig")
for needle in (
    "System.Drawing", "OutputWidth = 412", "OutputHeight = 234", "original.png", "cropped.png",
    "crop.json", "MaximumBodyBytes", "MaximumDimension", "MaximumPixels", "Guid.TryParseExact",
):
    if needle not in avatar_store:
        raise SystemExit("Streamer avatar full-original/crop/atomic-store contract missing: " + needle)
for needle in (
    'path, "/admin/api/streamer-avatar"', "ProcessStreamerAvatar(context);", "RequireAdminPost(context)",
    'path, "/assets/streamer-avatar.png"', 'path, "/assets/streamer-avatar-original.png"',
    "MaxStreamerAvatarBodyBytes", "Guid.TryParseExact(requestId", "StreamerAvatar = StreamerAvatarDetails(_streamerAvatar.Current)",
    "StreamerAvatarUrl = _streamerAvatar.Current.Url",
):
    if needle not in OVERLAY_CORE:
        raise SystemExit("Protected streamer avatar API/snapshot/queue contract missing: " + needle)
for needle in (
    "Аватарка стримера", "streamerAvatarPreview", "avatarEditButton", "avatarReplaceButton", "avatarFile",
    "avatarEditor", "avatarSource", "avatarSelection", "avatar-handle", "avatarCropCanvas",
    "centeredAvatarCrop", "clampAvatarCrop", "startAvatarDrag", "avatarPointerPosition",
    "sendAvatarCrop", "URL.createObjectURL", "URL.revokeObjectURL", "avatarDropZone", "event.dataTransfer.files[0]",
    "avatarEditorClose", "avatar-editor-actions", "min-height: 68px",
    "form=\"rateForm\"", "if (data.streamerAvatar) streamerAvatar = data.streamerAvatar",
):
    if needle not in admin_html:
        raise SystemExit("Streamer avatar card/full-image crop editor contract missing: " + needle)
for needle in ("currentStreamerAvatarUrl", "updateStreamerAvatar(latest.streamerAvatarUrl)", "record.streamer.src = next"):
    if needle not in tip_overlay_html:
        raise SystemExit("Overlay must use the snapshot streamerAvatarUrl and update active alerts: " + needle)
for needle in (
    "enterTimer: 0, holdTimer: 0, exitTimer: 0", "setTimeout(() => beginHold(record), enterMilliseconds + 50)",
    "setTimeout(() => beginComplete(record), exitMilliseconds + 50)", "function playTipSound()",
    "const playback = sound.play()", "typeof playback.catch === 'function'", "playTipSound();",
):
    if needle not in tip_overlay_html:
        raise SystemExit("Overlay timer/audio failure recovery contract missing: " + needle)
for needle in (
    "TryRefreshOverlay();", "PressInputPropertiesButton", '\\"inputName\\":\\"Типы\\"',
    '\\"propertyName\\":\\"refreshnocache\\"', "_overlayRefreshCompleted = true",
):
    if needle not in SOURCE:
        raise SystemExit("OBS overlay cache refresh contract missing: " + needle)

# Runtime command profile: one generic dispatcher, SQLite aliases/templates,
# protected complete-document save and no native commands after migration.
command_profile_core = (ROOT / "src" / "TipBot" / "ChatCommandOperations.cs").read_text(encoding="utf-8-sig")
for needle in (
    "GetChatCommandProfile", "SetChatCommandProfile", "chat_command_profile",
    "ChatCommandOperations", "ChatCommandResponseKeys", "!da_connect", "!da_start", "MaxChatCommandResponseLength",
):
    if needle not in command_profile_core:
        raise SystemExit("Runtime command profile storage/validation contract missing: " + needle)
if "AdminPanelCommandProfileEvent" not in sqlite_core:
    raise SystemExit("Missing admin-panel-command-profile event constant")
for needle in (
    "DispatchConfiguredChatCommand", "HasConfiguredAlias", "SendConfiguredChat", "GetChatCommandProfile",
):
    if needle not in SOURCE:
        raise SystemExit("Generic runtime command dispatcher is missing: " + needle)
for needle in (
    'path, "/admin/api/commands"', "ProcessAdminCommands(context);", "RequireAdminPost(context)",
    "CommandProfile = _engine.GetChatCommandProfile()",
):
    if needle not in OVERLAY_CORE:
        raise SystemExit("Protected command profile API/snapshot contract missing: " + needle)
for needle in (
    "Стилизировать бота под себя (команды и ответы)", "commandProfileForm", "commandAliases", "commandResponses",
    "sendCommandProfile", "commandProfileDirty", "commandProfilePending", "command-collapse", "commandRoleIcon",
    "commandProfileDrafts", "commandProfileDrafts.size > 0", "response-edit-actions", "command-add-button svg",
    "commandFormatText", "command-response-table", "resetDraftResponse", "defaultText",
    "commandResponseDescriptions", "response-help-popover", "toggleResponseHelp", "command-format .moderator-badge",
    "twitch-moderator-badge.png", "width: 38px; height: 38px", "grid-template-columns: minmax(90px, .65fr) minmax(0, 1.35fr)",
):
    if needle not in admin_html:
        raise SystemExit("Command alias/response editor UI contract missing: " + needle)
moderator_badge = (ROOT / "assets" / "twitch-moderator-badge.png").read_bytes()
if (moderator_badge != (ROOT / "design" / "admin-settings-variants" / "moderator-twitch-assets" / "twitch-badge.png").read_bytes()
        or moderator_badge[:8] != b"\x89PNG\r\n\x1a\n"
        or int.from_bytes(moderator_badge[16:20], "big") != 72
        or int.from_bytes(moderator_badge[20:24], "big") != 72):
    raise SystemExit("Moderator icon must be the approved official 72x72 Twitch badge")
if 'case "/assets/twitch-moderator-badge.png":' not in OVERLAY_CORE:
    raise SystemExit("Local asset route is missing the Twitch moderator badge")

version_text = (ROOT / "VERSION").read_text(encoding="ascii").strip()
if not re.fullmatch(r"\d+\.\d+\.\d+", version_text):
    raise SystemExit("VERSION must contain strict numeric X.Y.Z")
if version_text != "2.0.35":
    raise SystemExit("Approved TipStreamersSetup release must use VERSION 2.0.35")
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
if len(references) != len(private_references) + 1 or len(references_by_name) != len(references):
    raise SystemExit("TipBot.csproj must contain seven private references plus framework System.Drawing")
if "System.Drawing" not in references_by_name:
    raise SystemExit("TipBot.csproj must reference framework System.Drawing without a new runtime DLL")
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

# Approved OBS marker/layout and Extension 0.0.2 contracts. The 0.0.1
# frontend and all legacy tip/status endpoints above remain independent.
obs_layout = (ROOT / "src" / "TipBot" / "ObsLayout.cs").read_text(encoding="utf-8-sig")
marker_html = (ROOT / "marker" / "index.html").read_text(encoding="utf-8-sig")
marker_route = OVERLAY_CORE.split(
    'if (string.Equals(path, "/extension/marker", StringComparison.Ordinal))', 1
)[1].split('if (string.Equals(path, "/overlay"', 1)[0]
for needle in (
    'RequireMethod(context, "GET")',
    'Path.Combine(_contentRoot, "marker", "index.html")',
    '"text/html; charset=utf-8"',
):
    if needle not in marker_route:
        raise SystemExit("OBS marker must retain its local GET/HTML route: " + needle)
asset_route = OVERLAY_CORE.split('case "/assets/tip-button-inactive-112x50.png":', 1)[1].split(
    'case "/assets/rakiyana_avatar_icon.png":', 1)[0]
if 'contentType = "image/png"' not in asset_route or "relative = path.Substring(1)" not in asset_route:
    raise SystemExit("OBS marker PNG must use the existing local image/png asset route")
for needle in (
    "script-src 'none'", "background:transparent", "pointer-events:none",
    "url('/assets/tip-button-inactive-112x50.png')", "0 0/100% 100% no-repeat", "opacity:.85",
    '<div id="marker" aria-hidden="true"></div>',
):
    if needle not in marker_html:
        raise SystemExit("OBS marker inactive/transparent/scaled HTML contract missing: " + needle)
if (re.search(r"<script\b|\son[a-z]+\s*=|javascript:|fetch\s*\(|WebSocket|Twitch\.ext", marker_html, re.I)
        or "<img" in marker_html.lower()):
    raise SystemExit("OBS marker HTML must remain script-free and use only the approved inactive PNG")
marker_png = (ROOT / "assets" / "tip-button-inactive-112x50.png").read_bytes()
legacy_marker_png = (ROOT / "extension" / "assets" / "tip-button-inactive-112x50.png").read_bytes()
v002_marker_png = (ROOT / "extension" / "v0.0.2" / "assets" / "tip-button-inactive-112x50.png").read_bytes()
if (marker_png != legacy_marker_png or marker_png != v002_marker_png
        or marker_png[:8] != b"\x89PNG\r\n\x1a\n"
        or int.from_bytes(marker_png[16:20], "big") != 112
        or int.from_bytes(marker_png[20:24], "big") != 50):
    raise SystemExit("OBS marker PNG must be the approved 112x50 0.0.1/0.0.2 inactive asset")
for source_name, destination_name in (
    ("marker/index.html", "marker/index.html"),
    ("assets/tip-button-inactive-112x50.png", "assets/tip-button-inactive-112x50.png"),
):
    if package_files.get(source_name) != destination_name:
        raise SystemExit("Friend package is missing OBS marker payload: " + source_name)
    if '"' + destination_name + '"' not in package_verifier:
        raise SystemExit("Updater required payload is missing OBS marker asset: " + destination_name)
for needle in ("marker\\index.html", "assets\\tip-button-inactive-112x50.png"):
    if needle not in deploy_source:
        raise SystemExit("Deploy is missing OBS marker payload: " + needle)
for needle in (
    'shutil.copytree(ROOT / "marker", RUNTIME / "marker")',
    'ROOT / "extension" / "assets" / "tip-button-inactive-112x50.png"',
):
    if needle not in smoke_prepare:
        raise SystemExit("Host smoke is missing OBS marker payload/identity check: " + needle)
for needle in ("def verify_marker()", "verify_marker()", "production_png", "<script", "fetch("):
    if needle not in package_source:
        raise SystemExit("Friend package marker verification contract missing: " + needle)
if package_files.get("assets/twitch-moderator-badge.png") != "assets/twitch-moderator-badge.png":
    raise SystemExit("Friend package is missing the Twitch moderator badge")
if '"assets/twitch-moderator-badge.png"' not in package_verifier or "assets\\twitch-moderator-badge.png" not in deploy_source:
    raise SystemExit("Updater/deploy required payload is missing the Twitch moderator badge")
for needle in (
    "TipSoundStore", "/admin/api/tip-sound", "/admin/api/tip-sound/volume", "/admin/api/tip-sound/reset", "/assets/tip-sound",
    "TipSoundVolume = _tipSoundVolume", "TipSound = TipSoundDetails", "RequireAdminPost(context)",
    "SetTipSoundVolume(parsedRequestId.ToString(\"D\"), 50)",
):
    if needle not in OVERLAY_CORE:
        raise SystemExit("Tip sound protected routes/queue/snapshot contract missing: " + needle)
for needle in ("tip_sound_volume", "AdminPanelTipSoundVolumeEvent", "volume < 0 || volume > 100", "IsDuplicate", "if (stored == null) return 50"):
    if needle not in SOUND_CORE:
        raise SystemExit("Tip sound persistent volume contract missing: " + needle)
for needle in ('"data", "tip-sound"', "MaximumBodyBytes = 16 * 1024 * 1024", "PublishPointer", "Sound signature does not match its format"):
    if needle not in SOUND_STORE:
        raise SystemExit("Tip sound atomic upload/signature/fallback contract missing: " + needle)
for needle in (
    "soundSettingsTitle", "soundVolume", "soundDropZone", "soundPlayButton", "soundReplaceButton", "soundResetButton",
    "uploadTipSound", "sendTipSoundVolume", "data.tipSound", "audio.volume", "soundPreview", "volume: 50",
):
    if needle not in admin_html:
        raise SystemExit("Tip sound admin card contract missing: " + needle)
if "latest.tipSoundUrl" not in OVERLAY_HTML or "latest.tipSoundVolume" not in OVERLAY_HTML or ": .5" not in OVERLAY_HTML:
    raise SystemExit("Overlay must consume current sound URL and volume from queue.json with a 50% fallback")

# The adapter supplies only Streamer.bot's connection-0 delegates. The DLL polls
# synchronously-called CPH raw requests behind one bounded, non-overlapping task.
for needle in (
    "return CPH.ObsIsConnected(0);",
    "return CPH.ObsSendRaw(requestType, data, 0);",
    "var obsConnected = new Func<bool>(IsObsConnected);",
    "var obsRaw = new Func<string, string, string>(SendObsRaw);",
    "handler, log, obsConnected, obsRaw });",
):
    require(needle, "OBS connection-0 layout delegate " + needle)
if SOURCE.count("CPH.ObsSendRaw(") != 1 or SOURCE.count("CPH.ObsIsConnected(0)") != 1:
    raise SystemExit("OBS layout must have exactly one connection-0 connected/raw adapter path")
for needle in (
    "private const int ObsUpdateTimeoutMilliseconds = 250;",
    "private Task<bool> _obsUpdate;",
    "if (_obsUpdate == null) _obsUpdate = _obsLayout.TryUpdateAsync();",
    "Task.Delay(TimeSpan.FromMilliseconds(ObsUpdateTimeoutMilliseconds), cancellationToken)",
    "Task.WhenAny(update, timeout)",
    "if (!ReferenceEquals(completed, update)) return;",
    "if (!ReferenceEquals(_obsUpdate, update)) return;",
    "_obsUpdate = null;",
    "await PollObsLayoutAsync(null, null, _dispose.Token)",
    "await PollObsLayoutAsync(socket, null, cancellationToken)",
    "Task.Delay(TimeSpan.FromSeconds(1), cancellationToken)",
    "Task.Delay(TimeSpan.FromSeconds(1), _dispose.Token)",
):
    if needle not in EXTENSION_CORE:
        raise SystemExit("Bounded/non-overlapping online+offline OBS polling contract missing: " + needle)
poll_obs = EXTENSION_CORE.split("private async Task PollObsLayoutAsync", 1)[1].split(
    "private Task SendCachedLayoutAsync", 1)[0]
if (poll_obs.find("lock (_sync)") > poll_obs.find("if (_obsUpdate == null)")
        or poll_obs.find("Task.WhenAny(update, timeout)") < 0
        or "_obsUpdate.Wait" in poll_obs or "_obsUpdate.GetAwaiter" in poll_obs):
    raise SystemExit("OBS polling must lock task creation, time out without awaiting an abandoned raw call")
bridge_dispose = EXTENSION_CORE.split("public void Dispose()", 1)[1]
for needle in ("_disposed = true;", "_dispose.Cancel();", "worker.GetAwaiter().GetResult()", "_sendLock.Dispose();"):
    if needle not in bridge_dispose:
        raise SystemExit("Extension dispose must cancel/await only the worker and release shared locks: " + needle)
if "_obsUpdate" in bridge_dispose:
    raise SystemExit("Dispose must never wait on an abandoned OBS update task")
if obs_layout.count("Task.Run(") != 1 or "return Task.Run(() => TryUpdate());" not in obs_layout:
    raise SystemExit("OBS reader must isolate its one synchronous raw snapshot in TryUpdateAsync")

# OBS geometry is accepted only from one real TipButton browser source with an
# unrotated/uncropped top-left transform fully inside the base canvas.
for needle in (
    'internal const string SourceName = "TipButton";',
    "private const int MaximumRawCharacters = 1024 * 1024;",
    "if (!_isConnected()) return false;",
    'Read<ObsVideoSettings>("GetVideoSettings", "{}")',
    'Read<ObsCurrentScene>("GetCurrentProgramScene", "{}")',
    'Read<ObsSceneItems>("GetSceneItemList", sceneRequest)',
    "FindExactlyOneMarker(items)",
    'Read<ObsTransformResponse>("GetSceneItemTransform", transformRequest)',
    'string.Equals(found.InputKind, "browser_source", StringComparison.Ordinal)',
    "if (found != null) return null;",
    "transform.Alignment != 5", "transform.Rotation != 0",
    "transform.CropBottom != 0", "transform.CropLeft != 0",
    "transform.CropRight != 0", "transform.CropTop != 0",
    'transform.BoundsType, "OBS_BOUNDS_NONE", StringComparison.Ordinal',
    "PositiveFinite(transform.ScaleX)", "PositiveFinite(transform.ScaleY)",
    "Finite(transform.PositionX)", "Finite(transform.PositionY)",
    "transform.PositionX < 0 || transform.PositionY < 0",
    "transform.Width > video.BaseWidth || transform.Height > video.BaseHeight",
    "transform.PositionX > video.BaseWidth - transform.Width",
    "transform.PositionY > video.BaseHeight - transform.Height",
    "Canonical(transform.PositionX / video.BaseWidth)",
    "Canonical(transform.PositionY / video.BaseHeight)",
    "Canonical(transform.Width / video.BaseWidth)",
    "Canonical(transform.Height / video.BaseHeight)",
    "Math.Round(value, 12, MidpointRounding.AwayFromZero)",
    "x + width > 1 || y + height > 1",
    "_current.SameGeometry(candidate)",
    "Math.Max(1, _clock.UtcNow.ToUnixTimeMilliseconds())",
    "previous == long.MaxValue ? long.MaxValue : Math.Max(now, previous + 1)",
    "raw.Length > MaximumRawCharacters",
):
    if needle not in obs_layout:
        raise SystemExit("OBS marker discovery/geometry/canonical revision contract missing: " + needle)

# A valid cached snapshot is sent immediately after every reconnect. Layout and
# tip_result payloads share the existing single WebSocket send serialization.
run_bridge = EXTENSION_CORE.split("private async Task RunAsync()", 1)[1].split(
    "private async Task DelayBeforeReconnectAsync", 1)[0]
reconnect_order = [run_bridge.find(needle) for needle in (
    "await PollObsLayoutAsync(null, null, _dispose.Token)",
    "await socket.ConnectAsync(_endpoint, _dispose.Token)",
    "await SendCachedLayoutAsync(socket, _dispose.Token)",
    "await ReceiveAsync(socket, _dispose.Token)",
)]
if -1 in reconnect_order or reconnect_order != sorted(reconnect_order):
    raise SystemExit("Reconnect must poll offline and send cached layout after connect before receive")
for needle in (
    "ExtensionLayout layout = _obsLayout.Current;",
    "if (layout == null) return;",
    "byte[] payload = SerializeLayout(layout);",
    "await SendPayloadAsync(payload, send, cancellationToken)",
    "await _sendLock.WaitAsync(cancellationToken)",
    "_sendLock.Release();",
    "if (IsDisposed() || _dispose.IsCancellationRequested) return;",
):
    if needle not in EXTENSION_CORE:
        raise SystemExit("Cached layout/shared sendLock/dispose contract missing: " + needle)
if EXTENSION_CORE.count("socket.SendAsync(") != 1 or EXTENSION_CORE.count("_sendLock.WaitAsync(") != 1:
    raise SystemExit("All tip/layout WebSocket sends must pass through the one shared sendLock")

# EBS layout reads accept linked, unlinked and anonymous Twitch JWTs without
# weakening the linked-only status/tip identity used by the legacy API.
ebs_auth = (ROOT / "ebs" / "auth.py").read_text(encoding="utf-8-sig")
ebs_app = (ROOT / "ebs" / "app.py").read_text(encoding="utf-8-sig")
ebs_layout = (ROOT / "ebs" / "layout.py").read_text(encoding="utf-8-sig")
ebs_pubsub = (ROOT / "ebs" / "pubsub.py").read_text(encoding="utf-8-sig")
layout_auth = ebs_auth.split("async def layout_viewer_identity(", 1)[1].split(
    "async def authenticate_tipbot(", 1)[0]
for needle in (
    "token = _bearer_token(authorization)", "jwt.decode(", "algorithms=[\"HS256\"]",
    'options={"require": ["exp", "channel_id", "opaque_user_id"]}',
    "channel_id.isascii()", "channel_id.isdigit()", "len(opaque_user_id) < 2",
    'opaque_user_id[0] not in {"A", "U"}', "return LayoutViewerIdentity(channel_id, opaque_user_id)",
):
    if needle not in layout_auth:
        raise SystemExit("Anonymous read-only layout Twitch JWT contract missing: " + needle)
if re.search(r"(?<![A-Za-z0-9_])user_id(?![A-Za-z0-9_])", layout_auth):
    raise SystemExit("Layout JWT auth must not require a linked user_id")
for needle in (
    "identity: ViewerIdentity = Depends(viewer_identity)",
    'raise HTTPException(status_code=401, detail="unlinked_identity")',
):
    if needle not in ebs_auth + ebs_app:
        raise SystemExit("Legacy linked-only status/tip identity must remain intact: " + needle)
layout_endpoint = ebs_app.split('@application.get("/api/layout")', 1)[1].split(
    '@application.post("/api/tip")', 1)[0]
for needle in (
    "identity: LayoutViewerIdentity = Depends(layout_viewer_identity)",
    'response.headers["Cache-Control"] = "no-store"',
    "application.state.hub.layout_for(identity.channel_id).as_dict()",
):
    if needle not in layout_endpoint:
        raise SystemExit("Read-only GET /api/layout/default/no-store contract missing: " + needle)
if ebs_app.count('"/api/layout"') != 1 or '@application.post("/api/layout")' in ebs_app:
    raise SystemExit("Viewer layout API must be exactly one authenticated read-only GET endpoint")
for needle in (
    "MAX_SAFE_INTEGER = 2**53 - 1",
    '_LAYOUT_FIELDS = frozenset({"type", "x", "y", "width", "height", "revision"})',
    "x=40 / 1920", "y=6 / 1080", "width=112 / 1920", "height=50 / 1080", "revision=0",
    "set(message) != _LAYOUT_FIELDS", 'message.get("type") != "layout"',
    "isinstance(value, bool) or not isinstance(value, (int, float))",
    "number = float(value)", "except (OverflowError, ValueError):", "math.isfinite(number)",
    "isinstance(revision, bool)", "not isinstance(revision, int)",
    "not 1 <= revision <= MAX_SAFE_INTEGER",
    "not 0 <= x <= 1 or not 0 <= y <= 1",
    "not 0 < width <= 1 or not 0 < height <= 1",
    "if x + width > 1 or y + height > 1:",
):
    if needle not in ebs_layout:
        raise SystemExit("EBS default/strict giant-number-safe layout parser contract missing: " + needle)
for needle in (
    "if len(raw) > 4096:", "message = json.loads(raw)",
    "except (json.JSONDecodeError, TypeError):", "new_layout = parse_layout(message)",
    "if new_layout is None:", "accepted = await application.state.hub.receive_layout(",
    "if accepted is not None:", "await application.state.pubsub.publish(channel_id, accepted)",
):
    if needle not in ebs_app:
        raise SystemExit("Bounded local-WSS layout parsing/publishing contract missing: " + needle)
for needle in (
    "return self._layouts.get(channel_id, DEFAULT_LAYOUT)",
    "if self._connections.get(channel_id) is not websocket:",
    "previous_candidate = self._layout_candidate_revisions.get(websocket)",
    "if layout.revision < previous_candidate:", "if layout.revision == previous_candidate:",
    "effective_revision = max(layout.revision, current.revision + 1)",
    "self._layout_candidate_revisions[websocket] = layout.revision",
    "self._layout_candidate_revisions.pop(websocket, None)",
):
    if needle not in ebs_hub:
        raise SystemExit("Current-connection layout dedupe/revision rebasing contract missing: " + needle)

# Twitch PubSub uses a short-lived broadcast JWT, one latest-value slot per
# channel, global 1.05 s pacing, capped 429 handling and bounded retry scheduling.
for needle in (
    'PUBSUB_URL = "https://api.twitch.tv/helix/extensions/pubsub"',
    "PUBSUB_MIN_INTERVAL_SECONDS = 1.05", "PUBSUB_RETRY_BACKOFF_SECONDS = 0.25",
    "PUBSUB_RETRY_DELAY_SECONDS = 30.0", "PUBSUB_MAX_429_ATTEMPTS = 3",
    "PUBSUB_MAX_429_DELAY_SECONDS = 5.0", "PUBSUB_MAX_SCHEDULED_RETRIES = 1",
    "self._pending[channel_id] = _PendingLayout(", "layout=layout,", "due_at=self._monotonic(),",
    "self._wake.set()", "if channel_id in self._pending:",
    "remaining = self._min_interval - (self._monotonic() - self._last_attempt_at)",
    "await self._sleep(remaining + 0.000001)", "self._last_attempt_at = self._monotonic()",
    '"role": "external"', '"channel_id": channel_id', '"exp": int(self._wall_time()) + 60',
    '"pubsub_perms": {"send": ["broadcast"]}', 'algorithm="HS256"',
    '"target": ["broadcast"]', '"broadcaster_id": channel_id', '"is_global_broadcast": False',
    '"Authorization": "Bearer " + token', '"Client-ID": self._extension_client_id',
    '"Content-Type": "application/json"', "allow_nan=False",
    "if response.status_code == 429:", "if response.status_code == 503:",
    "except httpx.RequestError:", "pending.rate_limit_attempts < PUBSUB_MAX_429_ATTEMPTS",
    "if result.outcome == \"transient\" and not pending.transient_retried:",
    "if pending.scheduled_retries_remaining > 0:", "pending.scheduled_retries_remaining -= 1",
    "pending.due_at = now + PUBSUB_RETRY_DELAY_SECONDS",
    'response.headers.get("Ratelimit-Reset")', "reset = float(raw_reset)",
    "if not math.isfinite(reset):", "delay = max(0.0, reset - self._wall_time())",
    "return min(delay, PUBSUB_MAX_429_DELAY_SECONDS)",
):
    if needle not in ebs_pubsub:
        raise SystemExit("PubSub JWT/latest/1.05s/capped-429/bounded-retry contract missing: " + needle)

# Frontend 0.0.2 moves only the percentage wrapper; the inner button retains
# approved PNG interaction/pressed transforms and status remains screen-reader-only.
v002_root = ROOT / "extension" / "v0.0.2"
v002_js = (v002_root / "js" / "overlay.js").read_text(encoding="utf-8-sig")
v002_html = (v002_root / "video_overlay.html").read_text(encoding="utf-8-sig")
v002_css = (v002_root / "css" / "overlay.css").read_text(encoding="utf-8-sig")
legacy_html = (ROOT / "extension" / "video_overlay.html").read_text(encoding="utf-8-sig")
legacy_css = (ROOT / "extension" / "css" / "overlay.css").read_text(encoding="utf-8-sig")
for needle in (
    'id="tip-layout" class="tip-layout"', 'id="tip-button" class="tip-button"',
    'id="status" class="sr-only" role="status" aria-live="polite"',
    'aria-label="Use one tip" aria-describedby="status"',
):
    if needle not in v002_html:
        raise SystemExit("Extension 0.0.2 wrapper/button/screen-reader HTML contract missing: " + needle)
if 'class="status"' in v002_html or re.search(r"\.status\s*\{", v002_css):
    raise SystemExit("Extension 0.0.2 must not reintroduce a visible status element/style")
for needle in ("position: absolute;", "width: 1px;", "height: 1px;", "overflow: hidden;",
               "clip: rect(0, 0, 0, 0);", "clip-path: inset(50%);", "white-space: nowrap;"):
    if needle not in v002_css.split(".sr-only", 1)[1]:
        raise SystemExit("Extension 0.0.2 screen-reader-only status CSS missing: " + needle)
wrapper_style = re.search(r"\.tip-layout\s*\{(?P<body>[^}]*)\}", v002_css, re.S)
button_style = re.search(r"\.tip-button\s*\{(?P<body>[^}]*)\}", v002_css, re.S)
pressed_style = re.search(r"\.tip-button:active:not\(:disabled\)\s*\{(?P<body>[^}]*)\}", v002_css, re.S)
if wrapper_style is None or button_style is None or pressed_style is None:
    raise SystemExit("Extension 0.0.2 wrapper/button/pressed CSS blocks are required")
for needle in ("position: absolute;", "margin: 0;", "padding: 0;", "overflow: visible;", "pointer-events: none;"):
    if needle not in wrapper_style.group("body"):
        raise SystemExit("Extension 0.0.2 percentage wrapper CSS contract missing: " + needle)
for needle in ("width: 100%;", "height: 100%;", "100% 100% no-repeat;", "pointer-events: auto;",
               "transform: translateY(0);"):
    if needle not in button_style.group("body"):
        raise SystemExit("Extension 0.0.2 inner stretched-button CSS contract missing: " + needle)
if ("transform: translateY(3px);" not in pressed_style.group("body")
        or "transform:" in wrapper_style.group("body") or "aspect-ratio" in v002_css):
    raise SystemExit("Pressed translateY(3px) must remain on the inner button, never the wrapper")
for needle in (
    "x: 40 / 1920", "y: 6 / 1080", "width: 112 / 1920", "height: 50 / 1080", "revision: 0",
    "layoutElement.style.left = String(layout.x * 100) + \"%\"",
    "layoutElement.style.top = String(layout.y * 100) + \"%\"",
    "layoutElement.style.width = String(layout.width * 100) + \"%\"",
    "layoutElement.style.height = String(layout.height * 100) + \"%\"",
    "resetLayout();", "Number.isSafeInteger(value.revision)", "value.revision < 0",
    "Number.isFinite(value[field])", "value.x + value.width <= 1 && value.y + value.height <= 1",
    "generation !== channelGeneration", "value.revision <= layoutRevision",
    'fetch(ebsBaseUrl + "/api/layout"', '"Authorization": "Bearer " + token', 'cache: "no-store"',
    "acceptLayout(result, generation)", "acceptLayout(JSON.parse(message), channelGeneration)",
    "const channelChanged = firstAuthorization || nextChannelId !== currentChannelId",
    "channelGeneration += 1", "latestToken = auth.token", "if (channelChanged)",
    "loadLayout(auth.token, channelGeneration)",
):
    if needle not in v002_js:
        raise SystemExit("Extension 0.0.2 default/percentage/revision/generation/GET contract missing: " + needle)
if (v002_js.count('twitch.listen("broadcast"') != 1 or v002_js.count('"/api/layout"') != 1
        or v002_js.count("loadLayout(auth.token, channelGeneration)") != 1):
    raise SystemExit("Extension 0.0.2 must have one broadcast listener and one channel-change layout GET")
listener_index = v002_js.find('twitch.listen("broadcast"')
authorized_index = v002_js.find("twitch.onAuthorized(function (auth)")
reset_index = v002_js.find("resetLayout();")
if not 0 <= reset_index < listener_index < authorized_index:
    raise SystemExit("Default layout and one global listener must precede authorization callbacks")
authorized_body = v002_js[authorized_index:]
if 'twitch.listen("broadcast"' in authorized_body or 'fetch(ebsBaseUrl + "/api/layout"' in authorized_body:
    raise SystemExit("JWT refresh must not duplicate the listener or inline another layout GET")

# Explicitly pin legacy 0.0.1 behavior and asset identity while 0.0.2 is additive.
if ('id="status" class="status" role="status" aria-live="polite"' not in legacy_html
        or ".status {" not in legacy_css or "width: 112px;" not in legacy_css
        or "height: 50px;" not in legacy_css or "/api/layout" in extension_frontend
        or 'twitch.listen("broadcast"' in extension_frontend):
    raise SystemExit("Legacy Extension 0.0.1 visible status/fixed-size/no-layout contract changed")
for asset_name in (
    "tip-button-active-112x50.png", "tip-button-inactive-112x50.png", "tip-button-pressed-112x50.png",
):
    if ((ROOT / "extension" / "assets" / asset_name).read_bytes()
            != (v002_root / "assets" / asset_name).read_bytes()):
        raise SystemExit("Extension 0.0.2 must retain approved 0.0.1 PNG bytes: " + asset_name)
print("OBS marker route/PNG/package, connection-0 bounded polling, canonical geometry/revision and cached shared-lock sends: OK")
print("EBS anonymous read-only/default/giant-number-safe/current-connection rebasing and bounded latest-value PubSub contracts: OK")
print("Extension 0.0.2 screen-reader status, percentage wrapper/default/generation/one GET+listen and legacy 0.0.1 separation: OK")

# Every release uses the same version in VERSION and import metadata; embedded sources
# and the deterministic SHA-256 are checked independently below.
expected_import_version = version_text
if import_document.get("meta", {}).get("version") != expected_import_version:
    raise SystemExit("tipbot.sb metadata version does not match the approved current/legacy import contract")
export_sources = {
    "TipBot Code": "TipBotAdapter.cs",
    "TipBot Chat Message": "ChatMessageAction.cs",
    "TipBot Tip Command": "TipCommandAction.cs",
    "TipBot Balance Command": "BalanceCommandAction.cs",
    "TipBot Admin Grant": "AdminGrantAction.cs",
    "TipBot Block Tips": "BlockTipsAction.cs",
    "TipBot Unblock Tips": "UnblockTipsAction.cs",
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
print("Release gate: seven Private=true references plus System.Drawing, ten-DLL/package/deploy/smoke/updater payloads, public example and fresh .sb export: OK")
