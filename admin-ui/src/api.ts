import { buildDocumentQueryParams } from './documentFilters';
import type {
  AuditLogItem,
  AuthStatus,
  CaseDetail,
  CaseListItem,
  DashboardSummary,
  DataEgressPolicy,
  DocumentDetail,
  DocumentFilters,
  DocumentListPage,
  FrontierEscalateResponse,
  FrontierPreviewResponse,
  ReviewDecision,
  ScenarioSummary,
  SystemSettings
} from './types';

export const API_BASE = (import.meta.env.VITE_API_BASE_URL as string | undefined) ?? 'http://localhost:5080';

/** An answer the server gave with an error status. 401 means the session has ended. */
export class ApiError extends Error {
  constructor(
    message: string,
    readonly status: number
  ) {
    super(message);
  }
}

async function request<T>(path: string, init?: RequestInit): Promise<T> {
  let res: Response;
  try {
    // The session cookie is set by the API, which is on another port.
    res = await fetch(`${API_BASE}${path}`, { ...init, credentials: 'include' });
  } catch {
    throw new Error(`Cannot reach the backend at ${API_BASE}. Check that it is running, then press Refresh.`);
  }
  if (!res.ok) {
    const text = await res.text();
    let message = text;
    try {
      message = (JSON.parse(text) as { error?: string }).error ?? text;
    } catch {
      // Not a JSON error body; show it as it is.
    }
    throw new ApiError(message || `Request failed with ${res.status}`, res.status);
  }
  return res.json() as Promise<T>;
}

const json = (method: string, body: unknown): RequestInit => ({
  method,
  headers: { 'Content-Type': 'application/json' },
  body: JSON.stringify(body)
});

export const api = {
  getAuthStatus: () => request<AuthStatus>('/api/auth/status'),
  setupAccount: (username: string, password: string) => request<AuthStatus>('/api/auth/setup', json('POST', { username, password })),
  login: (username: string, password: string) => request<AuthStatus>('/api/auth/login', json('POST', { username, password })),
  logout: () => request<AuthStatus>('/api/auth/logout', { method: 'POST' }),
  changePassword: (currentPassword: string, newPassword: string) =>
    request<{ changed: boolean }>('/api/auth/password', json('POST', { currentPassword, newPassword })),

  getDashboard: () => request<DashboardSummary>('/api/dashboard'),
  getDocuments: (filters: DocumentFilters, skip = 0, take = 50) => {
    const params = buildDocumentQueryParams(filters, skip, take);
    return request<DocumentListPage>(`/api/documents?${params}`);
  },
  getDocument: (id: string) => request<DocumentDetail>(`/api/documents/${id}`),
  documentFileUrl: (id: string) => `${API_BASE}/api/documents/${id}/file`,
  reviewDocument: (id: string, decision: ReviewDecision, note: string) =>
    request<{ decision: string }>(`/api/documents/${id}/review`, json('POST', { decision, note })),
  deleteDocument: (id: string, reason?: string) => {
    const query = reason?.trim() ? `?reason=${encodeURIComponent(reason.trim())}` : '';
    return request<{ deleted: boolean }>(`/api/documents/${id}${query}`, { method: 'DELETE' });
  },
  getLogs: () => request<AuditLogItem[]>('/api/logs?take=100'),
  getSettings: () => request<SystemSettings>('/api/settings'),
  updateSettings: (payload: {
    localLlmEndpoint: string;
    localLlmModel: string;
    frontierEnabled: boolean;
    frontierEndpoint: string;
    frontierModel: string;
    frontierApiKey: string | null;
    defaultEgressPolicy: DataEgressPolicy;
  }) => request<SystemSettings>('/api/settings', json('PUT', payload)),
  uploadDocument: (
    file: File,
    egressPolicy: DataEgressPolicy,
    idempotencyKey?: string
  ) => {
    const form = new FormData();
    form.append('file', file);
    form.append('egressPolicy', egressPolicy);
    const headers: Record<string, string> = {};
    if (idempotencyKey) {
      headers['Idempotency-Key'] = idempotencyKey;
    }
    return request<{ id: string; status: string; summary: string | null; frontierEscalationExecuted: boolean }>('/api/documents/upload', {
      method: 'POST',
      headers,
      body: form
    });
  },
  getFrontierPreview: (id: string, egressPolicy?: DataEgressPolicy) => {
    const query = egressPolicy ? `?egressPolicy=${encodeURIComponent(egressPolicy)}` : '';
    return request<FrontierPreviewResponse>(`/api/documents/${id}/frontier-preview${query}`);
  },
  escalateToFrontier: (
    id: string,
    contentDigest: string,
    policyVersion: string,
    egressPolicy?: DataEgressPolicy
  ) =>
    request<FrontierEscalateResponse>(
      `/api/documents/${id}/frontier-escalate`,
      json('POST', { contentDigest, policyVersion, egressPolicy })
    ),

  getScenarios: () => request<ScenarioSummary[]>('/api/scenarios'),
  getCases: (scenarioId?: string) => {
    const query = scenarioId ? `?scenarioId=${encodeURIComponent(scenarioId)}` : '';
    return request<CaseListItem[]>(`/api/cases${query}`);
  },
  createCase: (scenarioId: string, title?: string, scenarioVersion?: string) =>
    request<CaseDetail>('/api/cases', json('POST', { scenarioId, scenarioVersion, title })),
  getCase: (id: string) => request<CaseDetail>(`/api/cases/${id}`),
  attachCaseDocument: (caseId: string, role: string, file: File) => {
    const form = new FormData();
    form.append('role', role);
    form.append('file', file);
    return request<CaseDetail>(`/api/cases/${caseId}/documents`, {
      method: 'POST',
      body: form
    });
  },
  analyzeCase: (caseId: string) => request<CaseDetail>(`/api/cases/${caseId}/analyze`, { method: 'POST' }),
  correctCaseField: (
    caseId: string,
    evidenceId: string,
    payload: { rawValue: string | null; unit?: string | null; currency?: string | null; reason: string }
  ) => request<CaseDetail>(`/api/cases/${caseId}/fields/${evidenceId}`, json('PATCH', payload)),
  reviewCase: (caseId: string, decision: ReviewDecision, note: string) =>
    request<CaseDetail>(`/api/cases/${caseId}/review`, json('POST', { decision, note }))
};
