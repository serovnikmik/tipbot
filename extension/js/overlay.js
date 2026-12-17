(function () {
  "use strict";

  const button = document.getElementById("tip-button");
  const status = document.getElementById("status");
  const twitch = window.Twitch && window.Twitch.ext;
  const ebsBaseUrl = (window.TIPBOT_EBS_BASE_URL || "").replace(/\/$/, "");

  let latestToken = null;
  let isLinked = false;
  let requestPending = false;
  let linkPending = false;
  let retryRequestId = null;

  function setStatus(message) {
    status.textContent = message;
  }

  function updateDisabled() {
    button.disabled = requestPending || linkPending;
  }

  function identityIsLinked(auth) {
    return typeof auth.userId === "string" && auth.userId.length > 0;
  }

  function refreshStatus() {
    const tokenAtStart = latestToken;
    fetch(ebsBaseUrl + "/api/status", {
      headers: { "Authorization": "Bearer " + tokenAtStart },
      cache: "no-store"
    }).then(function (response) {
      if (!response.ok) {
        throw new Error("status_failed");
      }
      return response.json();
    }).then(function (result) {
      if (tokenAtStart === latestToken && !requestPending) {
        setStatus(result.botOnline ? "Ready." : "Bot is offline.");
      }
    }).catch(function () {
      if (tokenAtStart === latestToken && !requestPending) {
        setStatus("Bot status unavailable.");
      }
    });
  }

  function outcomeText(outcome) {
    switch (outcome) {
      case "success": return "Tip used.";
      case "no_balance": return "No tips available.";
      case "user_not_found": return "Tip balance not found.";
      case "paused": return "Tips are paused.";
      case "blocked": return "You cannot use tips on this channel.";
      case "bot_unavailable": return "Bot unavailable. Try again.";
      default: return "Tip failed. Try again.";
    }
  }

  function sendTip(requestId) {
    const tokenAtStart = latestToken;
    requestPending = true;
    updateDisabled();
    setStatus("Using one tip…");

    fetch(ebsBaseUrl + "/api/tip", {
      method: "POST",
      headers: {
        "Authorization": "Bearer " + tokenAtStart,
        "Content-Type": "application/json"
      },
      body: JSON.stringify({ requestId: requestId }),
      cache: "no-store"
    }).then(function (response) {
      if (!response.ok) {
        const error = new Error("http_error");
        error.retryable = response.status >= 500 || response.status === 409;
        throw error;
      }
      return response.json();
    }).then(function (result) {
      retryRequestId = null;
      setStatus(outcomeText(result.outcome));
    }).catch(function (error) {
      // Keep the UUID after a network/server failure so retry is idempotent.
      retryRequestId = error.retryable === false ? null : requestId;
      setStatus(retryRequestId ? "Request interrupted. Retry with the same request." : "Request rejected.");
    }).finally(function () {
      requestPending = false;
      updateDisabled();
    });
  }

  button.addEventListener("click", function () {
    if (!twitch || !latestToken || requestPending || linkPending) {
      return;
    }
    if (!isLinked) {
      linkPending = true;
      updateDisabled();
      setStatus("Link your Twitch identity to continue.");
      try {
        twitch.actions.requestIdShare();
      } catch (error) {
        linkPending = false;
        updateDisabled();
        setStatus("Identity link could not be opened.");
      }
      return;
    }
    sendTip(retryRequestId || window.crypto.randomUUID());
  });

  if (!/^https:\/\//.test(ebsBaseUrl)) {
    setStatus("EBS origin is not configured.");
    button.disabled = true;
    return;
  }

  if (!twitch) {
    setStatus("Twitch Extension Helper is unavailable.");
    button.disabled = true;
    return;
  }

  twitch.onAuthorized(function (auth) {
    // Always replace the token: Twitch may rotate it between requests.
    latestToken = auth.token;
    isLinked = identityIsLinked(auth);
    linkPending = false;
    updateDisabled();
    setStatus(isLinked ? "Checking bot…" : "Click to link your Twitch identity.");
    if (isLinked) {
      refreshStatus();
    }
  });

  twitch.onError(function () {
    setStatus("Twitch extension error.");
  });
}());
