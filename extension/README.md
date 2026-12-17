# Twitch Video Overlay Extension frontend

Human-readable vanilla HTML/CSS/JS; no framework, bundler, chat command, Bits, payment, or DonationAlerts code. The three approved 112×50 assets were copied unchanged from `design/twitch-tip-button/v2` into `assets/`.

## Review Walkthrough

Перед подготовкой любой новой версии обязательно использовать внутренний стандарт **`WALKTHROUGH_GUIDE_RU.md`**: пошаговые тесты, live availability, privacy/commerce disclosures и multi-version EBS compatibility.

## Configure before upload

1. In `js/ebs-config.js`, replace `https://ebs.example.com` with the public HTTPS EBS origin. This value is public configuration, not a secret. Never put the Extension secret or TipBot channel tokens in any frontend file.
2. In the Twitch Developer Console, create/configure a **Video Overlay** Extension and use:
   - Viewer page: `video_overlay.html`
   - Config page: `config.html`
   - Extension assets root: the contents of this `extension/` directory (including `assets/`, `css/`, and `js/`).
3. Add the same HTTPS EBS origin to Twitch's **allowlist for URL fetching**. Do not use a wildcard.
4. Configure the EBS `TWITCH_EXTENSION_ORIGIN` as exactly `https://<extension-client-id>.ext-twitch.tv`; it must match the Twitch-hosted viewer origin for CORS.
5. Enable the Extension identity link/ID Share capability. The button calls `requestIdShare()` when the viewer is unlinked. Anonymous viewers cannot send tips.
6. Upload the files as the hosted Extension asset bundle through Twitch's normal version/upload workflow. Keep the Helper as the first script in both HTML files; all application JavaScript remains external for CSP compatibility.

The overlay stores only the latest `onAuthorized` JWT in memory and uses it for status/tip requests. It disables the button during identity-link and HTTP operations. Each new operation uses `crypto.randomUUID()`. After a network or retryable server failure, the next click reuses that UUID so the EBS/local `ConsumeTip` event ID remains idempotent. No JWT or request state is written to local storage.

The config page is deliberately a placeholder: this MVP has no broadcaster-configurable fields. Local bot availability is shown with concise status text; a timeout or offline bot is never shown as a successful tip.

## Local checks

The UI requires the Twitch Extension Helper and hosted HTTPS context, so opening the HTML directly only checks layout. JavaScript syntax can be checked locally with `node --check js/overlay.js`, `node --check js/ebs-config.js`, and `node --check js/config.js` when Node is installed.
