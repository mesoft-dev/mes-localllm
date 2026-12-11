import type {
  AuditLogItem,
  DashboardSummary,
  DataEgressPolicy,
  DocumentDetail,
  DocumentListItem,
  SystemSettings
} from './types';

const API_BASE = (import.meta.env.VITE_API_BASE_URL as string | undefined) ?? 'http://localhost:5080';

async function request<T>(path: string, init?: RequestInit): Promise<T> {
  const res = await fetch(`${API_BASE}${path}`, init);
  if (!res.ok) {
    const text = await res.text();
    throw new Error(text || `Request failed with ${res.status}`);
  }
  return res.json() as Promise<T>;
}

export const api = {
  getDashboard: () => request<DashboardSummary>('/api/dashboard'),
  getDocuments: () => request<DocumentListItem[]>('/api/documents'),
  getDocument: (id: string) => request<DocumentDetail>(`/api/documents/${id}`),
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
  }) =>
    request<SystemSettings>('/api/settings', {
      method: 'PUT',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify(payload)
    }),
  uploadDocument: (file: File, egressPolicy: DataEgressPolicy, requestFrontierEscalation: boolean) => {
    const form = new FormData();
    form.append('file', file);
    form.append('egressPolicy', egressPolicy);
    form.append('requestFrontierEscalation', String(requestFrontierEscalation));
    return request<{ id: string }>('/api/documents/upload', {
      method: 'POST',
      body: form
    });
  }
};
