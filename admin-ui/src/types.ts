export type DataEgressPolicy = 'LocalOnly' | 'RedactedFrontier' | 'AllowFrontier';

export type ReviewDecision = 'Pending' | 'Approved' | 'Rejected';

export interface AuthStatus {
  authenticated: boolean;
  username: string | null;
  setupRequired: boolean;
}

export interface DocumentFilters {
  query: string;
  category: string;
  compliance: string;
  status: string;
  review: string;
}

export interface DocumentListPage {
  items: DocumentListItem[];
  total: number;
}

export interface DashboardSummary {
  totalDocuments: number;
  localOnlyDocuments: number;
  frontierEscalatedDocuments: number;
  compliantDocuments: number;
  flaggedDocuments: number;
  pendingReviewDocuments: number;
  zeroEgressPercentage: number;
  categoryBreakdown: Record<string, number>;
}

export interface DocumentListItem {
  id: string;
  fileName: string;
  category: string;
  classificationConfidence: number;
  policyNumber: string | null;
  claimNumber: string | null;
  totalAmountTry: number | null;
  complianceStatus: string;
  riskLevel: string;
  status: string;
  dataLeftNetwork: boolean;
  piiDetected: boolean;
  frontierEscalationRecommended: boolean;
  frontierEscalationExecuted: boolean;
  uploadedAtUtc: string;
  processedAtUtc: string | null;
  isDuplicate: boolean;
  reviewDecision: ReviewDecision;
}

export interface AgentStepLog {
  id: string;
  stepOrder: number;
  agentName: string;
  executionTarget: string;
  modelName: string;
  dataLeftNetwork: boolean;
  durationMs: number;
  succeeded: boolean;
  outputValid?: boolean;
  validationError?: string | null;
  errorMessage: string | null;
  outputJson: string;
  executedAtUtc: string;
}

export interface DocumentDetail {
  id: string;
  fileName: string;
  fileSizeBytes: number;
  pageCount: number;
  category: string;
  classificationConfidence: number;
  policyNumber: string | null;
  claimNumber: string | null;
  totalAmountTry: number | null;
  complianceStatus: string;
  riskLevel: string;
  status: string;
  summary: string | null;
  findings: string[];
  appliedEgressPolicy: string;
  dataLeftNetwork: boolean;
  piiDetected: boolean;
  piiRedactedCount: number;
  frontierEscalationRecommended: boolean;
  frontierEscalationExecuted: boolean;
  frontierAnalysisSummary: string | null;
  extractedTextPreview: string;
  uploadedAtUtc: string;
  processedAtUtc: string | null;
  agentSteps: AgentStepLog[];
  reviewDecision: ReviewDecision;
  reviewedBy: string | null;
  reviewedAtUtc: string | null;
  reviewNote: string | null;
  ocrPages: number;
  unreadPages: number;
  hasOriginalFile: boolean;
  /** Why approving needs a note, by the API's own rule; null when it does not. */
  approvalNoteReason: string | null;
  isDuplicate?: boolean;
  duplicateOfId?: string | null;
  duplicateOfFileName?: string | null;
  duplicateOfUploadedAtUtc?: string | null;
}

export interface AuditLogItem {
  id: string;
  documentId: string | null;
  eventType: string;
  severity: string;
  actor: string | null;
  message: string;
  dataLeftNetwork: boolean;
  metadataJson: string;
  createdAtUtc: string;
}

export interface SystemSettings {
  localLlmEndpoint: string;
  localLlmModel: string;
  frontierEnabled: boolean;
  frontierEndpoint: string;
  frontierModel: string;
  hasFrontierApiKey: boolean;
  frontierApiKeyMasked: string | null;
  defaultEgressPolicy: number | DataEgressPolicy;
  updatedAtUtc: string;
}
