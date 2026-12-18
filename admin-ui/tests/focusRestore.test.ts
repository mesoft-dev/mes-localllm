import assert from 'node:assert/strict';
import test from 'node:test';
import { pickPostDeleteTargetId } from '../src/focusRestore.ts';

test('pickPostDeleteTargetId selects the next row when deleting a middle or first row', () => {
  const items = [{ id: 'doc-1' }, { id: 'doc-2' }, { id: 'doc-3' }];
  assert.equal(pickPostDeleteTargetId(items, 'doc-2'), 'doc-3');
  assert.equal(pickPostDeleteTargetId(items, 'doc-1'), 'doc-2');
});

test('pickPostDeleteTargetId selects the previous row when deleting the last row', () => {
  const items = [{ id: 'doc-1' }, { id: 'doc-2' }, { id: 'doc-3' }];
  assert.equal(pickPostDeleteTargetId(items, 'doc-3'), 'doc-2');
});

test('pickPostDeleteTargetId returns null for a single-row or empty list', () => {
  assert.equal(pickPostDeleteTargetId([{ id: 'only-doc' }], 'only-doc'), null);
  assert.equal(pickPostDeleteTargetId([], 'only-doc'), null);
});

test('pickPostDeleteTargetId returns null when the deleted ID is not in the list', () => {
  const items = [{ id: 'doc-1' }, { id: 'doc-2' }];
  assert.equal(pickPostDeleteTargetId(items, 'missing-doc'), null);
});
