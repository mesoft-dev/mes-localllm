import type { DocumentDetail, DocumentFilters, DocumentListItem, DocumentListPage } from './types';

/**
 * Matches the backend GET /api/documents review filter semantics.
 * "AwaitingReview" corresponds to Completed documents with a Pending decision.
 */
export function matchesDocumentReviewFilter(
  doc: Pick<DocumentListItem, 'status' | 'reviewDecision'>,
  reviewFilter: string
): boolean {
  if (!reviewFilter) {
    return true;
  }
  if (reviewFilter === 'AwaitingReview') {
    return doc.status === 'Completed' && doc.reviewDecision === 'Pending';
  }
  return doc.reviewDecision === reviewFilter;
}

/**
 * Applies a reviewed DocumentDetail to the loaded document page.
 * If an active review filter excludes the updated document, it is removed and total is decremented.
 * Otherwise the existing row is patched in place.
 */
export function applyReviewedDocument(
  page: DocumentListPage,
  detail: DocumentDetail,
  filters: Pick<DocumentFilters, 'review'>
): DocumentListPage {
  const index = page.items.findIndex((item) => item.id === detail.id);
  if (index === -1) {
    return page;
  }

  if (!matchesDocumentReviewFilter(detail, filters.review)) {
    return {
      items: page.items.filter((item) => item.id !== detail.id),
      total: Math.max(0, page.total - 1)
    };
  }

  const existing = page.items[index];
  const patched: DocumentListItem = {
    ...existing,
    fileName: detail.fileName,
    category: detail.category,
    classificationConfidence: detail.classificationConfidence,
    policyNumber: detail.policyNumber,
    claimNumber: detail.claimNumber,
    totalAmountTry: detail.totalAmountTry,
    complianceStatus: detail.complianceStatus,
    riskLevel: detail.riskLevel,
    status: detail.status,
    dataLeftNetwork: detail.dataLeftNetwork,
    piiDetected: detail.piiDetected,
    frontierEscalationRecommended: detail.frontierEscalationRecommended,
    frontierEscalationExecuted: detail.frontierEscalationExecuted,
    uploadedAtUtc: detail.uploadedAtUtc,
    processedAtUtc: detail.processedAtUtc,
    isDuplicate: detail.isDuplicate ?? existing.isDuplicate,
    reviewDecision: detail.reviewDecision,
    externalCallState: detail.externalCallState ?? existing.externalCallState
  };

  return {
    items: page.items.map((item, i) => (i === index ? patched : item)),
    total: page.total
  };
}

/**
 * Removes a deleted document from the loaded document page and decrements total.
 */
export function removeDeletedDocument(page: DocumentListPage, deletedId: string): DocumentListPage {
  const nextItems = page.items.filter((item) => item.id !== deletedId);
  if (nextItems.length === page.items.length) {
    return page;
  }
  return {
    items: nextItems,
    total: Math.max(0, page.total - 1)
  };
}
