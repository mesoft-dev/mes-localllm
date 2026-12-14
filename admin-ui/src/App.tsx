import { useCallback, useEffect, useState } from 'react';
import {
  ShieldCheck,
  FileText,
  Activity,
  Settings,
  UploadCloud,
  RefreshCw,
  AlertTriangle,
  Globe,
  CheckCircle2,
  Lock
} from 'lucide-react';
import { api } from './api';
import type {
  AuditLogItem,
  DashboardSummary,
  DataEgressPolicy,
  DocumentDetail,
  DocumentListItem,
  SystemSettings
} from './types';
import { DocumentDetailDialog } from './components/DocumentDetailDialog';

type Tab = 'documents' | 'logs' | 'settings';

const POLICY_OPTIONS: DataEgressPolicy[] = ['LocalOnly', 'RedactedFrontier', 'AllowFrontier'];

function normalizePolicy(val: number | DataEgressPolicy): DataEgressPolicy {
  if (typeof val === 'number') {
    return POLICY_OPTIONS[val] ?? 'LocalOnly';
  }
  return val;
}

export default function App() {
  const [activeTab, setActiveTab] = useState<Tab>('documents');
  const [summary, setSummary] = useState<DashboardSummary | null>(null);
  const [documents, setDocuments] = useState<DocumentListItem[]>([]);
  const [logs, setLogs] = useState<AuditLogItem[]>([]);
  const [settings, setSettings] = useState<SystemSettings | null>(null);
  const [selectedDoc, setSelectedDoc] = useState<DocumentDetail | null>(null);

  const [uploadFile, setUploadFile] = useState<File | null>(null);
  const [uploadPolicy, setUploadPolicy] = useState<DataEgressPolicy>('LocalOnly');
  const [requestFrontier, setRequestFrontier] = useState(false);
  const [uploading, setUploading] = useState(false);
  const [loading, setLoading] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [settingsSavedMsg, setSettingsSavedMsg] = useState<string | null>(null);

  // Settings form state
  const [localEndpoint, setLocalEndpoint] = useState('http://localhost:11434/v1');
  const [localModel, setLocalModel] = useState('mesguard-insurance-lora');
  const [frontierEnabled, setFrontierEnabled] = useState(false);
  const [frontierEndpoint, setFrontierEndpoint] = useState('https://api.openai.com/v1');
  const [frontierModel, setFrontierModel] = useState('gpt-4o');
  const [frontierApiKey, setFrontierApiKey] = useState('');
  const [defaultPolicy, setDefaultPolicy] = useState<DataEgressPolicy>('LocalOnly');

  const loadAll = useCallback(async () => {
    setLoading(true);
    setError(null);
    try {
      const [dash, docs, auditLogs, cfg] = await Promise.all([
        api.getDashboard(),
        api.getDocuments(),
        api.getLogs(),
        api.getSettings()
      ]);
      setSummary(dash);
      setDocuments(docs);
      setLogs(auditLogs);
      setSettings(cfg);

      setLocalEndpoint(cfg.localLlmEndpoint);
      setLocalModel(cfg.localLlmModel);
      setFrontierEnabled(cfg.frontierEnabled);
      setFrontierEndpoint(cfg.frontierEndpoint);
      setFrontierModel(cfg.frontierModel);
      const norm = normalizePolicy(cfg.defaultEgressPolicy);
      setDefaultPolicy(norm);
      setUploadPolicy(norm);
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Unable to reach .NET API. Make sure backend is running on port 5080.');
    } finally {
      setLoading(false);
    }
  }, []);

  useEffect(() => {
    void loadAll();
  }, [loadAll]);

  const handleUpload = async (e: React.FormEvent) => {
    e.preventDefault();
    if (!uploadFile) return;
    setUploading(true);
    setError(null);
    try {
      const result = await api.uploadDocument(uploadFile, uploadPolicy, requestFrontier);
      setUploadFile(null);
      await loadAll();
      // Set after loadAll, which clears the error banner.
      if (result.status === 'Failed') {
        setError(result.summary ?? 'Processing failed.');
      }
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Upload failed');
    } finally {
      setUploading(false);
    }
  };

  const handleOpenDocument = async (id: string) => {
    try {
      const detail = await api.getDocument(id);
      setSelectedDoc(detail);
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Failed to load document detail');
    }
  };

  const handleSaveSettings = async (e: React.FormEvent) => {
    e.preventDefault();
    setSettingsSavedMsg(null);
    setError(null);
    try {
      const updated = await api.updateSettings({
        localLlmEndpoint: localEndpoint,
        localLlmModel: localModel,
        frontierEnabled,
        frontierEndpoint,
        frontierModel,
        frontierApiKey: frontierApiKey.trim() ? frontierApiKey.trim() : null,
        defaultEgressPolicy: defaultPolicy
      });
      setSettings(updated);
      setFrontierApiKey('');
      setSettingsSavedMsg('Settings persisted to PostgreSQL and logged in audit trail.');
      await loadAll();
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Failed to save settings');
    }
  };

  // An upload may tighten the default policy, never loosen it.
  const maxPolicyIndex = settings ? POLICY_OPTIONS.indexOf(normalizePolicy(settings.defaultEgressPolicy)) : 0;

  return (
    <div className="min-h-screen bg-slate-950 text-slate-100">
      <header className="border-b border-slate-800 bg-slate-900/70 backdrop-blur">
        <div className="mx-auto flex max-w-7xl flex-wrap items-center justify-between gap-4 px-6 py-4">
          <div className="flex items-center gap-3">
            <div className="flex h-10 w-10 items-center justify-center rounded-xl bg-emerald-500/15 text-emerald-400 ring-1 ring-emerald-500/30">
              <ShieldCheck className="h-6 w-6" />
            </div>
            <div>
              <h1 className="text-lg font-bold tracking-tight text-white">MesGuard Local LLM</h1>
              <p className="text-xs text-slate-400">
                On-Premise Insurance Document AI · LoRA + Microsoft Agent Framework ·{' '}
                <a
                  href="https://mesoft.dev"
                  target="_blank"
                  rel="noreferrer"
                  className="text-emerald-400 hover:underline"
                >
                  mesoft.dev
                </a>
              </p>
            </div>
          </div>

          <div className="flex items-center gap-3">
            <span className="inline-flex items-center gap-1.5 rounded-full bg-emerald-500/15 px-3 py-1 text-xs font-medium text-emerald-300 ring-1 ring-emerald-500/30">
              <Lock className="h-3.5 w-3.5" />
              Default Policy: {settings ? normalizePolicy(settings.defaultEgressPolicy) : 'LocalOnly'}
            </span>
            <button
              type="button"
              onClick={() => void loadAll()}
              disabled={loading}
              className="inline-flex items-center gap-1.5 rounded-lg border border-slate-700 bg-slate-800 px-3 py-1.5 text-xs font-medium text-slate-200 hover:bg-slate-700 disabled:opacity-50"
            >
              <RefreshCw className={`h-3.5 w-3.5 ${loading ? 'animate-spin' : ''}`} />
              Refresh
            </button>
          </div>
        </div>
      </header>

      <main className="mx-auto max-w-7xl space-y-6 px-6 py-6">
        {error && (
          <div className="flex items-center gap-2 rounded-xl border border-rose-500/40 bg-rose-500/10 px-4 py-3 text-sm text-rose-200">
            <AlertTriangle className="h-4 w-4 shrink-0 text-rose-400" />
            <span>{error}</span>
          </div>
        )}

        {/* KPI Cards */}
        <section className="grid gap-4 sm:grid-cols-2 lg:grid-cols-4">
          <div className="rounded-2xl border border-slate-800 bg-slate-900/60 p-5">
            <p className="text-xs font-medium text-slate-400">Total Documents</p>
            <p className="mt-2 text-3xl font-bold text-white">{summary?.totalDocuments ?? 0}</p>
            <p className="mt-1 text-xs text-slate-500">Stored in PostgreSQL</p>
          </div>
          <div className="rounded-2xl border border-emerald-500/30 bg-emerald-500/5 p-5">
            <p className="text-xs font-medium text-emerald-300">Zero Data Egress Rate</p>
            <p className="mt-2 text-3xl font-bold text-emerald-400">{summary?.zeroEgressPercentage ?? 100}%</p>
            <p className="mt-1 text-xs text-slate-400">{summary?.localOnlyDocuments ?? 0} processed 100% locally</p>
          </div>
          <div className="rounded-2xl border border-slate-800 bg-slate-900/60 p-5">
            <p className="text-xs font-medium text-slate-400">Compliant vs Flagged</p>
            <p className="mt-2 text-3xl font-bold text-white">
              {summary?.compliantDocuments ?? 0}{' '}
              <span className="text-lg font-normal text-amber-400">/ {summary?.flaggedDocuments ?? 0}</span>
            </p>
            <p className="mt-1 text-xs text-slate-500">Local Compliance Agent audit</p>
          </div>
          <div className="rounded-2xl border border-slate-800 bg-slate-900/60 p-5">
            <p className="text-xs font-medium text-slate-400">Frontier Escalations</p>
            <p className="mt-2 text-3xl font-bold text-amber-300">{summary?.frontierEscalatedDocuments ?? 0}</p>
            <p className="mt-1 text-xs text-slate-500">Opt-in advanced reasoning</p>
          </div>
        </section>

        {/* Navigation Tabs */}
        <nav className="flex gap-2 border-b border-slate-800 pb-2">
          <button
            type="button"
            onClick={() => setActiveTab('documents')}
            className={`inline-flex items-center gap-2 rounded-lg px-4 py-2 text-sm font-medium transition ${
              activeTab === 'documents'
                ? 'bg-emerald-500/15 text-emerald-300 ring-1 ring-emerald-500/30'
                : 'text-slate-400 hover:bg-slate-800 hover:text-white'
            }`}
          >
            <FileText className="h-4 w-4" /> Documents & Upload
          </button>
          <button
            type="button"
            onClick={() => setActiveTab('logs')}
            className={`inline-flex items-center gap-2 rounded-lg px-4 py-2 text-sm font-medium transition ${
              activeTab === 'logs'
                ? 'bg-emerald-500/15 text-emerald-300 ring-1 ring-emerald-500/30'
                : 'text-slate-400 hover:bg-slate-800 hover:text-white'
            }`}
          >
            <Activity className="h-4 w-4" /> Audit & Egress Logs
          </button>
          <button
            type="button"
            onClick={() => setActiveTab('settings')}
            className={`inline-flex items-center gap-2 rounded-lg px-4 py-2 text-sm font-medium transition ${
              activeTab === 'settings'
                ? 'bg-emerald-500/15 text-emerald-300 ring-1 ring-emerald-500/30'
                : 'text-slate-400 hover:bg-slate-800 hover:text-white'
            }`}
          >
            <Settings className="h-4 w-4" /> LLM & Privacy Settings
          </button>
        </nav>

        {/* Tab 1: Documents & Upload */}
        {activeTab === 'documents' && (
          <div className="space-y-6">
            <form
              onSubmit={handleUpload}
              className="rounded-2xl border border-slate-800 bg-slate-900/60 p-5"
            >
              <div className="flex flex-wrap items-end justify-between gap-4">
                <div className="min-w-[240px] flex-1">
                  <label htmlFor="pdf-file" className="block text-xs font-semibold text-slate-300">
                    Upload Turkish Insurance PDF (MesGuard Sigorta)
                  </label>
                  <input
                    id="pdf-file"
                    type="file"
                    accept=".pdf,application/pdf"
                    onChange={(e) => setUploadFile(e.target.files?.[0] ?? null)}
                    className="mt-2 block w-full rounded-lg border border-slate-700 bg-slate-950 px-3 py-2 text-sm text-slate-200 file:mr-3 file:rounded-md file:border-0 file:bg-emerald-600 file:px-3 file:py-1 file:text-xs file:font-semibold file:text-white hover:file:bg-emerald-500"
                  />
                </div>

                <div>
                  <label htmlFor="egress-policy" className="block text-xs font-semibold text-slate-300">
                    Data Egress Policy
                  </label>
                  <select
                    id="egress-policy"
                    value={uploadPolicy}
                    onChange={(e) => setUploadPolicy(e.target.value as DataEgressPolicy)}
                    className="mt-2 rounded-lg border border-slate-700 bg-slate-950 px-3 py-2 text-sm text-slate-100"
                  >
                    <option value="LocalOnly">LocalOnly (Zero Data Egress)</option>
                    <option value="RedactedFrontier" disabled={maxPolicyIndex < 1}>
                      RedactedFrontier (KVKK Masked)
                    </option>
                    <option value="AllowFrontier" disabled={maxPolicyIndex < 2}>
                      AllowFrontier (Explicit Opt-In)
                    </option>
                  </select>
                </div>

                <label className="flex items-center gap-2 pb-2 text-xs text-slate-300">
                  <input
                    type="checkbox"
                    checked={requestFrontier}
                    onChange={(e) => setRequestFrontier(e.target.checked)}
                    className="h-4 w-4 rounded border-slate-600 bg-slate-950 accent-emerald-500"
                  />
                  Request Frontier Deep Analysis
                </label>

                <button
                  type="submit"
                  disabled={!uploadFile || uploading}
                  className="inline-flex items-center gap-2 rounded-lg bg-emerald-600 px-5 py-2 text-sm font-semibold text-white hover:bg-emerald-500 disabled:cursor-not-allowed disabled:opacity-50"
                >
                  <UploadCloud className="h-4 w-4" />
                  {uploading ? 'Running Agent Workflow...' : 'Analyze PDF'}
                </button>
              </div>
            </form>

            <section className="rounded-2xl border border-slate-800 bg-slate-900/60 p-5">
              <div
                tabIndex={0}
                role="region"
                aria-labelledby="documents-table-caption"
                className="table-wrapper"
              >
                <table className="responsive-table text-left text-sm">
                  <caption id="documents-table-caption" className="mb-3 text-left text-sm font-semibold text-slate-200">
                    Processed Insurance Documents
                  </caption>
                  <thead className="bg-slate-900 text-xs tracking-wider text-slate-400 uppercase">
                    <tr>
                      <th scope="col" className="border-b border-slate-800 px-4 py-3">Document</th>
                      <th scope="col" className="border-b border-slate-800 px-4 py-3">Category</th>
                      <th scope="col" className="border-b border-slate-800 px-4 py-3">Policy / Claim</th>
                      <th scope="col" className="border-b border-slate-800 px-4 py-3">Compliance</th>
                      <th scope="col" className="border-b border-slate-800 px-4 py-3">Privacy / Egress</th>
                      <th scope="col" className="border-b border-slate-800 px-4 py-3">Actions</th>
                    </tr>
                  </thead>
                  <tbody className="divide-y divide-slate-800/80">
                    {documents.length === 0 ? (
                      <tr>
                        <td colSpan={6} className="px-4 py-8 text-center text-slate-500">
                          No documents processed yet. Upload a sample PDF from <code>ml-pipeline/data/generated_pdfs</code>.
                        </td>
                      </tr>
                    ) : (
                      documents.map((doc) => (
                        <tr key={doc.id} className="hover:bg-slate-800/40">
                          <th scope="row" className="max-w-xs bg-slate-900/95 px-4 py-3 font-medium break-all text-white">
                            {doc.fileName}
                          </th>
                          <td data-label="Category" className="px-4 py-3 text-slate-300">
                            {doc.category}
                          </td>
                          <td data-label="Policy / Claim" className="px-4 py-3 text-xs text-slate-400">
                            <div>{doc.policyNumber ?? '—'}</div>
                            <div>{doc.claimNumber ?? ''}</div>
                          </td>
                          <td data-label="Compliance" className="px-4 py-3">
                            <span
                              className={`inline-flex rounded-full px-2.5 py-0.5 text-xs font-medium ${
                                doc.status === 'Failed'
                                  ? 'bg-rose-500/15 text-rose-300'
                                  : doc.complianceStatus === 'Compliant'
                                  ? 'bg-emerald-500/15 text-emerald-300'
                                  : doc.complianceStatus === 'NonCompliant'
                                    ? 'bg-rose-500/15 text-rose-300'
                                    : 'bg-amber-500/15 text-amber-300'
                              }`}
                            >
                              {doc.status === 'Failed' ? 'Processing failed' : `${doc.complianceStatus} · ${doc.riskLevel}`}
                            </span>
                          </td>
                          <td data-label="Privacy / Egress" className="px-4 py-3">
                            {doc.dataLeftNetwork ? (
                              <span className="inline-flex items-center gap-1 text-xs text-amber-300">
                                <Globe className="h-3.5 w-3.5" /> Frontier Escalated
                              </span>
                            ) : (
                              <span className="inline-flex items-center gap-1 text-xs text-emerald-300">
                                <CheckCircle2 className="h-3.5 w-3.5" /> 100% Local
                              </span>
                            )}
                          </td>
                          <td data-label="Actions" className="px-4 py-3">
                            <button
                              type="button"
                              onClick={() => void handleOpenDocument(doc.id)}
                              className="rounded-lg border border-slate-700 px-3 py-1 text-xs font-medium text-slate-200 hover:bg-slate-800"
                            >
                              Inspect Trace
                            </button>
                          </td>
                        </tr>
                      ))
                    )}
                  </tbody>
                </table>
              </div>
            </section>
          </div>
        )}

        {/* Tab 2: Audit Logs */}
        {activeTab === 'logs' && (
          <section className="rounded-2xl border border-slate-800 bg-slate-900/60 p-5">
            <div tabIndex={0} role="region" aria-labelledby="audit-logs-caption" className="table-wrapper">
              <table className="responsive-table text-left text-sm">
                <caption id="audit-logs-caption" className="mb-3 text-left text-sm font-semibold text-slate-200">
                  Governance, Agent Execution & Data Egress Audit Logs
                </caption>
                <thead className="bg-slate-900 text-xs tracking-wider text-slate-400 uppercase">
                  <tr>
                    <th scope="col" className="border-b border-slate-800 px-4 py-3">Event</th>
                    <th scope="col" className="border-b border-slate-800 px-4 py-3">Severity</th>
                    <th scope="col" className="border-b border-slate-800 px-4 py-3">Egress</th>
                    <th scope="col" className="border-b border-slate-800 px-4 py-3">Message</th>
                    <th scope="col" className="border-b border-slate-800 px-4 py-3">Timestamp</th>
                  </tr>
                </thead>
                <tbody className="divide-y divide-slate-800/80">
                  {logs.map((log) => (
                    <tr key={log.id} className="hover:bg-slate-800/40">
                      <th scope="row" className="bg-slate-900/95 px-4 py-3 font-mono text-xs text-sky-300">
                        {log.eventType}
                      </th>
                      <td data-label="Severity" className="px-4 py-3 text-xs text-slate-300">
                        {log.severity}
                      </td>
                      <td data-label="Egress" className="px-4 py-3 text-xs">
                        {log.dataLeftNetwork ? (
                          <span className="text-amber-300">External</span>
                        ) : (
                          <span className="text-emerald-300">Local</span>
                        )}
                      </td>
                      <td data-label="Message" className="px-4 py-3 text-slate-200">
                        {log.message}
                      </td>
                      <td data-label="Timestamp" className="px-4 py-3 text-xs text-slate-400">
                        {new Date(log.createdAtUtc).toLocaleString()}
                      </td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          </section>
        )}

        {/* Tab 3: Settings */}
        {activeTab === 'settings' && (
          <form onSubmit={handleSaveSettings} className="grid gap-6 lg:grid-cols-2">
            <section className="space-y-4 rounded-2xl border border-slate-800 bg-slate-900/60 p-6">
              <h2 className="text-base font-semibold text-white">Local On-Premise LLM (LoRA)</h2>
              <p className="text-xs text-slate-400">
                All default document classification & compliance auditing runs here with zero external network calls.
              </p>

              <div>
                <label htmlFor="local-endpoint" className="block text-xs font-medium text-slate-300">
                  Local Endpoint (Ollama / vLLM OpenAI-compatible)
                </label>
                <input
                  id="local-endpoint"
                  type="url"
                  value={localEndpoint}
                  onChange={(e) => setLocalEndpoint(e.target.value)}
                  className="mt-1.5 w-full rounded-lg border border-slate-700 bg-slate-950 px-3 py-2 text-sm text-white"
                  required
                />
              </div>

              <div>
                <label htmlFor="local-model" className="block text-xs font-medium text-slate-300">
                  Local LoRA Model Name
                </label>
                <input
                  id="local-model"
                  type="text"
                  value={localModel}
                  onChange={(e) => setLocalModel(e.target.value)}
                  className="mt-1.5 w-full rounded-lg border border-slate-700 bg-slate-950 px-3 py-2 text-sm text-white"
                  required
                />
              </div>

              <div>
                <label htmlFor="default-policy" className="block text-xs font-medium text-slate-300">
                  Default Data Egress Policy
                </label>
                <select
                  id="default-policy"
                  value={defaultPolicy}
                  onChange={(e) => setDefaultPolicy(e.target.value as DataEgressPolicy)}
                  className="mt-1.5 w-full rounded-lg border border-slate-700 bg-slate-950 px-3 py-2 text-sm text-white"
                >
                  <option value="LocalOnly">LocalOnly — Strict Zero Data Egress</option>
                  <option value="RedactedFrontier">RedactedFrontier — Mask KVKK PII before Frontier</option>
                  <option value="AllowFrontier">AllowFrontier — Permit Frontier when requested</option>
                </select>
              </div>
            </section>

            <section className="space-y-4 rounded-2xl border border-slate-800 bg-slate-900/60 p-6">
              <div className="flex items-center justify-between">
                <h2 className="text-base font-semibold text-white">Optional Frontier Model Escalation</h2>
                <label className="inline-flex items-center gap-2 text-xs text-slate-300">
                  <input
                    type="checkbox"
                    checked={frontierEnabled}
                    onChange={(e) => setFrontierEnabled(e.target.checked)}
                    className="h-4 w-4 accent-emerald-500"
                  />
                  Enable Frontier
                </label>
              </div>
              <p className="text-xs text-slate-400">
                Only invoked when explicitly allowed by Data Egress Policy and a valid API key is supplied.
              </p>

              <div>
                <label htmlFor="frontier-endpoint" className="block text-xs font-medium text-slate-300">
                  Frontier API Endpoint
                </label>
                <input
                  id="frontier-endpoint"
                  type="url"
                  value={frontierEndpoint}
                  onChange={(e) => setFrontierEndpoint(e.target.value)}
                  className="mt-1.5 w-full rounded-lg border border-slate-700 bg-slate-950 px-3 py-2 text-sm text-white"
                />
              </div>

              <div>
                <label htmlFor="frontier-model" className="block text-xs font-medium text-slate-300">
                  Frontier Model
                </label>
                <input
                  id="frontier-model"
                  type="text"
                  value={frontierModel}
                  onChange={(e) => setFrontierModel(e.target.value)}
                  className="mt-1.5 w-full rounded-lg border border-slate-700 bg-slate-950 px-3 py-2 text-sm text-white"
                />
              </div>

              <div>
                <label htmlFor="frontier-key" className="block text-xs font-medium text-slate-300">
                  Frontier API Key {settings?.hasFrontierApiKey ? `(Saved: ${settings.frontierApiKeyMasked})` : ''}
                </label>
                <input
                  id="frontier-key"
                  type="password"
                  placeholder="Leave blank to keep existing key"
                  value={frontierApiKey}
                  onChange={(e) => setFrontierApiKey(e.target.value)}
                  className="mt-1.5 w-full rounded-lg border border-slate-700 bg-slate-950 px-3 py-2 text-sm text-white"
                />
              </div>

              <div className="flex items-center justify-between pt-2">
                {settingsSavedMsg ? (
                  <span className="text-xs text-emerald-400">{settingsSavedMsg}</span>
                ) : (
                  <span />
                )}
                <button
                  type="submit"
                  className="rounded-lg bg-emerald-600 px-5 py-2 text-sm font-semibold text-white hover:bg-emerald-500"
                >
                  Save Settings
                </button>
              </div>
            </section>
          </form>
        )}
      </main>

      <DocumentDetailDialog document={selectedDoc} onClose={() => setSelectedDoc(null)} />
    </div>
  );
}
