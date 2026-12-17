(function () {
  "use strict";

  const layoutElement = document.getElementById("tip-layout");
  const button = document.getElementById("tip-button");
  const status = document.getElementById("status");
  const twitch = window.Twitch && window.Twitch.ext;
  const ebsBaseUrl = (window.TIPBOT_EBS_BASE_URL || "").replace(/\/$/, "");
  const layoutFields = ["type", "x", "y", "width", "height", "revision"];
  const defaultLayout = Object.freeze({
    type: "layout",
    x: 40 / 1920,
    y: 6 / 1080,
    width: 112 / 1920,
    height: 50 / 1080,
    revision: 0
  });

  let latestToken = null;
  let isLinked = false;
  let requestPending = false;
  let linkPending = false;
  let retryRequestId = null;
  let hasAuthorized = false;
  let currentChannelId = null;
  let channelGeneration = 0;
  let layoutRevision = 0;

  function renderLayout(layout) {
    layoutElement.style.left = String(layout.x * 100) + "%";
    layoutElement.style.top = String(layout.y * 100) + "%";
    layoutElement.style.width = String(layout.width * 100) + "%";
    layoutElement.style.height = String(layout.height * 100) + "%";
  }

  function resetLayout() {
    layoutRevision = 0;
    renderLayout(defaultLayout);
  }

  function validLayout(value) {
    if (!value || typeof value !== "object" || Array.isArray(value)) {
      return false;
    }
    const keys = Object.keys(value);
    if (keys.length !== layoutFields.length || !layoutFields.every(function (field) {
      return Object.prototype.hasOwnProperty.call(value, field);
    })) {
      return false;
    }
    if (value.type !== "layout" || !Number.isSafeInteger(value.revision) || value.revision < 0) {
      return false;
    }
    const numericFields = ["x", "y", "width", "height"];
    if (!numericFields.every(function (field) {
      return typeof value[field] === "number" && Number.isFinite(value[field]);
    })) {
      return false;
    }
    return value.x >= 0 && value.x <= 1 &&
      value.y >= 0 && value.y <= 1 &&
      value.width > 0 && value.width <= 1 &&
      value.height > 0 && value.height <= 1 &&
      value.x + value.width <= 1 && value.y + value.height <= 1;
  }

  function acceptLayout(value, generation) {
    if (generation !== channelGeneration || !validLayout(value) || value.revision <= layoutRevision) {
      return;
    }
    layoutRevision = value.revision;
    renderLayout(value);
  }

  function loadLayout(token, generation) {
    fetch(ebsBaseUrl + "/api/layout", {
      headers: { "Authorization": "Bearer " + token },
      cache: "no-store"
    }).then(function (response) {
      if (!response.ok) {
        throw new Error("layout_failed");
      }
      return response.json();
    }).then(function (result) {
      acceptLayout(result, generation);
    }).catch(function () {
      // A layout failure never clears the current/default geometry or blocks tips.
    });
  }

  // Render the immutable revision-0 fallback before Helper authorization or network I/O.
  resetLayout();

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

  // The Helper survives JWT refreshes; register this global listener only once.
  twitch.listen("broadcast", function (target, contentType, message) {
    if (typeof message !== "string") {
      return;
    }
    try {
      acceptLayout(JSON.parse(message), channelGeneration);
    } catch (error) {
      // Malformed PubSub payloads are ignored without affecting tipping.
    }
  });

  twitch.onAuthorized(function (auth) {
    const firstAuthorization = !hasAuthorized;
    const nextChannelId = typeof auth.channelId === "string" ? auth.channelId : "";
    const channelChanged = firstAuthorization || nextChannelId !== currentChannelId;
    if (channelChanged) {
      currentChannelId = nextChannelId;
      channelGeneration += 1;
      resetLayout();
    }
    hasAuthorized = true;

    // Always replace the token: Twitch may rotate it between requests.
    latestToken = auth.token;
    isLinked = identityIsLinked(auth);
    linkPending = false;
    updateDisabled();
    setStatus(isLinked ? "Checking bot…" : "Click to link your Twitch identity.");
    if (channelChanged) {
      loadLayout(auth.token, channelGeneration);
    }
    if (isLinked) {
      refreshStatus();
    }
  });

  twitch.onError(function () {
    setStatus("Twitch extension error.");
  });
}());
