import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import test from 'node:test';

const appSource = readFileSync(fileURLToPath(new URL('../src/App.tsx', import.meta.url)), 'utf8');
const casesSource = readFileSync(
  fileURLToPath(new URL('../src/components/CasesWorkspace.tsx', import.meta.url)),
  'utf8'
);

function extractHandler(source: string, name: string): string {
  const start = source.indexOf(`const ${name} =`);
  assert.notEqual(start, -1, `Expected to find ${name}`);
  const end = source.indexOf('\n  };', start);
  assert.notEqual(end, -1, `Expected to find closing brace for ${name}`);
  return source.slice(start, end + 5);
}

test('App.tsx does not reintroduce monolithic loadAll', () => {
  assert.equal(appSource.includes('loadAll'), false, 'loadAll should stay split into targeted loaders');
});

test('App.tsx mutations perform only targeted refreshes', () => {
  const saveSettings = extractHandler(appSource, 'handleSaveSettings');
  assert.equal(saveSettings.includes('loadDashboard'), false);
  assert.equal(saveSettings.includes('loadDocuments'), false);
  assert.equal(saveSettings.includes('loadLogs'), false);
  assert.equal(saveSettings.includes('loadSettings'), false);
  assert.equal(saveSettings.includes('markLogsStale()'), true);

  const reviewDoc = extractHandler(appSource, 'handleReview');
  assert.equal(reviewDoc.includes('applyReviewedDocument'), true);
  assert.equal(reviewDoc.includes('loadDashboard()'), true);
  assert.equal(reviewDoc.includes('loadDocuments'), false);
  assert.equal(reviewDoc.includes('loadSettings'), false);
  assert.equal(reviewDoc.includes('loadLogs'), false);

  const deleteDoc = extractHandler(appSource, 'handleDelete');
  assert.equal(deleteDoc.includes('removeDeletedDocument'), true);
  assert.equal(deleteDoc.includes('loadDashboard()'), true);
  assert.equal(deleteDoc.includes('loadDocuments'), false);
  assert.equal(deleteDoc.includes('loadSettings'), false);
  assert.equal(deleteDoc.includes('loadLogs'), false);

  const uploadDoc = extractHandler(appSource, 'handleUpload');
  assert.equal(uploadDoc.includes('loadDashboard()'), true);
  assert.equal(uploadDoc.includes('loadDocuments(filtersRef.current, PAGE_SIZE)'), true);
  assert.equal(uploadDoc.includes('shownRef.current'), false);
  assert.equal(uploadDoc.includes('loadSettings'), false);
  assert.equal(uploadDoc.includes('loadLogs'), false);
});

test('CasesWorkspace.tsx loads scenarios once per mount and upserts CaseDetail on mutations', () => {
  assert.equal(casesSource.includes('loadWorkspace'), false, 'loadWorkspace full refetch must not return');
  const scenarioCalls = casesSource.match(/api\.getScenarios\(/g) ?? [];
  assert.equal(scenarioCalls.length, 1, 'api.getScenarios() should only be called once on mount');

  for (const handlerName of [
    'handleCreateCase',
    'handleAttach',
    'handleAnalyze',
    'handleSaveCorrection',
    'handleReview'
  ]) {
    const body = extractHandler(casesSource, handlerName);
    assert.equal(body.includes('upsertCaseListItem'), true, `${handlerName} should upsert CaseDetail`);
    assert.equal(body.includes('api.getCases'), false, `${handlerName} must not refetch /api/cases`);
    assert.equal(body.includes('api.getScenarios'), false, `${handlerName} must not refetch /api/scenarios`);
  }
});
