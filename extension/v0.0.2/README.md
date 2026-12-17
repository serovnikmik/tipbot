# TipButton Twitch Video Overlay frontend 0.0.2

Independent vanilla HTML/CSS/JS frontend for Extension version **0.0.2**. It has no framework, bundler, chat command, Bits, payment, or DonationAlerts code. The three approved 112×50 PNG assets are byte-identical copies of the 0.0.1 assets.

## Version 0.0.2 behavior

- The only visible viewer control is the button. Outcomes and connection messages remain available to assistive technology through a visually hidden `role="status" aria-live="polite"` element.
- Before authorization or network access, the wrapper uses immutable revision-0 geometry `(x=40/1920, y=6/1080, width=112/1920, height=50/1080)`. Thus the fallback is exactly **40×6 px, 112×50 px on a 1920×1080 canvas**.
- The wrapper is absolutely positioned with percentage `left`, `top`, `width`, and `height`. The inner button fills it and stretches each PNG with `background-size:100% 100%`; non-uniform resizing is intentional. Only the button receives pointer events. Focus outlines are not clipped, and pressed `translateY(3px)` remains on the button rather than the wrapper.
- The first `onAuthorized` callback performs exactly one JWT-authenticated `GET /api/layout`. Token refreshes update the JWT used by status/tip requests but do not repeat that GET. One global `Twitch.ext.listen("broadcast")` subscription receives subsequent layouts and is never duplicated by a refresh.
- Layout payloads have exactly `type`, `x`, `y`, `width`, `height`, and `revision`. JavaScript rejects wrong types, non-finite/non-number geometry, out-of-range rectangles, extra/missing fields, and revisions that are not non-negative safe integers. A layout is applied only when its revision is newer than the current channel layout.
- GET and PubSub updates share the same revision gate. A late GET cannot overwrite a newer PubSub update. A channel change restores the fallback and advances a generation so an old channel's pending GET is ignored. Failed or malformed GET responses preserve the current/default geometry and never block tips.
- Identity sharing, pending-button disabling, UUID creation, same-UUID retry after network/retryable failures, `/api/status`, `/api/tip`, and all existing outcome messages are unchanged from 0.0.1. Layout fetch/listen failures do not affect the tip path.
- The additive layout behavior is limited to this frontend tree. The 0.0.1 frontend remains separate and continues using its original fallback and API contracts.

## Configure before upload

1. Confirm the public HTTPS EBS origin in `js/ebs-config.js`. This value is public configuration, not a secret. Never put the Extension secret or TipBot channel tokens in frontend files.
2. In the Twitch Developer Console, configure a **Video Overlay** Extension with viewer page `video_overlay.html` and config page `config.html`. Upload the contents of this `v0.0.2/` directory as the asset root, including `assets/`, `css/`, and `js/`.
3. Add the same HTTPS EBS origin to Twitch's **allowlist for URL fetching**, without a wildcard. Set the EBS `TWITCH_EXTENSION_ORIGIN` to exactly `https://<extension-client-id>.ext-twitch.tv`.
4. Enable Extension identity link/ID Share. The button calls `requestIdShare()` for an unlinked viewer. Anonymous viewers can receive layout but cannot send tips.
5. Keep the Helper as the first script in both HTML files. Application JavaScript remains external for CSP compatibility.

The config page has no broadcaster-editable fields. OBS/TipBot owns layout geometry; the EBS distributes it through initial GET and Twitch broadcast PubSub. No JWT, layout, UUID, or request state is written to local storage.

## Local checks

```sh
node --check js/overlay.js
node --check js/config.js
node --check js/ebs-config.js
node --test tests/overlay.test.js
```

The tests use Node's `vm` with mock Helper, DOM, and fetch implementations; no browser, Twitch connection, EBS, or real tip is required. Opening hosted viewer behavior still requires the Twitch Extension Helper and HTTPS context.
