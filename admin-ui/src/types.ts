export type DataEgressPolicy = 'LocalOnly' | 'RedactedFrontier' | 'AllowFrontier';

export interface DashboardSummary {
  totalDocuments: number;
  localOnlyDocuments: number;
  frontierEscalatedDocuments: number;
  compliantDocuments: number;
  flaggedDocuments: number;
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
}

export interface AuditLogItem {
  id: string;
  documentId: string | null;
  eventType: string;
  severity: string;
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
