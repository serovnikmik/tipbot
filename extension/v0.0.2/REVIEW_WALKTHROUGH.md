TIPBUTTON 0.0.2 — REVIEW WALKTHROUGH AND CHANGE LOG

SUMMARY

TipButton is a playful Video Overlay button that lets viewers trigger a short alert on the broadcaster's stream without typing a chat command. It uses the broadcaster's existing TipBot mechanic and provides a more convenient, discoverable way for viewers to join the fun. Version 0.0.2 also lets the broadcaster position and resize the button through OBS.

The local TipBot is already used by another broadcaster, and viewers enjoy using the chat-based alert mechanic. TipButton provides the same action directly inside the Twitch player, so a viewer does not need to remember or type !tip.

The intended experience is entertainment and viewer participation, not a storefront. There is no product catalog, checkout, digital goods store, subscription check, or advertising in this Extension.

HOW IT WORKS

1. The viewer presses the overlay button and, if necessary, explicitly shares their Twitch identity through the standard Twitch prompt.
2. The frontend sends a random request ID and the Twitch-issued Extension JWT to the EBS.
3. The EBS validates the JWT and forwards the request through an authenticated, outbound WSS connection to the broadcaster's local TipBot.
4. TipBot performs the same idempotent operation as the existing !tip chat command and adds no more than one alert to its persistent outbox.
5. OBS displays the alert locally. The viewer does not need to install anything or log in to another website.

The EBS also distributes the button's normalized position and size. Layout data is used only to place the overlay and never blocks the alert action when unavailable.

CHANGES IN VERSION 0.0.2

Added:
- Broadcaster-controlled overlay position and size through an OBS browser-source marker.
- Initial layout retrieval through GET /api/layout and subsequent updates through Twitch broadcast PubSub.
- Revision checks for GET and PubSub messages, including stale-response protection and safe fallback geometry.

Changed:
- Visible connection/outcome text under the button has been removed for a cleaner player experience. Outcomes remain available to assistive technology through a visually hidden role="status" aria-live="polite" element.
- Layout failures no longer affect the button's alert action.

Compatibility:
- The separate 0.0.1 frontend keeps its original fixed layout and existing alert behavior.
- Existing /api/status, /api/tip, and /ws/tipbot contracts remain available. Layout is additive and does not change the meaning of existing outcomes.
- Current EBS tests cover the existing alert API and the new layout/PubSub behavior.

REVIEW ENVIRONMENT

Extension: TipButton
Version: 0.0.2
Type: Video Overlay
Review Channel: https://www.twitch.tv/nik165165test
Infrastructure health check: https://tipbot-ebs.152.228.122.220.sslip.io/health
Privacy Notice: https://tipbot-ebs.152.228.122.220.sslip.io/extension/v0.0.2/privacy.html
Terms of Use: https://tipbot-ebs.152.228.122.220.sslip.io/extension/v0.0.2/terms.html
Support: https://github.com/serovnikmik/tipbot/issues

The broadcaster's OBS, local TipBot, and EBS will be running during the scheduled hands-on review. The review channel will be live at the agreed time. No viewer download is required.

REVIEW AVAILABILITY AND CONTACT

I have a very flexible schedule and can make the review channel, OBS, and local TipBot available at almost any agreed time, including nights and for a full day or two. The stream does not need to remain live continuously while the submission is waiting in the queue; it will be live at the specific time agreed with the reviewer.

Please contact me to arrange the exact review day and time:
- Email: serovnikmik@gmail.com
- Telegram: @nikitos_meloman

I can also accommodate a review window inside 9 AM–5 PM Pacific Time or another time preferred by the reviewer.

TESTING ACCOUNTS AND DATA

- Broadcaster account: nik165165test
- Test viewer: any Twitch account included in the Testing Account Allowlist.
- New users receive a large locally configured test balance automatically. If an existing test account is used, the broadcaster can add more balance locally through Users → daily/additional "+" without any payment.
- All reviewer balances are locally provisioned test data, not purchased or donated items.

BROADCASTER VERIFICATION

1. Open the local TipBot admin and confirm that the review channel is connected to the EBS and that OBS is running.
Expected: the public health endpoint reports status: ok and the review channel is connected.

2. In OBS, create a Browser Source named exactly TipButton with URL http://127.0.0.1:18765/extension/marker.
Expected: the transparent marker displays the same inactive button image used by the Extension.

3. Use the initial marker geometry: 112×50 at X=40/Y=6, Top Left alignment, rotation 0, crop 0, Bounds Type None.
Expected: the overlay initially uses its safe default at the equivalent position on a 1920×1080 canvas.

4. Move the marker and resize it in OBS.
Expected: an open overlay updates its left, top, width, and height proportionally. A newly opened overlay receives the latest layout through GET; an already open overlay receives it through PubSub.

5. If the marker is missing or layout delivery is temporarily unavailable, press the overlay button once.
Expected: the last valid/default geometry remains in place and the alert action still works.

VIEWER TEST SCENARIOS

1. STANDARD ALERT AND IDENTITY SHARING

Open the review channel as the test viewer and press TipButton once. If Twitch presents the identity-sharing prompt, approve it explicitly.
Expected: the standard Twitch prompt is used; no external login page appears.

Press TipButton once more after identity is linked.
Expected: the button is temporarily disabled while the request is in flight and then returns to normal. Exactly one tip is consumed and exactly one alert appears in OBS. The admin's recent-tip list contains one corresponding operation. No visible outcome label is added to version 0.0.2; the outcome remains available through the screen-reader status.

2. DECLINING IDENTITY SHARING

