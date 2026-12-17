"use strict";

const test = require("node:test");
const assert = require("node:assert/strict");
const fs = require("node:fs");
const path = require("node:path");
const vm = require("node:vm");

const root = path.resolve(__dirname, "..");
const overlaySource = fs.readFileSync(path.join(root, "js", "overlay.js"), "utf8");
const defaultStyle = {
  left: String((40 / 1920) * 100) + "%",
  top: String((6 / 1080) * 100) + "%",
  width: String((112 / 1920) * 100) + "%",
  height: String((50 / 1080) * 100) + "%"
};

function deferred() {
  let resolve;
  let reject;
  const promise = new Promise(function (res, rej) {
    resolve = res;
    reject = rej;
  });
  return { promise, resolve, reject };
}

function response(value, status) {
  const httpStatus = status === undefined ? 200 : status;
  return {
    ok: httpStatus >= 200 && httpStatus < 300,
    status: httpStatus,
    json: function () { return Promise.resolve(value); }
  };
}

function createHarness(options) {
  const settings = options || {};
  const elements = {
    "tip-layout": { style: {} },
    "tip-button": {
      disabled: true,
      listeners: {},
      addEventListener: function (type, listener) { this.listeners[type] = listener; },
      click: function () { this.listeners.click(); }
    },
    status: { textContent: "Connecting…" }
  };
  const calls = [];
  const listeners = [];
  let authorized;
  let uuidCounter = 0;
  let idShareCount = 0;
  const helper = {
    actions: {
      requestIdShare: function () { idShareCount += 1; }
    },
    onAuthorized: function (callback) { authorized = callback; },
    onError: function () {},
    listen: function (topic, callback) { listeners.push({ topic, callback }); }
  };
  const fetchImpl = settings.fetchImpl || function () { return new Promise(function () {}); };
  const context = {
    window: {
      Twitch: { ext: helper },
      TIPBOT_EBS_BASE_URL: "https://ebs.test",
      crypto: {
        randomUUID: function () {
          uuidCounter += 1;
          return "uuid-" + uuidCounter;
        }
      }
    },
    document: { getElementById: function (id) { return elements[id]; } },
    fetch: function (url, init) {
      const call = { url, init };
      calls.push(call);
      return fetchImpl(call);
    }
  };
  vm.createContext(context);
  vm.runInContext(overlaySource, context, { filename: "overlay.js" });

  return {
    elements,
    calls,
    listeners,
    authorize: function (auth) { authorized(auth); },
    emit: function (message) { listeners[0].callback("broadcast", "application/json", message); },
    emitLayout: function (layout) { listeners[0].callback("broadcast", "application/json", JSON.stringify(layout)); },
    layoutCalls: function () { return calls.filter(function (call) { return call.url.endsWith("/api/layout"); }); },
    tipCalls: function () { return calls.filter(function (call) { return call.url.endsWith("/api/tip"); }); },
    getIdShareCount: function () { return idShareCount; }
  };
}

function flush() {
  return new Promise(function (resolve) { setImmediate(resolve); });
}

function layout(revision, overrides) {
  return Object.assign({
    type: "layout", x: 0.1, y: 0.2, width: 0.3, height: 0.4, revision
  }, overrides || {});
}

function auth(token, channelId, userId) {
  return { token, channelId: channelId || "channel-a", userId: userId || "" };
}

test("HTML/CSS keep outcomes screen-reader-only and preserve button interaction contracts", function () {
  const html = fs.readFileSync(path.join(root, "video_overlay.html"), "utf8");
  const css = fs.readFileSync(path.join(root, "css", "overlay.css"), "utf8");
  assert.match(html, /id="tip-layout" class="tip-layout"/);
  assert.match(html, /id="status" class="sr-only" role="status" aria-live="polite"/);
  assert.doesNotMatch(html, /class="status"/);
  assert.match(css, /\.tip-layout\s*\{[^}]*position:\s*absolute;[^}]*overflow:\s*visible;[^}]*pointer-events:\s*none;/s);
  assert.match(css, /\.tip-button\s*\{[^}]*width:\s*100%;[^}]*height:\s*100%;[^}]*100% 100% no-repeat;[^}]*pointer-events:\s*auto;/s);
  assert.match(css, /\.tip-button:active:not\(:disabled\)\s*\{[^}]*transform:\s*translateY\(3px\);/s);
  assert.doesNotMatch(css, /aspect-ratio/);
  assert.match(css, /\.sr-only\s*\{[^}]*clip:\s*rect\(0, 0, 0, 0\);[^}]*clip-path:\s*inset\(50%\);/s);
});

