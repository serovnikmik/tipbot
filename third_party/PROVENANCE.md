# Upstream provenance

- Project: `play-code-live/streamer.bot-donationAlerts`
- Repository: https://github.com/play-code-live/streamer.bot-donationAlerts
- Release/tag: `v1.1.0`
- Commit: `bee077bb4320fd25ef067643f307988ab4d912fd`
- License: MIT; upstream copyright and license are preserved unchanged in `streamer.bot-donationAlerts/LICENSE`.
- Source checkout: `streamer.bot-donationAlerts/`, detached at the commit above. Local changes are limited to `integration.cs`, its README OAuth permission instructions, and donation regression documentation; the Git object database retains every pristine input.

## Verified release asset

- URL: https://github.com/play-code-live/streamer.bot-donationAlerts/releases/download/v1.1.0/install.sb
- Saved as `release-v1.1.0/install.sb`.
- Expected and measured SHA256: `78086c76bafe37fc5b66658e6e2f1a91e5fc1016ba1a336783c2082c432fbea9`.
- GitHub release metadata is preserved as `release-v1.1.0/github-release.json`; `SHA256SUMS` supports an independent recheck.

## Local patch scope

The local `integration.cs` patch adds stable donation identity/timestamp arguments, invariant numeric formatting, the Custom Alerts scope and sender, serialized token refresh with one 401 retry, shared API pacing, baseline-before-subscribe plus post-subscribe reconciliation, retryable converted-amount validation, Any-plus-range routing, and rate-limited history paging with a persisted defensive-cap gap. Its OAuth listener permits one in-flight flow, uses an identity-checked one-shot 120-second timer, and disposes timer/listener state safely so stale callbacks cannot close newer listeners. Existing custom trigger IDs and service action/code names are retained. No configuration, license, or live Streamer.bot file was modified.

The patched import is built only from the verified release asset and the local patched `integration.cs` by `../tools/build_patched_sb.py`. Upstream application credentials remain embedded in the upstream/import code as released; they are not reproduced in documentation or command output. No tokens were read, created, or used.
