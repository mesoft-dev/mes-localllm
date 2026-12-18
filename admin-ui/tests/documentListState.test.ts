import assert from 'node:assert/strict';
import test from 'node:test';
import { EMPTY_FILTERS } from '../src/documentFilters.ts';
import {
  applyReviewedDocument,
  matchesDocumentReviewFilter,
  removeDeletedDocument
} from '../src/documentListState.ts';
import type { DocumentDetail, DocumentListItem, DocumentListPage } from '../src/types.ts';

function makeListItem(overrides: Partial<DocumentListItem> = {}): DocumentListItem {
  return {
    id: 'doc-1',
    fileName: 'policy.pdf',
    category: 'Policy',
    classificationConfidence: 0.96,
    policyNumber: 'POL-100',
    claimNumber: null,
    totalAmountTry: 12500,
    complianceStatus: 'Compliant',
    riskLevel: 'Low',
    status: 'Completed',
    dataLeftNetwork: false,
    piiDetected: false,
    frontierEscalationRecommended: false,
    frontierEscalationExecuted: false,
    uploadedAtUtc: '2026-12-01T10:00:00Z',
    processedAtUtc: '2026-12-01T10:00:05Z',
    isDuplicate: false,
    reviewDecision: 'Pending',
    externalCallState: 'None',
    ...overrides
  };
}

function makeDetail(overrides: Partial<DocumentDetail> = {}): DocumentDetail {
  return {
    id: 'doc-1',
    fileName: 'policy.pdf',
    fileSizeBytes: 2048,
    pageCount: 2,
    category: 'Policy',
    classificationConfidence: 0.96,
    policyNumber: 'POL-100',
    claimNumber: null,
    totalAmountTry: 12500,
    complianceStatus: 'Compliant',
    riskLevel: 'Low',
    status: 'Completed',
    summary: 'Verified policy',
    findings: [],
    appliedEgressPolicy: 'LocalOnly',
    dataLeftNetwork: false,
    piiDetected: false,
    piiRedactedCount: 0,
    frontierEscalationRecommended: false,
    frontierEscalationExecuted: false,
    frontierAnalysisSummary: null,
    extractedTextPreview: 'Preview',
    uploadedAtUtc: '2026-12-01T10:00:00Z',
    processedAtUtc: '2026-12-01T10:00:05Z',
    agentSteps: [],
    reviewDecision: 'Approved',
    reviewedBy: 'admin',
    reviewedAtUtc: '2026-12-01T10:05:00Z',
    reviewNote: 'Looks good',
    ocrPages: 0,
    unreadPages: 0,
    hasOriginalFile: true,
    approvalNoteReason: null,
    isDuplicate: false,
    externalCallState: 'None',
    ...overrides
  };
}

test('matchesDocumentReviewFilter handles empty, AwaitingReview, and explicit decisions', () => {
  assert.equal(matchesDocumentReviewFilter({ status: 'Completed', reviewDecision: 'Approved' }, ''), true);
  assert.equal(matchesDocumentReviewFilter({ status: 'Completed', reviewDecision: 'Pending' }, 'AwaitingReview'), true);
  assert.equal(matchesDocumentReviewFilter({ status: 'Queued', reviewDecision: 'Pending' }, 'AwaitingReview'), false);
  assert.equal(matchesDocumentReviewFilter({ status: 'Completed', reviewDecision: 'Approved' }, 'AwaitingReview'), false);
  assert.equal(matchesDocumentReviewFilter({ status: 'Completed', reviewDecision: 'Approved' }, 'Approved'), true);
  assert.equal(matchesDocumentReviewFilter({ status: 'Completed', reviewDecision: 'Rejected' }, 'Approved'), false);
});

test('applyReviewedDocument patches the row in place when active filters still match', () => {
  const page: DocumentListPage = {
    items: [makeListItem({ id: 'doc-1', reviewDecision: 'Pending' }), makeListItem({ id: 'doc-2', fileName: 'claim.pdf' })],
    total: 120
  };
  const updated = applyReviewedDocument(page, makeDetail({ id: 'doc-1', reviewDecision: 'Approved' }), EMPTY_FILTERS);

  assert.equal(updated.total, 120);
  assert.equal(updated.items.length, 2);
  assert.equal(updated.items[0].reviewDecision, 'Approved');
  assert.equal(updated.items[1].id, 'doc-2');
});

test('applyReviewedDocument drops the row and decrements total when review filter excludes it', () => {
  const page: DocumentListPage = {
    items: [makeListItem({ id: 'doc-1', reviewDecision: 'Pending' }), makeListItem({ id: 'doc-2', reviewDecision: 'Pending' })],
    total: 5
  };
  const updated = applyReviewedDocument(
    page,
    makeDetail({ id: 'doc-1', reviewDecision: 'Approved' }),
    { ...EMPTY_FILTERS, review: 'AwaitingReview' }
  );

  assert.equal(updated.total, 4);
  assert.deepEqual(
    updated.items.map((d) => d.id),
    ['doc-2']
  );
});

test('applyReviewedDocument returns unchanged page when document is not in loaded items', () => {
  const page: DocumentListPage = {
    items: [makeListItem({ id: 'doc-2' })],
    total: 10
  };
  const updated = applyReviewedDocument(page, makeDetail({ id: 'doc-999', reviewDecision: 'Rejected' }), EMPTY_FILTERS);
  assert.equal(updated, page);
});

test('removeDeletedDocument removes the row and decrements total without going below zero', () => {
  const page: DocumentListPage = {
    items: [makeListItem({ id: 'doc-1' }), makeListItem({ id: 'doc-2' })],
    total: 2
  };
  const afterFirst = removeDeletedDocument(page, 'doc-1');
  assert.equal(afterFirst.total, 1);
  assert.deepEqual(
    afterFirst.items.map((d) => d.id),
    ['doc-2']
  );

  const afterMissing = removeDeletedDocument(afterFirst, 'doc-missing');
  assert.equal(afterMissing, afterFirst);

  const zeroTotal = removeDeletedDocument({ items: [makeListItem({ id: 'doc-2' })], total: 0 }, 'doc-2');
  assert.equal(zeroTotal.total, 0);
  assert.equal(zeroTotal.items.length, 0);
});