test("revision-0 fallback is immediate and first auth alone performs one layout GET", async function () {
  const initialLayout = deferred();
  const harness = createHarness({ fetchImpl: function () { return initialLayout.promise; } });
  assert.deepEqual(harness.elements["tip-layout"].style, defaultStyle);
  assert.equal(harness.calls.length, 0);
  assert.equal(harness.listeners.length, 1);
  assert.equal(harness.listeners[0].topic, "broadcast");

  harness.authorize(auth("jwt-1"));
  assert.equal(harness.layoutCalls().length, 1);
  assert.equal(harness.layoutCalls()[0].init.headers.Authorization, "Bearer jwt-1");
  assert.equal(harness.layoutCalls()[0].init.cache, "no-store");

  harness.authorize(auth("jwt-2"));
  harness.authorize(auth("jwt-3"));
  assert.equal(harness.layoutCalls().length, 1);
  assert.equal(harness.listeners.length, 1);
  initialLayout.reject(new Error("offline"));
  await flush();
  assert.deepEqual(harness.elements["tip-layout"].style, defaultStyle);
});

test("valid GET and broadcast layouts move and independently resize the wrapper", async function () {
  const harness = createHarness({
    fetchImpl: function (call) {
      if (call.url.endsWith("/api/layout")) {
        return Promise.resolve(response(layout(2, { x: 0.05, y: 0.1, width: 0.2, height: 0.15 })));
      }
      return new Promise(function () {});
    }
  });
  harness.authorize(auth("jwt"));
  await flush();
  assert.deepEqual(harness.elements["tip-layout"].style, {
    left: "5%", top: "10%", width: "20%", height: "15%"
  });

  harness.emitLayout(layout(3));
  assert.deepEqual(harness.elements["tip-layout"].style, {
    left: "10%", top: "20%", width: "30%", height: "40%"
  });
});

test("late GET and stale/conflicting PubSub revisions cannot overwrite newer geometry", async function () {
  const initialLayout = deferred();
  const harness = createHarness({ fetchImpl: function () { return initialLayout.promise; } });
  harness.authorize(auth("jwt"));
  harness.emitLayout(layout(10));
  const current = Object.assign({}, harness.elements["tip-layout"].style);

  initialLayout.resolve(response(layout(9, { x: 0.8, width: 0.1 })));
  await flush();
  assert.deepEqual(harness.elements["tip-layout"].style, current);
  harness.emitLayout(layout(9, { x: 0.7, width: 0.1 }));
  harness.emitLayout(layout(10, { x: 0.7, width: 0.1 }));
  assert.deepEqual(harness.elements["tip-layout"].style, current);

  harness.emitLayout(layout(11, { x: 0.7, width: 0.1 }));
  assert.equal(harness.elements["tip-layout"].style.left, "70%");
});

test("channel switch loads new layout and rejects the old channel's pending GET", async function () {
  const channelA = deferred();
  const channelB = deferred();
  const harness = createHarness({
    fetchImpl: function (call) {
      return call.init.headers.Authorization === "Bearer jwt-a" ? channelA.promise : channelB.promise;
    }
  });
  harness.authorize(auth("jwt-a", "channel-a"));
  harness.authorize(auth("jwt-b", "channel-b"));
  assert.equal(harness.layoutCalls().length, 2);
  assert.equal(harness.layoutCalls()[1].init.headers.Authorization, "Bearer jwt-b");
  assert.equal(harness.listeners.length, 1);
  assert.deepEqual(harness.elements["tip-layout"].style, defaultStyle);

  channelB.resolve(response(layout(5, { x: 0.2, y: 0.1, width: 0.25, height: 0.3 })));
  await flush();
  const channelBStyle = Object.assign({}, harness.elements["tip-layout"].style);
  assert.equal(channelBStyle.left, "20%");
  assert.equal(channelBStyle.width, "25%");

  channelA.resolve(response(layout(100, { x: 0.8, width: 0.1 })));
  await flush();
  assert.deepEqual(harness.elements["tip-layout"].style, channelBStyle);
});

test("malformed layout messages are ignored without changing geometry", function () {
  const harness = createHarness();
  harness.authorize(auth("jwt"));
  harness.emitLayout(layout(5));
  const current = Object.assign({}, harness.elements["tip-layout"].style);
  const invalid = [
    null,
    [],
    {},
    layout(6, { type: "other" }),
    layout(6, { x: "0.1" }),
    layout(6, { y: null }),
    layout(6, { width: true }),
    layout(6, { height: 0 }),
    layout(6, { width: -0.1 }),
    layout(6, { width: 1.1 }),
    layout(6, { x: -0.01 }),
    layout(6, { x: 1.01 }),
    layout(6, { x: 0.8, width: 0.3 }),
    layout(6, { y: 0.8, height: 0.3 }),
    layout(6, { revision: 1.5 }),
    layout(6, { revision: -1 }),
    layout(6, { revision: 9007199254740992 }),
    layout(6, { revision: "6" }),
    Object.assign(layout(6), { extra: true })
  ];
  const missing = layout(6);
  delete missing.height;
  invalid.push(missing);

  invalid.forEach(function (value) { harness.emitLayout(value); });
  harness.emit("not json");
  harness.emit(null);
  assert.deepEqual(harness.elements["tip-layout"].style, current);
});

