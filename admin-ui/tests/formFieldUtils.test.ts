import assert from 'node:assert/strict';
import test from 'node:test';
import { buildDescribedBy } from '../src/formFieldUtils.ts';

test('buildDescribedBy returns undefined when no IDs are active', () => {
  assert.equal(buildDescribedBy(undefined, null, false, ''), undefined);
  assert.equal(buildDescribedBy('   '), undefined);
});

test('buildDescribedBy joins multiple IDs into a space-separated list', () => {
  assert.equal(buildDescribedBy('hint-1', 'error-1'), 'hint-1 error-1');
  assert.equal(buildDescribedBy('hint-1', false, 'form-error'), 'hint-1 form-error');
});

test('buildDescribedBy splits multi-token strings and deduplicates tokens', () => {
  assert.equal(buildDescribedBy('hint-1 error-1', 'error-1 extra-2'), 'hint-1 error-1 extra-2');
});
