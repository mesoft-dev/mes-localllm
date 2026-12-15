// Run with: npm test (Node's own test runner; Node 22.18+ runs TypeScript directly).
import assert from 'node:assert/strict';
import { test } from 'node:test';
import { createLatestOnly } from '../src/latestOnly.ts';

/** A request whose answer arrives when the test says so, like a slow server. */
function deferred<T>() {
  let resolve!: (value: T) => void;
  const promise = new Promise<T>((r) => (resolve = r));
  return { promise, resolve };
}

test('an older search that answers last does not replace the newer results', async () => {
  const requests = createLatestOnly();
  let shown = 'nothing';
  const search = async (answer: Promise<string>) => {
    const isCurrent = requests.replace();
    const result = await answer;
    if (isCurrent()) shown = result;
  };

  const slow = deferred<string>();
  const fast = deferred<string>();
  const first = search(slow.promise); // typed "ka"
  const second = search(fast.promise); // then "kasko"

  fast.resolve('results for kasko');
  await second;
  slow.resolve('results for ka');
  await first;

  assert.equal(shown, 'results for kasko');
});

test('show more is dropped once a new search starts', () => {
  const requests = createLatestOnly();
  requests.replace();
  const moreIsCurrent = requests.extend();

  assert.equal(moreIsCurrent(), true);
  requests.replace(); // the person types again before "show more" answers
  assert.equal(moreIsCurrent(), false);
});

test('show more does not make a search in flight stale', () => {
  const requests = createLatestOnly();
  const searchIsCurrent = requests.replace();
  requests.extend();

  assert.equal(searchIsCurrent(), true);
});
