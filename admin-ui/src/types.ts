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
  externalCallState?: string;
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
  externalCallState?: string;
  externalCallRequestId?: string | null;
}

export interface AuditLogItem {
  id: string;
  documentId: string | null;
  eventType: string;
  severity: string;
  actor: string | null;
  message: string;
  dataLeftNetwork: boolean;
  metadataJson?: string | null;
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

export interface AllowlistedFrontierPackage {
  documentId: string;
  scenarioId: string;
  category: string;
  policyNumber: string | null;
  claimNumber: string | null;
  totalAmountTry: number | null;
  complianceStatus: string;
  riskLevel: string;
  pageCount: number;
  unreadPages: number;
  piiDetectedLocally: boolean;
}

export interface FrontierPreviewResponse {
  package: AllowlistedFrontierPackage;
  rawText: string | null;
  contentDigest: string;
  policyVersion: string;
  effectivePolicy: DataEgressPolicy;
  allowed: boolean;
}

export interface FrontierEscalateResponse {
  approved: boolean;
  contentDigest: string;
  policyVersion: string;
  effectivePolicy: DataEgressPolicy;
  package: AllowlistedFrontierPackage;
  externalCallState: string;
  externalCallRequestId: string | null;
  frontierEscalationExecuted: boolean;
  frontierAnalysisSummary: string | null;
  dataLeftNetwork: boolean;
}

export interface ScenarioRole {
  id: string;
  label: string;
  minCount: number;
  maxCount: number;
  repeatingRows: boolean;
}

export interface ScenarioField {
  key: string;
  label: string;
  role: string;
  dataType: string;
  repeating: boolean;
  required: boolean;
  showInTable: boolean;
}

export interface ScenarioRuleSummary {
  id: string;
  title: string;
  operation: string;
}

export interface ScenarioSummary {
  id: string;
  version: string;
  name: string;
  description: string;
  maxEgressPolicy: string;
  roles: ScenarioRole[];
  fields: ScenarioField[];
  rules: ScenarioRuleSummary[];
}

export interface CaseListItem {
  id: string;
  title: string;
  scenarioId: string;
  scenarioVersion: string;
  processingStatus: string;
  evaluationOutcome: string;
  reviewDecision: ReviewDecision;
  documentCount: number;
  mismatchCount: number;
  unknownCount: number;
  dataLeftNetwork: boolean;
  createdAtUtc: string;
  analyzedAtUtc: string | null;
}

export interface CaseDocumentItem {
  id: string;
  documentId: string;
  role: string;
  fileName: string;
  pageCount: number;
  ocrPages: number;
  unreadPages: number;
  hasOriginalFile: boolean;
  attachedAtUtc: string;
}

export interface CaseFieldEvidenceItem {
  id: string;
  documentId: string;
  role: string;
  fieldKey: string;
  rowIndex: number | null;
  rowKey: string | null;
  rawValue: string | null;
  normalizedText: string | null;
  normalizedNumber: number | null;
  unit: string | null;
  currency: string | null;
  pageNumber: number;
  quote: string | null;
  fromOcr: boolean;
  isOverridden: boolean;
  originalRawValue: string | null;
  overriddenBy: string | null;
  overriddenAtUtc: string | null;
  overrideReason: string | null;
}

export interface CaseRuleResultItem {
  id: string;
  ruleId: string;
  ruleTitle: string;
  scenarioVersion: string;
  rowIndex: number | null;
  groupKey: string | null;
  outcome: 'NotEvaluated' | 'Pass' | 'Mismatch' | 'Unknown';
  message: string;
  expectedValue: string | null;
  actualValue: string | null;
  difference: number | null;
  unit: string | null;
  evidenceIds: string[];
  evaluatedAtUtc: string;
}

export interface CaseFieldRevisionItem {
  id: string;
  fieldEvidenceId: string;
  fieldKey: string;
  rowIndex: number | null;
  oldRawValue: string | null;
  newRawValue: string | null;
  actor: string;
  reason: string;
  scenarioVersion: string;
  revisedAtUtc: string;
}

export interface CaseDetail {
  id: string;
  title: string;
  scenarioId: string;
  scenarioVersion: string;
  processingStatus: string;
  evaluationOutcome: string;
  reviewDecision: ReviewDecision;
  processingError: string | null;
  appliedEgressPolicy: string;
  dataLeftNetwork: boolean;
  createdBy: string | null;
  reviewedBy: string | null;
  reviewedAtUtc: string | null;
  reviewNote: string | null;
  createdAtUtc: string;
  analyzedAtUtc: string | null;
  documents: CaseDocumentItem[];
  fieldEvidences: CaseFieldEvidenceItem[];
  ruleResults: CaseRuleResultItem[];
  fieldRevisions: CaseFieldRevisionItem[];
}
