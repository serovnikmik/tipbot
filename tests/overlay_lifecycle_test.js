'use strict';

const assert = require('assert');
const fs = require('fs');
const path = require('path');
const vm = require('vm');

const html = fs.readFileSync(path.resolve(__dirname, '../overlay/index.html'), 'utf8');
const script = html.match(/<script>([\s\S]*?)<\/script>/)[1];

function element(tag) {
  const listeners = new Map();
  const classes = new Set();
  return {
    tag,
    children: [],
    parent: null,
    style: {},
    className: '',
    classList: {
      add(name) { classes.add(name); },
      remove(name) { classes.delete(name); },
      contains(name) { return classes.has(name); }
    },
    addEventListener(name, callback) { listeners.set(name, callback); },
    dispatch(name, event) { if (listeners.has(name)) listeners.get(name)(event); },
    appendChild(child) { this.append(child); },
    append(...children) {
      for (const child of children) {
        child.parent = this;
        this.children.push(child);
      }
    },
    remove() {
      if (!this.parent) return;
      this.parent.children = this.parent.children.filter(child => child !== this);
      this.parent = null;
    }
  };
}

function harness(audio) {
  let now = 0;
  let nextTimer = 1;
  const timers = new Map();
  const stage = element('div');
  const viewport = element('div');
  const completed = [];
  const snapshot = {
    active: [{ id: '77', displayName: 'viewer', broadcasterName: 'streamer', color: '#7FFF00' }],
    pending: [], holdMilliseconds: 9000, streamerAvatarUrl: '/assets/rakiyana_avatar_icon.png',
    tipSoundUrl: '/assets/Ui_coins.mp3', tipSoundVolume: 13
  };
  const context = {
    Audio: audio,
    URLSearchParams,
    location: { search: '' },
    innerWidth: 620,
    innerHeight: 804,
    document: { getElementById(id) { return id === 'stage' ? stage : viewport; }, createElement: element },
    addEventListener() {},
    setInterval() {},
    setTimeout(callback, delay) {
      const id = nextTimer++;
      timers.set(id, { callback, at: now + delay });
      return id;
    },
    clearTimeout(id) { timers.delete(id); },
    async fetch(url) {
      if (url.startsWith('/complete')) {
        completed.push(url);
        snapshot.active = [];
        return { ok: true };
      }
      return { ok: true, async json() { return snapshot; } };
    }
  };
  vm.runInNewContext(script, context);
  return {
    stage,
    completed,
    async advance(milliseconds) {
      const target = now + milliseconds;
      while (true) {
        const due = Array.from(timers.entries())
          .filter(([, timer]) => timer.at <= target)
          .sort((a, b) => a[1].at - b[1].at)[0];
        if (!due) break;
        timers.delete(due[0]);
        now = due[1].at;
        due[1].callback();
        await Promise.resolve();
        await Promise.resolve();
        await new Promise(resolve => setImmediate(resolve));
      }
      now = target;
      await Promise.resolve();
      await Promise.resolve();
      await new Promise(resolve => setImmediate(resolve));
    }
  };
}

async function verifyWithoutAnimationEvents(audio) {
  const run = harness(audio);
  await run.advance(0);
  assert.strictEqual(run.stage.children.length, 1);
  await run.advance(11000);
  assert.deepStrictEqual(run.completed, ['/complete?id=77']);
  assert.strictEqual(run.stage.children.length, 0);
}

(async () => {
  await verifyWithoutAnimationEvents(function Audio() { throw new Error('OBS audio failure'); });
  await verifyWithoutAnimationEvents(function Audio() {
    return { volume: 0, play() { return undefined; } };
  });
  console.log('Overlay lifecycle without animation events and with OBS audio failures: PASS');
})().catch(error => {
  console.error(error);
  process.exitCode = 1;
});
