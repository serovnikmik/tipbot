# TipBot Extension EBS (MVP)

Python 3.12 + FastAPI EBS for the Twitch Video Overlay Extension. It verifies Twitch Extension JWTs and relays one idempotent `consume_tip` command to the broadcaster's local TipBot over an outbound authenticated WSS connection. It contains no payment, Bits, DonationAlerts, chat, or live Twitch API logic.

The local adapter is intentionally not included here. The parent integration must pass `requestId` as the existing `ConsumeTip` event ID, call it exactly once for a new command, and return the resulting outcome.

## Files

- `config.py`: environment validation and per-channel token file loading.
- `auth.py`: HS256 Twitch JWT and header-only TipBot authentication.
- `hub.py`: channel registry, one in-flight operation per viewer, replay cache, timeout/disconnect handling.
- `app.py`: HTTP/WS routes and CORS.
- `requirements.txt`: fully pinned runtime dependencies.
- `channels.example.json` and `.env.example`: non-secret templates only.

## Configuration

Required:

- `TWITCH_EXTENSION_SECRET`: the base64-encoded Extension secret from the Twitch Developer Console. Decode it only in the EBS; never copy it into frontend files.
- `TIPBOT_CHANNELS_FILE`: absolute path to a JSON file shaped like `channels.example.json`. Each key is a numeric Twitch channel ID and each value is a unique long random token for that local TipBot.
- `TWITCH_EXTENSION_ORIGIN`: `https://<extension-client-id>.ext-twitch.tv`, used as the sole CORS origin.

Optional: `TIP_REQUEST_TIMEOUT_SECONDS` (default `10`) and `TIP_RESULT_TTL_SECONDS` (default `900`). Completed operation outcomes are cached in memory for the TTL. `bot_unavailable` is never cached, so a retry with the same request ID can reach the local TipBot after reconnection; its processed-event store still prevents duplicate spending. Restart the EBS after changing the channel mapping.

Generate channel tokens locally (for example with `openssl rand -hex 32`), give each channel a different token, and restrict the files:

```bash
sudo chown root:tipbot /etc/tipbot-ebs/tipbot-ebs.env /etc/tipbot-ebs/channels.json
sudo chmod 640 /etc/tipbot-ebs/tipbot-ebs.env /etc/tipbot-ebs/channels.json
```

Do not put tokens in WebSocket URLs, logs, frontend files, examples, or source control.

## API

- `GET /health` returns only `status` and `connectedChannels`.
- `GET /api/status` requires `Authorization: Bearer <Twitch Extension JWT>` and returns `linked`/`botOnline`.
- `POST /api/tip` requires the same header and JSON `{"requestId":"<UUID>"}`. Channel and viewer IDs come only from verified JWT claims. A request ID is 16–64 ASCII letters, digits, `_`, or `-`; the supplied frontend uses UUIDs.
- `WS /ws/tipbot` requires headers `X-Channel-Id: <numeric channel ID>` and `Authorization: Bearer <channel token>`. Caddy proxies WebSocket upgrades normally. One live connection per channel is retained; a new authenticated connection replaces the stale one.

EBS to local TipBot:

```json
{"type":"consume_tip","requestId":"01234567-89ab-4def-8123-456789abcdef","channelId":"123456","viewerId":"7890"}
```

Local TipBot to EBS:

```json
{"type":"tip_result","requestId":"01234567-89ab-4def-8123-456789abcdef","outcome":"success"}
```

Allowed local outcomes are `success`, `user_not_found`, `no_balance`, `paused`, and `error`. The EBS itself can return `bot_unavailable`; it never converts a timeout/disconnect into success. Invalid/late messages are ignored. A duplicate in-flight request ID shares the original operation, and a completed replay returns its cached outcome without another command. A different request ID from the same busy viewer receives HTTP 409.

## Ubuntu 24.04 deployment instructions (do not run as root application)

Install Python 3.12 using the operating system's supported packages, create a dedicated non-login `tipbot` user, and place the project under `/opt/tipbot-ebs`. From that directory:

```bash
python3.12 -m venv .venv
.venv/bin/python -m pip install --requirement ebs/requirements.txt
```

Populate `/etc/tipbot-ebs/tipbot-ebs.env` from `.env.example` with real values outside source control. Run from the project root so the `ebs` package is importable:

```bash
.venv/bin/python -m uvicorn ebs.app:create_app --factory --host 127.0.0.1 --port 8000
```

A systemd service should use at least:

```ini
[Unit]
Description=TipBot Extension EBS
After=network-online.target

[Service]
Type=simple
User=tipbot
Group=tipbot
WorkingDirectory=/opt/tipbot-ebs
EnvironmentFile=/etc/tipbot-ebs/tipbot-ebs.env
ExecStart=/opt/tipbot-ebs/.venv/bin/python -m uvicorn ebs.app:create_app --factory --host 127.0.0.1 --port 8000
Restart=on-failure
NoNewPrivileges=true
PrivateTmp=true
ProtectSystem=strict
ProtectHome=true

[Install]
WantedBy=multi-user.target
```

Caddy terminates public HTTPS and forwards both HTTP and WSS:

```caddyfile
ebs.example.com {
    reverse_proxy 127.0.0.1:8000
}
```

Use the real public hostname in both Caddy and `extension/js/ebs-config.js`. Keep uvicorn bound to loopback and run exactly one worker: channel connections, pending operations, and replay entries are intentionally in-memory. No deployment has been performed by this change.

## Offline tests

From the project root, with the development requirements installed in an isolated venv:

```bash
python3.12 -m unittest discover -s tests/TipBot.Ebs.Tests -v
```

Tests generate only local JWTs/channel tokens and make no Twitch or live TipBot calls.