Use a fresh unlinked test viewer or revoke identity sharing in Twitch settings. Decline or close the identity prompt and press the button again.
Expected: no tip is consumed and no alert is created. The Extension asks for identity linking again instead of using an anonymous persistent balance. Layout may still load because it does not contain private viewer data.

3. RAPID CLICKS AND RETRY SAFETY

Click the button rapidly several times while one request is pending.
Expected: parallel requests are not created by the frontend; no more than one tip is consumed for that operation and no duplicate alert is created.

If a retryable network interruption occurs, press again after the connection recovers.
Expected: the retry uses the same request ID and the same operation completes no more than once. A genuinely new click uses a new request ID.

4. EMPTY BALANCE

Set the test viewer's local balances to zero without making a payment and press the button.
Expected: the outcome is no_balance; the balance does not become negative and no alert/outbox entry is created.

Restore at least 3 locally provisioned tips for the remaining tests.

5. BROADCASTER PAUSE AND PER-USER BLOCK

Enable the broadcaster's global tip pause and press the button.
Expected: the outcome is paused; no balance is consumed and no new alert is created. The existing OBS queue is allowed to finish.

Resume tips, then apply the broadcaster's local block to the test viewer and press the button.
Expected: the outcome is blocked; no balance is consumed and no new alert is created. Existing balances and already queued alerts remain intact.

Unblock the test viewer and verify that a later valid press succeeds.

6. LOCAL BOT/EBS INTERRUPTION AND RECOVERY

Temporarily stop the local TipBot WSS connection or make the local bot unavailable, then press the button.
Expected: the result is bot_unavailable, not a successful tip. No alert is created and the failed result is not cached as a success.

Restore the connection and retry with the same request.
Expected: recovery succeeds no more than once. Other normal chat-based TipBot operation is unaffected by an Extension-specific outage.

7. VERSION COMPATIBILITY AND ACCESSIBILITY

Open the 0.0.1 frontend and perform one valid tip.
Expected: the original fixed layout and alert path still work through the current EBS.

Open 0.0.2 again and navigate the button by keyboard.
Expected: focus is visible, activation works, and the status is exposed through role="status" aria-live="polite" even though no visible label is shown.

Confirm that the frontend itself does not autoplay audio.
Expected: no audio plays inside the Extension. Any local OBS alert sound is separate from the frontend and is controlled by the broadcaster's OBS configuration.

CHAT-BASED CROSS-CHECK

The overlay button is only an alternative way to invoke the broadcaster's existing chat operation; it does not replace the chat commands.

- In the review channel chat, send !tip or !тип.
Expected: the same local TipBot operation creates one alert when the account has an available balance. Chat and Extension operations use the same balance and idempotent backend path.

- In chat, send !скокатипов.
Expected: TipBot responds in Russian with the viewer's current daily balance and additional balance. This is a read-only balance check and does not consume a tip or create an alert.

PERMISSIONS, DATA, AND COMMERCE

Identity Link / ID Share: required for a persistent viewer-specific tip balance. Anonymous viewers may receive layout but cannot spend a persistent balance.
Bits support: No.
Subscription Status: No.
Chat Capabilities: No.
Payments inside the Extension: No. The frontend has no payment or donation code and does not open DonationAlerts.
Purchases required for this review: No. All reviewer balances are provisioned locally without payment.
External balance integrations: the broadcaster's existing local TipBot can also maintain additional balances from an external donation workflow outside this Extension. That external workflow is not required for this review, and no money passes through the Extension or its EBS. No claim is made that every broadcaster's historical balance is necessarily donation-free.
Monetary value and transfer: the Extension itself does not sell, price, cash out, or transfer tips between viewers. Tips are channel-scoped and are used only for the local alert mechanic.

Data handled:
- Numeric channel ID and numeric viewer ID after explicit identity sharing.
- Random request IDs, outcomes, timestamps, and technical connection state.
- Normalized button geometry and layout revision.
- Public profile data needed to display an alert, such as display name, login, chat color, and avatar URL.

Balances and alert queues are stored locally by the broadcaster's TipBot. The EBS holds current connection/layout state and recent operation state in memory. It does not receive Twitch passwords, payment-card details, Extension secrets in frontend files, or broadcaster OAuth passwords. Identity sharing can be revoked in Twitch settings, after which new button presses are rejected until identity is shared again.

See the Privacy Notice and Terms of Use linked above for storage, retention, third-party, deletion, and usage conditions.

FRONTEND URLS USED BY THIS VERSION

- Twitch Extension Helper and Twitch-hosted static assets/CDN.
- GET https://tipbot-ebs.152.228.122.220.sslip.io/api/status
- POST https://tipbot-ebs.152.228.122.220.sslip.io/api/tip
- GET https://tipbot-ebs.152.228.122.220.sslip.io/api/layout
- Twitch broadcast PubSub through the official Extension Helper.
- No remote images, advertising trackers, analytics endpoints, or external login pages are loaded by the frontend.

KNOWN LIMITATIONS

- OBS layout reading currently supports a direct Program Scene Browser Source with Top Left alignment, rotation 0, crop 0, and Bounds None. Other OBS nesting/cropping modes retain the last valid layout instead of blocking tips.
- If the local bot is offline, the Extension returns bot_unavailable; the normal chat-based TipBot continues independently when its local host is running.
- Version 0.0.2 does not include Channel Points integration.

FUTURE ROADMAP — NOT PART OF THIS VERSION

Channel Points redemption is being considered for a later version after implementation and end-to-end testing. It is not enabled in 0.0.2 and is not required for this review. No future permission or monetization feature is requested by this version.
