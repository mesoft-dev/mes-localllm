import assert from 'node:assert/strict';
import test from 'node:test';
import { toCaseListItem, upsertCaseListItem } from '../src/caseListState.ts';
import type { CaseDetail, CaseListItem } from '../src/types.ts';

function makeCaseDetail(overrides: Partial<CaseDetail> = {}): CaseDetail {
  return {
    id: 'case-1',
    title: 'Hasar Dosyası #2026-041',
    scenarioId: 'insurance-claim',
    scenarioVersion: '1.0',
    processingStatus: 'Completed',
    evaluationOutcome: 'Mismatch',
    reviewDecision: 'Pending',
    processingError: null,
    appliedEgressPolicy: 'LocalOnly',
    dataLeftNetwork: false,
    createdBy: 'admin',
    reviewedBy: null,
    reviewedAtUtc: null,
    reviewNote: null,
    createdAtUtc: '2026-12-10T09:00:00Z',
    analyzedAtUtc: '2026-12-10T09:01:00Z',
    documents: [
      {
        id: 'cd-1',
        documentId: 'doc-1',
        role: 'policy',
        fileName: 'policy.pdf',
        pageCount: 3,
        ocrPages: 0,
        unreadPages: 0,
        hasOriginalFile: true,
        attachedAtUtc: '2026-12-10T09:00:10Z'
      },
      {
        id: 'cd-2',
        documentId: 'doc-2',
        role: 'invoice',
        fileName: 'invoice.pdf',
        pageCount: 1,
        ocrPages: 0,
        unreadPages: 0,
        hasOriginalFile: true,
        attachedAtUtc: '2026-12-10T09:00:20Z'
      }
    ],
    fieldEvidences: [],
    ruleResults: [
      {
        id: 'r-1',
        ruleId: 'rule-pass',
        ruleTitle: 'Policy active',
        scenarioVersion: '1.0',
        rowIndex: null,
        groupKey: null,
        outcome: 'Pass',
        message: 'Active',
        expectedValue: 'Active',
        actualValue: 'Active',
        difference: null,
        unit: null,
        evidenceIds: [],
        evaluatedAtUtc: '2026-12-10T09:01:00Z'
      },
      {
        id: 'r-2',
        ruleId: 'rule-mismatch-1',
        ruleTitle: 'Total limit',
        scenarioVersion: '1.0',
        rowIndex: null,
        groupKey: null,
        outcome: 'Mismatch',
        message: 'Exceeds limit',
        expectedValue: '10000',
        actualValue: '12500',
        difference: 2500,
        unit: 'TRY',
        evidenceIds: [],
        evaluatedAtUtc: '2026-12-10T09:01:00Z'
      },
      {
        id: 'r-3',
        ruleId: 'rule-unknown-1',
        ruleTitle: 'Plate check',
        scenarioVersion: '1.0',
        rowIndex: null,
        groupKey: null,
        outcome: 'Unknown',
        message: 'Missing plate',
        expectedValue: null,
        actualValue: null,
        difference: null,
        unit: null,
        evidenceIds: [],
        evaluatedAtUtc: '2026-12-10T09:01:00Z'
      }
    ],
    fieldRevisions: [],
    ...overrides
  };
}

test('toCaseListItem projects CaseDetail fields and counts accurately', () => {
  const item = toCaseListItem(makeCaseDetail());
  assert.deepEqual(item, {
    id: 'case-1',
    title: 'Hasar Dosyası #2026-041',
    scenarioId: 'insurance-claim',
    scenarioVersion: '1.0',
    processingStatus: 'Completed',
    evaluationOutcome: 'Mismatch',
    reviewDecision: 'Pending',
    documentCount: 2,
    mismatchCount: 1,
    unknownCount: 1,
    dataLeftNetwork: false,
    createdAtUtc: '2026-12-10T09:00:00Z',
    analyzedAtUtc: '2026-12-10T09:01:00Z'
  });
});

test('upsertCaseListItem prepends a newly created case at the top of the list', () => {
  const existing: CaseListItem[] = [toCaseListItem(makeCaseDetail({ id: 'case-1', title: 'Older' }))];
  const created = makeCaseDetail({
    id: 'case-2',
    title: 'Newer',
    documents: [],
    ruleResults: [],
    processingStatus: 'Queued',
    evaluationOutcome: 'NotEvaluated',
    analyzedAtUtc: null
  });

  const next = upsertCaseListItem(existing, created);
  assert.deepEqual(
    next.map((c) => c.id),
    ['case-2', 'case-1']
  );
  assert.equal(next[0].documentCount, 0);
  assert.equal(next[0].mismatchCount, 0);
});

test('upsertCaseListItem updates an existing case in place without reordering', () => {
  const existing: CaseListItem[] = [
    toCaseListItem(makeCaseDetail({ id: 'case-2', title: 'Top' })),
    toCaseListItem(makeCaseDetail({ id: 'case-1', title: 'Second', reviewDecision: 'Pending' }))
  ];
  const reviewed = makeCaseDetail({ id: 'case-1', title: 'Second', reviewDecision: 'Approved' });

  const next = upsertCaseListItem(existing, reviewed);
  assert.deepEqual(
    next.map((c) => c.id),
    ['case-2', 'case-1']
  );
  assert.equal(next[1].reviewDecision, 'Approved');
});
