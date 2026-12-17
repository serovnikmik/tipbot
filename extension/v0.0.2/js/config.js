(function () {
  "use strict";
  if (window.Twitch && window.Twitch.ext) {
    window.Twitch.ext.onAuthorized(function () {
      document.getElementById("config-status").textContent = "TipBot configuration is ready.";
    });
  }
}());