test("malformed and failed GET preserve an already applied PubSub layout", async function () {
  const responses = [response({ nope: true }), response(layout(8, { x: 2 }))];
  const harness = createHarness({
    fetchImpl: function () { return Promise.resolve(responses.shift()); }
  });
  harness.authorize(auth("jwt"));
  await flush();
  assert.deepEqual(harness.elements["tip-layout"].style, defaultStyle);
  harness.emitLayout(layout(7));
  const current = Object.assign({}, harness.elements["tip-layout"].style);

  // A second harness models a failed initial request after a newer broadcast arrives.
  const failedGet = deferred();
  const second = createHarness({ fetchImpl: function () { return failedGet.promise; } });
  second.authorize(auth("jwt"));
  second.emitLayout(layout(7));
  failedGet.reject(new Error("network"));
  await flush();
  assert.deepEqual(second.elements["tip-layout"].style, current);
});

test("identity link, pending state, same-UUID retry and screen-reader outcomes are preserved", async function () {
  const tipRequests = [];
  const harness = createHarness({
    fetchImpl: function (call) {
      if (call.url.endsWith("/api/layout")) {
        return Promise.resolve(response(layout(0)));
      }
      if (call.url.endsWith("/api/status")) {
        return Promise.resolve(response({ botOnline: true }));
      }
      if (call.url.endsWith("/api/tip")) {
        const pending = deferred();
        tipRequests.push({ call, pending });
        return pending.promise;
      }
      throw new Error("unexpected URL");
    }
  });

  harness.authorize(auth("jwt-1"));
  await flush();
  harness.elements["tip-button"].click();
  assert.equal(harness.getIdShareCount(), 1);
  assert.equal(harness.tipCalls().length, 0);
  assert.equal(harness.elements["tip-button"].disabled, true);
  assert.equal(harness.elements.status.textContent, "Link your Twitch identity to continue.");

  harness.authorize(auth("jwt-2", "channel-a", "12345"));
  await flush();
  assert.equal(harness.layoutCalls().length, 1);
  assert.equal(harness.elements["tip-button"].disabled, false);

  harness.elements["tip-button"].click();
  assert.equal(tipRequests.length, 1);
  assert.equal(harness.elements["tip-button"].disabled, true);
  assert.equal(JSON.parse(tipRequests[0].call.init.body).requestId, "uuid-1");
  harness.elements["tip-button"].click();
  assert.equal(tipRequests.length, 1);

  tipRequests[0].pending.resolve(response(null, 503));
  await flush();
  assert.equal(harness.elements["tip-button"].disabled, false);
  assert.equal(harness.elements.status.textContent, "Request interrupted. Retry with the same request.");

  harness.elements["tip-button"].click();
  assert.equal(tipRequests.length, 2);
  assert.equal(JSON.parse(tipRequests[1].call.init.body).requestId, "uuid-1");
  tipRequests[1].pending.resolve(response({ outcome: "success" }));
  await flush();
  assert.equal(harness.elements.status.textContent, "Tip used.");
  assert.equal(harness.elements["tip-button"].disabled, false);

  harness.elements["tip-button"].click();
  assert.equal(JSON.parse(tipRequests[2].call.init.body).requestId, "uuid-2");
  tipRequests[2].pending.resolve(response({ outcome: "blocked" }));
  await flush();
  assert.equal(harness.elements.status.textContent, "You cannot use tips on this channel.");
});

test("all three independent assets retain the approved bytes", function () {
  const crypto = require("node:crypto");
  const expected = {
    "tip-button-active-112x50.png": "561b00c8abe2148301a0fc50d0ffe4cde0013592d702e45d83d5bbe2e5483ca5",
    "tip-button-inactive-112x50.png": "c7c0053e00bf76a226ad210ce52d228ead3d317b1a300f652027ba2dbc13ddf1",
    "tip-button-pressed-112x50.png": "563ebba2d0d8cbf5134e7cd5bb4271e6029c09f63d2ba75f0d4237eec88190f5"
  };
  Object.keys(expected).forEach(function (name) {
    const bytes = fs.readFileSync(path.join(root, "assets", name));
    assert.equal(crypto.createHash("sha256").update(bytes).digest("hex"), expected[name]);
  });
});
