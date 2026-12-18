import assert from 'node:assert/strict';
import { after, before, test } from 'node:test';
import React from 'react';
import { renderToStaticMarkup } from 'react-dom/server';
import { createServer, type ViteDevServer } from 'vite';
import {
  createLiveAnnouncerQueue,
  formatDocumentResultsAnnouncement,
  type AnnouncementPoliteness
} from '../src/liveAnnouncerQueue.ts';

function createFakeScheduler() {
  let nextId = 1;
  const tasks = new Map<number, () => void>();

  return {
    schedule(cb: () => void, _delayMs: number) {
      const id = nextId++;
      tasks.set(id, cb);
      return id as unknown as ReturnType<typeof setTimeout>;
    },
    cancel(handle: ReturnType<typeof setTimeout>) {
      tasks.delete(handle as unknown as number);
    },
    flushAll() {
      const pending = Array.from(tasks.entries());
      tasks.clear();
      for (const [, cb] of pending) {
        cb();
      }
    },
    pendingCount() {
      return tasks.size;
    }
  };
}

test('createLiveAnnouncerQueue clears before writing so repeated identical errors announce both times', () => {
  const scheduler = createFakeScheduler();
  const events: Array<{ politeness: AnnouncementPoliteness; message: string }> = [];
  const queue = createLiveAnnouncerQueue(
    (politeness, message) => events.push({ politeness, message }),
    { schedule: scheduler.schedule, cancel: scheduler.cancel }
  );

  queue.announce('The file is too large. The limit is 30 MB.', 'assertive');
  scheduler.flushAll();

  queue.announce('The file is too large. The limit is 30 MB.', 'assertive');
  scheduler.flushAll();

  assert.deepEqual(events, [
    { politeness: 'assertive', message: '' },
    { politeness: 'assertive', message: 'The file is too large. The limit is 30 MB.' },
    { politeness: 'assertive', message: '' },
    { politeness: 'assertive', message: 'The file is too large. The limit is 30 MB.' }
  ]);
});

test('createLiveAnnouncerQueue isolates polite and assertive channels and supersedes rapid same-channel updates', () => {
  const scheduler = createFakeScheduler();
  const state: Record<AnnouncementPoliteness, string> = { polite: '', assertive: '' };
  const queue = createLiveAnnouncerQueue(
    (politeness, message) => {
      state[politeness] = message;
    },
    { schedule: scheduler.schedule, cancel: scheduler.cancel }
  );

  queue.announce('First status', 'polite');
  queue.announce('Second status', 'polite');
  queue.announce('Upload failed', 'assertive');

  // Only one timer per channel should remain pending.
  assert.equal(scheduler.pendingCount(), 2);

  scheduler.flushAll();

  assert.equal(state.polite, 'Second status');
  assert.equal(state.assertive, 'Upload failed');
});

test('createLiveAnnouncerQueue ignores blank messages and cancels pending timers on dispose', () => {
  const scheduler = createFakeScheduler();
  const events: Array<{ politeness: AnnouncementPoliteness; message: string }> = [];
  const queue = createLiveAnnouncerQueue(
    (politeness, message) => events.push({ politeness, message }),
    { schedule: scheduler.schedule, cancel: scheduler.cancel }
  );

  queue.announce('   ', 'polite');
  assert.equal(events.length, 0);
  assert.equal(scheduler.pendingCount(), 0);

  queue.announce('Settings saved.', 'polite');
  assert.equal(scheduler.pendingCount(), 1);
  queue.dispose();
  assert.equal(scheduler.pendingCount(), 0);
});

test('formatDocumentResultsAnnouncement produces clear full sentences', () => {
  assert.equal(formatDocumentResultsAnnouncement(12, 48, true), 'Showing 12 of 48 documents.');
  assert.equal(formatDocumentResultsAnnouncement(1, 1, false), 'Showing 1 of 1 document.');
  assert.equal(formatDocumentResultsAnnouncement(0, 0, true), 'No documents match your search.');
  assert.equal(formatDocumentResultsAnnouncement(0, 0, false), 'Showing 0 of 0 documents.');
});

let viteServer: ViteDevServer;

before(async () => {
  viteServer = await createServer({
    // No HMR websocket: the test must not bind port 24678 next to a running dev server.
    server: { middlewareMode: true, hmr: false },
    appType: 'custom',
    logLevel: 'silent'
  });
});

after(async () => {
  await viteServer.close();
});

test('LiveAnnouncerProvider mounts persistent sr-only polite and assertive live regions at startup', async () => {
  const { LiveAnnouncerProvider } = await viteServer.ssrLoadModule('/src/components/LiveAnnouncer.tsx');

  const html = renderToStaticMarkup(
    React.createElement(LiveAnnouncerProvider, null, React.createElement('div', null, 'App body'))
  );

  assert.match(
    html,
    /<div[^>]*role="status"[^>]*aria-live="polite"[^>]*aria-atomic="true"[^>]*class="sr-only"[^>]*><\/div>/
  );
  assert.match(
    html,
    /<div[^>]*role="alert"[^>]*aria-live="assertive"[^>]*aria-atomic="true"[^>]*class="sr-only"[^>]*><\/div>/
  );
});

test('StatusBanner preserves visual styling without duplicating ARIA live roles on the visual node', async () => {
  const { StatusBanner } = await viteServer.ssrLoadModule('/src/components/StatusBanner.tsx');

  const errorHtml = renderToStaticMarkup(
    React.createElement(StatusBanner, { variant: 'error', message: 'Upload failed' })
  );
  assert.match(errorHtml, /border-rose-500\/40/);
  assert.match(errorHtml, /Upload failed/);
  assert.doesNotMatch(errorHtml, /role="(alert|status)"/);
  assert.doesNotMatch(errorHtml, /aria-live=/);
  assert.match(errorHtml, /aria-hidden="true"/);

  const noticeHtml = renderToStaticMarkup(
    React.createElement(StatusBanner, { variant: 'notice', message: 'Local results shown.' })
  );
  assert.match(noticeHtml, /border-amber-500\/40/);
  assert.match(noticeHtml, /Local results shown\./);
  assert.doesNotMatch(noticeHtml, /role="(alert|status)"/);
  assert.doesNotMatch(noticeHtml, /aria-live=/);
});

test('App initial loading screen renders polite status attributes alongside pre-mounted live regions', async () => {
  const { default: App } = await viteServer.ssrLoadModule('/src/App.tsx');

  const html = renderToStaticMarkup(React.createElement(App));

  // The loading text sits in #5's PageShell as a <p>, so accept either element.
  assert.match(html, /<(div|p)[^>]*role="status"[^>]*aria-live="polite"[^>]*>\s*Loading…\s*<\/\1>/);
  assert.match(html, /data-live-announcer="polite"/);
  assert.match(html, /data-live-announcer="assertive"/);
});
