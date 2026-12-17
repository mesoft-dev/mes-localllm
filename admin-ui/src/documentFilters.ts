import type { DocumentFilters, DocumentListItem } from './types';

export const EMPTY_FILTERS: DocumentFilters = {
  query: '',
  category: '',
  compliance: '',
  status: '',
  review: ''
};

/**
 * Builds query parameters for GET /api/documents.
 * "AwaitingReview" uses the dedicated `awaitingReview=true` filter so the queue matches
 * the dashboard's pending-review counter (Completed + Pending only).
 */
export function buildDocumentQueryParams(filters: DocumentFilters, skip = 0, take = 50): URLSearchParams {
  const params = new URLSearchParams({ skip: String(skip), take: String(take) });
  if (filters.query.trim()) params.set('query', filters.query.trim());
  if (filters.category) params.set('category', filters.category);
  if (filters.compliance) params.set('compliance', filters.compliance);
  if (filters.status) params.set('status', filters.status);

  if (filters.review === 'AwaitingReview') {
    params.set('awaitingReview', 'true');
  } else if (filters.review) {
    params.set('review', filters.review);
  }

  return params;
}

/**
 * Only completed documents can have a human review decision label shown in the panel.
 */
export function reviewDecisionLabel(doc: Pick<DocumentListItem, 'status' | 'reviewDecision'>): string | null {
  if (doc.status !== 'Completed') {
    return null;
  }
  return doc.reviewDecision === 'Pending' ? 'Awaiting review' : doc.reviewDecision;
}

export function statusOrVerdictLabel(
  doc: Pick<DocumentListItem, 'status' | 'complianceStatus' | 'riskLevel'>
): string {
  if (doc.status === 'Failed') return 'Processing failed';
  if (doc.status === 'Queued') return 'Queued';
  if (doc.status === 'Processing') return 'Processing…';
  return `${doc.complianceStatus} · ${doc.riskLevel}`;
}
