import assert from 'node:assert/strict';
import test from 'node:test';
import {
  EMPTY_FILTERS,
  buildDocumentQueryParams,
  reviewDecisionLabel,
  statusOrVerdictLabel
} from '../src/documentFilters.ts';

test('AwaitingReview filter sends awaitingReview=true instead of raw review=Pending', () => {
  const params = buildDocumentQueryParams({ ...EMPTY_FILTERS, review: 'AwaitingReview' });
  assert.equal(params.get('awaitingReview'), 'true');
  assert.equal(params.get('review'), null);
});

test('Approved and Rejected filters send raw review parameter and Failed uses status filter', () => {
  const approved = buildDocumentQueryParams({ ...EMPTY_FILTERS, review: 'Approved' });
  assert.equal(approved.get('review'), 'Approved');
  assert.equal(approved.get('awaitingReview'), null);

  const failed = buildDocumentQueryParams({ ...EMPTY_FILTERS, status: 'Failed' });
  assert.equal(failed.get('status'), 'Failed');
});

test('reviewDecisionLabel is hidden until processing completes', () => {
  assert.equal(reviewDecisionLabel({ status: 'Queued', reviewDecision: 'Pending' }), null);
  assert.equal(reviewDecisionLabel({ status: 'Processing', reviewDecision: 'Pending' }), null);
  assert.equal(reviewDecisionLabel({ status: 'Failed', reviewDecision: 'Pending' }), null);
  assert.equal(reviewDecisionLabel({ status: 'Completed', reviewDecision: 'Pending' }), 'Awaiting review');
  assert.equal(reviewDecisionLabel({ status: 'Completed', reviewDecision: 'Approved' }), 'Approved');
  assert.equal(reviewDecisionLabel({ status: 'Completed', reviewDecision: 'Rejected' }), 'Rejected');
});

test('statusOrVerdictLabel displays processing state before completion', () => {
  assert.equal(statusOrVerdictLabel({ status: 'Queued', complianceStatus: 'Pending', riskLevel: 'Low' }), 'Queued');
  assert.equal(statusOrVerdictLabel({ status: 'Processing', complianceStatus: 'Pending', riskLevel: 'Low' }), 'Processing…');
  assert.equal(statusOrVerdictLabel({ status: 'Failed', complianceStatus: 'Pending', riskLevel: 'Low' }), 'Processing failed');
  assert.equal(statusOrVerdictLabel({ status: 'Completed', complianceStatus: 'Compliant', riskLevel: 'Low' }), 'Compliant · Low');
});
