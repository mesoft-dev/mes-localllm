import type { CaseDetail, CaseListItem } from './types';

/**
 * Projects a full CaseDetail mutation response into the CaseListItem shape
 * used by the left-hand cases list (matching GET /api/cases on the backend).
 */
export function toCaseListItem(detail: CaseDetail): CaseListItem {
  let mismatchCount = 0;
  let unknownCount = 0;
  for (const rule of detail.ruleResults) {
    if (rule.outcome === 'Mismatch') {
      mismatchCount += 1;
    } else if (rule.outcome === 'Unknown') {
      unknownCount += 1;
    }
  }

  return {
    id: detail.id,
    title: detail.title,
    scenarioId: detail.scenarioId,
    scenarioVersion: detail.scenarioVersion,
    processingStatus: detail.processingStatus,
    evaluationOutcome: detail.evaluationOutcome,
    reviewDecision: detail.reviewDecision,
    documentCount: detail.documents.length,
    mismatchCount,
    unknownCount,
    dataLeftNetwork: detail.dataLeftNetwork,
    createdAtUtc: detail.createdAtUtc,
    analyzedAtUtc: detail.analyzedAtUtc
  };
}

/**
 * Upserts a mutated CaseDetail into the cases list.
 * New cases are prepended (newest first, matching CreatedAtUtc DESC);
 * existing cases are updated in place.
 */
export function upsertCaseListItem(cases: CaseListItem[], detail: CaseDetail): CaseListItem[] {
  const projected = toCaseListItem(detail);
  const index = cases.findIndex((c) => c.id === projected.id);
  if (index === -1) {
    return [projected, ...cases];
  }
  return cases.map((c, i) => (i === index ? projected : c));
}
