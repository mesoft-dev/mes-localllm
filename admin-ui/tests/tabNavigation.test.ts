import assert from 'node:assert/strict';
import test from 'node:test';
import { getNextTabIndex, getTabId, getTabPanelId } from '../src/tabNavigation.ts';

test('ArrowRight moves to next tab and wraps from last to first', () => {
  assert.equal(getNextTabIndex('ArrowRight', 0, 4), 1);
  assert.equal(getNextTabIndex('ArrowRight', 2, 4), 3);
  assert.equal(getNextTabIndex('ArrowRight', 3, 4), 0);
});

test('ArrowLeft moves to previous tab and wraps from first to last', () => {
  assert.equal(getNextTabIndex('ArrowLeft', 3, 4), 2);
  assert.equal(getNextTabIndex('ArrowLeft', 1, 4), 0);
  assert.equal(getNextTabIndex('ArrowLeft', 0, 4), 3);
});

test('Home and End jump to first and last tabs', () => {
  assert.equal(getNextTabIndex('Home', 2, 4), 0);
  assert.equal(getNextTabIndex('End', 1, 4), 3);
});

test('unrelated keys and empty tablists return null', () => {
  assert.equal(getNextTabIndex('Tab', 0, 4), null);
  assert.equal(getNextTabIndex('Enter', 1, 4), null);
  assert.equal(getNextTabIndex('ArrowDown', 1, 4), null);
  assert.equal(getNextTabIndex('ArrowRight', 0, 0), null);
});

test('getTabId and getTabPanelId produce distinct paired IDs', () => {
  assert.equal(getTabId('admin-nav', 'documents'), 'admin-nav-tab-documents');
  assert.equal(getTabPanelId('admin-nav', 'documents'), 'admin-nav-panel-documents');
});
