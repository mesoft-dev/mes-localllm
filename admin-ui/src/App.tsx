import { useCallback, useEffect, useRef, useState } from 'react';
import {
  ShieldCheck,
  FileText,
  Activity,
  Settings,
  UploadCloud,
  RefreshCw,
  Globe,
  CheckCircle2,
  Lock,
  LogOut,
  Search,
  Layers
} from 'lucide-react';
import { Icon } from './components/Icon';
import { ApiError, api } from './api';
import type {
  AuditLogItem,
  AuthStatus,
  DashboardSummary,
  DataEgressPolicy,
  DocumentDetail,
  DocumentFilters,
  DocumentListItem,
  DocumentListPage,
  ReviewDecision,
  SystemSettings
} from './types';
import { DocumentDetailDialog } from './components/DocumentDetailDialog';
import { LoginScreen } from './components/LoginScreen';
import { AccountSection } from './components/AccountSection';
import { CasesWorkspace } from './components/CasesWorkspace';
import { ResponsiveDataTable } from './components/ResponsiveDataTable';
import { PageShell } from './components/PageShell';
import { LiveAnnouncerProvider, useLiveAnnouncer } from './components/LiveAnnouncer';
import { StatusBanner } from './components/StatusBanner';
import { Tabs, TabPanel, type TabItem } from './components/Tabs';
import { EMPTY_FILTERS, reviewDecisionLabel, statusOrVerdictLabel } from './documentFilters';
import { pickPostDeleteTargetId } from './focusRestore';
import { applyReviewedDocument, removeDeletedDocument } from './documentListState';
import { createLatestOnly } from './latestOnly';
import { loadAuditLogs } from './auditLogs';
import { formatDocumentResultsAnnouncement } from './liveAnnouncerQueue';

type Tab = 'cases' | 'documents' | 'logs' | 'settings';

const PRIMARY_TABS: readonly TabItem<Tab>[] = [
  { id: 'cases', label: 'Cases & Scenarios', icon: <Icon icon={Layers} className="h-4 w-4" /> },
  { id: 'documents', label: 'Documents & Upload', icon: <Icon icon={FileText} className="h-4 w-4" /> },
  { id: 'logs', label: 'Audit & Egress Logs', icon: <Icon icon={Activity} className="h-4 w-4" /> },
  { id: 'settings', label: 'LLM & Privacy Settings', icon: <Icon icon={Settings} className="h-4 w-4" /> }
];

const POLICY_OPTIONS: DataEgressPolicy[] = ['LocalOnly', 'RedactedFrontier', 'AllowFrontier'];

function normalizePolicy(val: number | DataEgressPolicy): DataEgressPolicy {
  if (typeof val === 'number') {
    return POLICY_OPTIONS[val] ?? 'LocalOnly';
  }
  return val;
}

const PAGE_SIZE = 50;

function MainApp({ username, onSignedOut }: { username: string; onSignedOut: () => void }) {
  const [activeTab, setActiveTab] = useState<Tab>('documents');
  const [summary, setSummary] = useState<DashboardSummary | null>(null);
  const [docPage, setDocPage] = useState<DocumentListPage>({ items: [], total: 0 });
  const documents = docPage.items;
  const docTotal = docPage.total;
  const [filters, setFilters] = useState<DocumentFilters>(EMPTY_FILTERS);
  const filtersRef = useRef(filters);
  filtersRef.current = filters;
  const shownRef = useRef(0);
  // The filters the list on screen was loaded with; "Show more" continues that list.
  const shownFiltersRef = useRef(filters);
  // Answers to older list requests are dropped, so a slow one cannot overwrite a newer search.
  const listRequests = useRef(createLatestOnly());
  const filtersMounted = useRef(false);
  const loadingMoreRef = useRef(false);
  const [loadingMore, setLoadingMore] = useState(false);
  const onSignedOutRef = useRef(onSignedOut);
  onSignedOutRef.current = onSignedOut;
  const [logs, setLogs] = useState<AuditLogItem[]>([]);
  const [logsRestricted, setLogsRestricted] = useState(false);
  const logsLoadedRef = useRef(false);
  const logsStaleRef = useRef(false);
  const [casesRefreshToken, setCasesRefreshToken] = useState(0);
  const [settings, setSettings] = useState<SystemSettings | null>(null);
  const [selectedDoc, setSelectedDoc] = useState<DocumentDetail | null>(null);
  const rowButtonRefs = useRef<Map<string, HTMLButtonElement>>(new Map());
  const docSearchRef = useRef<HTMLInputElement>(null);
  const tableRegionRef = useRef<HTMLDivElement>(null);
  const pendingDeleteFocusRef = useRef<{
    deletedId: string;
    targetId: string | null;
    previousDocuments: DocumentListItem[];
  } | null>(null);

  const [uploadFile, setUploadFile] = useState<File | null>(null);
  const uploadIdempotencyKey = useRef<string | null>(null);
  const [uploadPolicy, setUploadPolicy] = useState<DataEgressPolicy>('LocalOnly');
  const { announce } = useLiveAnnouncer();
  const bannerSeqRef = useRef(0);
  const [uploading, setUploading] = useState(false);
  const [loading, setLoading] = useState(false);
  const [error, setError] = useState<{ text: string; key: number } | null>(null);
  const [settingsSavedMsg, setSettingsSavedMsg] = useState<string | null>(null);
  const [notice, setNotice] = useState<{ text: string; key: number } | null>(null);
  const [uploadSeconds, setUploadSeconds] = useState(0);
  const [settingsDirty, setSettingsDirty] = useState(false);
  // Refs so that loaders see the current values without being recreated.
  const settingsDirtyRef = useRef(false);
  const lastDefaultPolicy = useRef<DataEgressPolicy | null>(null);
  const fileInput = useRef<HTMLInputElement>(null);

  const markSettingsDirty = (dirty: boolean) => {
    settingsDirtyRef.current = dirty;
    setSettingsDirty(dirty);
  };

  // Settings form state
  const [localEndpoint, setLocalEndpoint] = useState('http://localhost:11434/v1');
  const [localModel, setLocalModel] = useState('mesguard-insurance-lora');
  const [frontierEnabled, setFrontierEnabled] = useState(false);
  const [frontierEndpoint, setFrontierEndpoint] = useState('https://api.openai.com/v1');
  const [frontierModel, setFrontierModel] = useState('gpt-4o');
  const [frontierApiKey, setFrontierApiKey] = useState('');
  const [defaultPolicy, setDefaultPolicy] = useState<DataEgressPolicy>('LocalOnly');

  const showError = useCallback((text: string) => {
    bannerSeqRef.current += 1;
    setError({ text, key: bannerSeqRef.current });
  }, []);

  const showNotice = useCallback((text: string) => {
    bannerSeqRef.current += 1;
    setNotice({ text, key: bannerSeqRef.current });
  }, []);

  // An ended session sends the person back to the sign-in screen; anything else is shown as an error.
  const fail = useCallback(
    (err: unknown, fallback: string) => {
      if (err instanceof ApiError && err.status === 401) {
        onSignedOutRef.current();
        return;
      }
      showError(err instanceof Error ? err.message : fallback);
    },
    [showError]
  );

  const markLogsStale = useCallback(() => {
    logsStaleRef.current = true;
  }, []);

  const applySettings = useCallback((cfg: SystemSettings) => {
    setSettings(cfg);
    const norm = normalizePolicy(cfg.defaultEgressPolicy);
    // Do not overwrite a form the user is still editing.
    if (!settingsDirtyRef.current) {
      setLocalEndpoint(cfg.localLlmEndpoint);
      setLocalModel(cfg.localLlmModel);
      setFrontierEnabled(cfg.frontierEnabled);
      setFrontierEndpoint(cfg.frontierEndpoint);
      setFrontierModel(cfg.frontierModel);
      setDefaultPolicy(norm);
    }
    // Keep the upload choice unless the default itself changed.
    if (lastDefaultPolicy.current !== norm) {
      lastDefaultPolicy.current = norm;
      setUploadPolicy(norm);
    }
  }, []);

  const loadDashboard = useCallback(async () => {
    try {
      const dash = await api.getDashboard();
      setSummary(dash);
    } catch (err) {
      fail(err, 'Unable to reach the backend.');
    }
  }, [fail]);

  const loadDocuments = useCallback(
    async (requestFilters: DocumentFilters = filtersRef.current, take: number = PAGE_SIZE, fallback = 'Unable to reach the backend.') => {
      const isCurrent = listRequests.current.replace();
      try {
        const docs = await api.getDocuments(requestFilters, 0, take);
        if (isCurrent()) {
          setDocPage({ items: docs.items, total: docs.total });
          shownRef.current = docs.items.length;
          shownFiltersRef.current = requestFilters;
          return docs;
        }
      } catch (err) {
        if (isCurrent()) fail(err, fallback);
      }
      return undefined;
    },
    [fail]
  );

  const loadLogs = useCallback(async () => {
    try {
      // #32: a Specialist gets 403 here; show the restricted notice instead of an error.
      const auditResult = await loadAuditLogs(() => api.getLogs());
      setLogs(auditResult.logs);
      setLogsRestricted(auditResult.restricted);
      logsLoadedRef.current = true;
      logsStaleRef.current = false;
    } catch (err) {
      fail(err, 'Unable to reach the backend.');
    }
  }, [fail]);

  const loadSettings = useCallback(async () => {
    try {
      const cfg = await api.getSettings();
      applySettings(cfg);
    } catch (err) {
      fail(err, 'Unable to reach the backend.');
    }
  }, [applySettings, fail]);

  useEffect(() => {
    shownRef.current = docPage.items.length;
  }, [docPage.items.length]);

  useEffect(() => {
    let active = true;
    setLoading(true);
    setError(null);
    void Promise.all([
      loadDashboard(),
      loadDocuments(filtersRef.current, PAGE_SIZE),
      loadSettings()
    ]).finally(() => {
      if (active) setLoading(false);
    });
    return () => {
      active = false;
    };
  }, [loadDashboard, loadDocuments, loadSettings]);

  // Fetch audit logs lazily when the user opens the Logs tab or after a mutation marks them stale.
  useEffect(() => {
    if (activeTab !== 'logs') return;
    if (logsLoadedRef.current && !logsStaleRef.current) return;
    let active = true;
    setLoading(true);
    setError(null);
    void loadLogs().finally(() => {
      if (active) setLoading(false);
    });
    return () => {
      active = false;
    };
  }, [activeTab, loadLogs]);

  const handleRefresh = useCallback(async () => {
    setLoading(true);
    setError(null);
    try {
      const tasks: Promise<unknown>[] = [loadDashboard()];
      if (activeTab === 'documents') {
        tasks.push(loadDocuments(filtersRef.current, Math.max(PAGE_SIZE, shownRef.current)));
      } else if (activeTab === 'logs') {
        tasks.push(loadLogs());
      } else if (activeTab === 'settings') {
        tasks.push(loadSettings());
      } else if (activeTab === 'cases') {
        setCasesRefreshToken((n) => n + 1);
      }
      await Promise.all(tasks);
    } finally {
      setLoading(false);
    }
  }, [activeTab, loadDashboard, loadDocuments, loadLogs, loadSettings]);

  // Searching and filtering ask the server again, a moment after the last keystroke.
  useEffect(() => {
    if (!filtersMounted.current) {
      filtersMounted.current = true;
      return;
    }
    const timer = window.setTimeout(() => {
      shownRef.current = 0;
      void loadDocuments(filters, PAGE_SIZE, 'Search failed').then((page) => {
        if (!page) return;
        const hasActiveFilters = Object.values(filters).some((v) => v.trim() !== '');
        announce(formatDocumentResultsAnnouncement(page.items.length, page.total, hasActiveFilters), 'polite');
      });
    }, 300);
    return () => window.clearTimeout(timer);
  }, [filters, loadDocuments, announce]);

  const loadMore = async () => {
    // One page at a time: two requests from the same offset would add the same page twice.
    if (loadingMoreRef.current) return;
    loadingMoreRef.current = true;
    setLoadingMore(true);
    const isCurrent = listRequests.current.extend();
    try {
      const page = await api.getDocuments(shownFiltersRef.current, documents.length, PAGE_SIZE);
      if (!isCurrent()) return;
      // A new upload shifts the offsets, so the next page can repeat rows already shown.
      setDocPage((current) => {
        const shown = new Set(current.items.map((d) => d.id));
        const merged = [...current.items, ...page.items.filter((d) => !shown.has(d.id))];
        shownRef.current = merged.length;
        return { items: merged, total: page.total };
      });
    } catch (err) {
      fail(err, 'Could not load more documents');
    } finally {
      loadingMoreRef.current = false;
      setLoadingMore(false);
    }
  };

  const hasFilters = Object.values(filters).some((v) => v.trim() !== '');

  // The file box is remounted empty after a tab switch, so forget the old choice too.
  useEffect(() => {
    setUploadFile(null);
    uploadIdempotencyKey.current = null;
    pendingDeleteFocusRef.current = null;
  }, [activeTab]);

  useEffect(() => {
    const pending = pendingDeleteFocusRef.current;
    if (!pending || selectedDoc !== null) return;
    if (documents === pending.previousDocuments && documents.some((d) => d.id === pending.deletedId)) {
      return;
    }

    pendingDeleteFocusRef.current = null;

    const targetBtn =
      (pending.targetId ? rowButtonRefs.current.get(pending.targetId) : undefined) ??
      (documents[0] ? rowButtonRefs.current.get(documents[0].id) : undefined);

    if (targetBtn?.isConnected) {
      targetBtn.focus();
    } else if (docSearchRef.current?.isConnected) {
      docSearchRef.current.focus();
    } else if (tableRegionRef.current?.isConnected) {
      tableRegionRef.current.focus();
    }
  }, [documents, selectedDoc]);

  useEffect(() => {
    if (!uploading) return;
    setUploadSeconds(0);
    const timer = window.setInterval(() => setUploadSeconds((s) => s + 1), 1000);
    return () => window.clearInterval(timer);
  }, [uploading]);

  const handleUpload = async (e: React.FormEvent) => {
    e.preventDefault();
    if (!uploadFile) return;
    // The server refuses larger requests, sometimes by dropping the connection, so check here first.
    if (uploadFile.size > 29_900_000) {
      showError('The file is too large. The limit is 30 MB.');
      return;
    }
    setUploading(true);
    setError(null);
    setNotice(null);
    const key = uploadIdempotencyKey.current ?? crypto.randomUUID();
    uploadIdempotencyKey.current = key;
    try {
      const result = await api.uploadDocument(uploadFile, uploadPolicy, key);
      setUploadFile(null);
      uploadIdempotencyKey.current = null;
      if (fileInput.current) fileInput.current.value = '';
      markLogsStale();
      await Promise.all([loadDashboard(), loadDocuments(filtersRef.current, PAGE_SIZE)]);
      // Set after refresh so processing failure remains visible.
      if (result.status === 'Failed') {
        showError(result.summary ?? 'Processing failed.');
      }
    } catch (err) {
      fail(err, 'Upload failed');
    } finally {
      setUploading(false);
    }
  };

  const handleOpenDocument = async (id: string) => {
    try {
      pendingDeleteFocusRef.current = null;
      const detail = await api.getDocument(id);
      setSelectedDoc(detail);
    } catch (err) {
      fail(err, 'Failed to load document detail');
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
      markSettingsDirty(false);
      applySettings(updated);
      setFrontierApiKey('');
      const savedMessage = 'Settings persisted to PostgreSQL and logged in audit trail.';
      setSettingsSavedMsg(savedMessage);
      announce(savedMessage, 'polite');
      markLogsStale();
    } catch (err) {
      fail(err, 'Failed to save settings');
    }
  };

  // The dialog shows these errors itself, because the banner is hidden behind it.
  const handleReview = async (id: string, decision: ReviewDecision, note: string) => {
    try {
      await api.reviewDocument(id, decision, note);
      const updated = await api.getDocument(id);
      setSelectedDoc(updated);
      setDocPage((current) => applyReviewedDocument(current, updated, shownFiltersRef.current));
      markLogsStale();
      await loadDashboard();
    } catch (err) {
      if (err instanceof ApiError && err.status === 401) onSignedOutRef.current();
      throw err;
    }
  };

  const handleDelete = async (id: string, reason?: string) => {
    try {
      await api.deleteDocument(id, reason);
      pendingDeleteFocusRef.current = {
        deletedId: id,
        targetId: pickPostDeleteTargetId(documents, id),
        previousDocuments: documents
      };
      setSelectedDoc(null);
      setDocPage((current) => removeDeletedDocument(current, id));
      markLogsStale();
      await loadDashboard();
    } catch (err) {
      if (err instanceof ApiError && err.status === 401) onSignedOutRef.current();
      throw err;
    }
  };

  const handleEscalate = async (
    id: string,
    contentDigest: string,
    policyVersion: string,
    egressPolicy: DataEgressPolicy
  ) => {
    try {
      await api.escalateToFrontier(id, contentDigest, policyVersion, egressPolicy);
      setSelectedDoc(await api.getDocument(id));
      markLogsStale();
      await Promise.all([loadDashboard(), loadDocuments(filtersRef.current, Math.max(PAGE_SIZE, shownRef.current))]);
    } catch (err) {
      if (err instanceof ApiError && err.status === 401) onSignedOutRef.current();
      throw err;
    }
  };

  const handleSignOut = async () => {
    try {
      await api.logout();
    } finally {
      onSignedOut();
    }
  };

  // An upload may tighten the default policy, never loosen it.
  const maxPolicyIndex = settings ? POLICY_OPTIONS.indexOf(normalizePolicy(settings.defaultEgressPolicy)) : 0;

  const header = (
    <header className="border-b border-slate-800 bg-slate-900/70 backdrop-blur">
      <div className="mx-auto flex max-w-7xl flex-wrap items-center justify-between gap-4 px-6 py-4">
        <div className="flex items-center gap-3">
          <div className="flex h-10 w-10 items-center justify-center rounded-xl bg-emerald-500/15 text-emerald-400 ring-1 ring-emerald-500/30">
            <Icon icon={ShieldCheck} className="h-6 w-6" />
          </div>
          <div>
            <h1 className="text-lg font-bold tracking-tight text-white">MesGuard Local LLM</h1>
            <p className="text-xs text-slate-400">
              On-Premise Insurance Document AI · LoRA + Microsoft Agent Framework ·{' '}
              <a
                href="https://mesoft.dev"
                target="_blank"
                rel="noreferrer"
                className="text-emerald-400 underline underline-offset-2 hover:text-emerald-300"
              >
                mesoft.dev
              </a>
            </p>
          </div>
        </div>

        <div className="flex flex-wrap items-center gap-3">
          <span className="inline-flex items-center gap-1.5 rounded-full bg-emerald-500/15 px-3 py-1 text-xs font-medium text-emerald-300 ring-1 ring-emerald-500/30">
            <Icon icon={Lock} className="h-3.5 w-3.5" />
            Default Policy: {settings ? normalizePolicy(settings.defaultEgressPolicy) : 'unknown'}
          </span>
          <button
            type="button"
            onClick={() => void handleRefresh()}
            disabled={loading}
            className="ui-btn-outline inline-flex items-center gap-1.5 rounded-lg px-3 py-1.5 text-xs font-medium disabled:opacity-50"
          >
            <Icon icon={RefreshCw} className={`h-3.5 w-3.5 ${loading ? 'animate-spin' : ''}`} />
            Refresh
          </button>
          <span className="text-xs text-slate-400">
            Signed in as <span className="text-slate-200">{username}</span>
          </span>
          <button
            type="button"
            onClick={() => void handleSignOut()}
            className="ui-btn-outline inline-flex items-center gap-1.5 rounded-lg px-3 py-1.5 text-xs font-medium"
          >
            <Icon icon={LogOut} className="h-3.5 w-3.5" />
            Sign out
          </button>
        </div>
      </div>
    </header>
  );

  return (
    <>
      <PageShell variant="workspace" header={header}>
        {error && <StatusBanner variant="error" message={error.text} announcementKey={error.key} />}

        {notice && <StatusBanner variant="notice" message={notice.text} announcementKey={notice.key} />}

        {/* KPI Cards */}
        <section aria-labelledby="kpi-summary-heading" className="grid gap-4 sm:grid-cols-2 lg:grid-cols-4">
          <h2 id="kpi-summary-heading" className="sr-only">
            Key performance overview
          </h2>
          <div className="rounded-2xl border border-slate-800 bg-slate-900/60 p-5">
            <p className="text-xs font-medium text-slate-400">Total Documents</p>
            <p className="mt-2 text-3xl font-bold text-white">{summary?.totalDocuments ?? '—'}</p>
            <p className="ui-text-muted mt-1 text-xs">
              {summary ? `${summary.pendingReviewDocuments} awaiting your review` : 'Stored in PostgreSQL'}
            </p>
          </div>
          <div className="rounded-2xl border border-emerald-500/30 bg-emerald-500/5 p-5">
            <p className="text-xs font-medium text-emerald-300">Zero Data Egress Rate</p>
            <p className="mt-2 text-3xl font-bold text-emerald-400">{summary ? `${summary.zeroEgressPercentage}%` : '—'}</p>
            <p className="mt-1 text-xs text-slate-400">{summary ? `${summary.localOnlyDocuments} processed 100% locally` : 'Not loaded'}</p>
          </div>
          <div className="rounded-2xl border border-slate-800 bg-slate-900/60 p-5">
            <p className="text-xs font-medium text-slate-400">Compliant vs Flagged</p>
            <p className="mt-2 text-3xl font-bold text-white">
              {summary?.compliantDocuments ?? '—'}{' '}
              <span className="text-lg font-normal text-amber-400">/ {summary?.flaggedDocuments ?? '—'}</span>
            </p>
            <p className="ui-text-muted mt-1 text-xs">Local Compliance Agent audit</p>
          </div>
          <div className="rounded-2xl border border-slate-800 bg-slate-900/60 p-5">
            <p className="text-xs font-medium text-slate-400">Frontier Escalations</p>
            <p className="mt-2 text-3xl font-bold text-amber-300">{summary?.frontierEscalatedDocuments ?? '—'}</p>
            <p className="ui-text-muted mt-1 text-xs">Opt-in advanced reasoning</p>
          </div>
        </section>

        {/* Navigation Tabs */}
        <Tabs
          items={PRIMARY_TABS}
          activeId={activeTab}
          onChange={setActiveTab}
          ariaLabel="Admin views"
          idPrefix="admin-nav"
        />

        {/* Tab 0: Multi-Scenario Review Cases (Ü4) */}
        <TabPanel id="cases" activeId={activeTab} idPrefix="admin-nav">
          <CasesWorkspace onError={fail} onMutated={markLogsStale} refreshToken={casesRefreshToken} />
        </TabPanel>

        {/* Tab 1: Documents & Upload */}
        <TabPanel id="documents" activeId={activeTab} idPrefix="admin-nav" className="space-y-6">
            <section
              aria-labelledby="upload-document-heading"
              className="rounded-2xl border border-slate-800 bg-slate-900/60 p-5"
            >
              <h2 id="upload-document-heading" className="mb-4 text-base font-semibold text-white">
                Upload Document
              </h2>
              <form onSubmit={handleUpload}>
              <div className="flex flex-wrap items-end justify-between gap-4">
                <div className="min-w-0 w-full sm:flex-1">
                  <label htmlFor="pdf-file" className="block text-xs font-semibold text-slate-300">
                    Upload Turkish Insurance PDF (MesGuard Sigorta)
                  </label>
                  <input
                    id="pdf-file"
                    ref={fileInput}
                    type="file"
                    accept=".pdf,application/pdf"
                    onChange={(e) => {
                      setUploadFile(e.target.files?.[0] ?? null);
                      uploadIdempotencyKey.current = e.target.files?.[0] ? crypto.randomUUID() : null;
                    }}
                    className="ui-field ui-field-file mt-2 block w-full rounded-lg px-3 py-2 text-sm"
                  />
                </div>

                <div className="min-w-0 w-full sm:w-auto">
                  <label htmlFor="egress-policy" className="block text-xs font-semibold text-slate-300">
                    Data Egress Policy
                  </label>
                  <select
                    id="egress-policy"
                    value={uploadPolicy}
                    onChange={(e) => setUploadPolicy(e.target.value as DataEgressPolicy)}
                    className="ui-field mt-2 w-full max-w-full rounded-lg px-3 py-2 text-sm"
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

                <p className="max-w-xs pb-2 text-xs text-slate-400">
                  Initial upload always runs 100% locally. Frontier escalation requires inspecting the preview and approving transfer in document details.
                </p>

                <button
                  type="submit"
                  disabled={!uploadFile || uploading}
                  className="ui-btn-primary inline-flex items-center gap-2 rounded-lg px-5 py-2 text-sm font-semibold disabled:cursor-not-allowed disabled:opacity-50"
                >
                  <Icon icon={UploadCloud} className="h-4 w-4" />
                  {uploading ? `Analyzing… ${uploadSeconds}s` : 'Analyze PDF'}
                </button>
              </div>
              {uploading && (
                <p role="status" className="mt-3 text-xs text-slate-400">
                  Two local AI agents are reading the document. The first analysis can take about a minute while the model
                  loads.
                </p>
              )}
              </form>
            </section>

            <section
              aria-labelledby="documents-list-heading"
              className="rounded-2xl border border-slate-800 bg-slate-900/60 p-5"
            >
              <h2 id="documents-list-heading" className="mb-4 text-base font-semibold text-white">
                Processed Documents
              </h2>
              <div role="search" className="mb-4 flex flex-wrap items-end gap-3">
                <div className="min-w-0 w-full sm:flex-1">
                  <label htmlFor="doc-search" className="block text-xs font-semibold text-slate-300">
                    Search documents
                  </label>
                  <div className="relative mt-1.5">
                    <Icon icon={Search} className="ui-text-muted pointer-events-none absolute top-2.5 left-3 h-4 w-4" />
                    <input
                      id="doc-search"
                      ref={docSearchRef}
                      type="search"
                      placeholder="File name, policy or claim number, or text inside"
                      value={filters.query}
                      onChange={(e) => setFilters({ ...filters, query: e.target.value })}
                      className="ui-field w-full rounded-lg py-2 pr-3 pl-9 text-sm"
                    />
                  </div>
                </div>
                <div>
                  <label htmlFor="filter-category" className="block text-xs font-semibold text-slate-300">
                    Category
                  </label>
                  <select
                    id="filter-category"
                    value={filters.category}
                    onChange={(e) => setFilters({ ...filters, category: e.target.value })}
                    className="ui-field mt-1.5 rounded-lg px-3 py-2 text-sm"
                  >
                    <option value="">All</option>
                    {['Policy', 'ClaimReport', 'DamageAssessment', 'RepairInvoice', 'HealthPreAuth', 'DisputeAppeal', 'Unknown'].map((c) => (
                      <option key={c} value={c}>
                        {c}
                      </option>
                    ))}
                  </select>
                </div>
                <div>
                  <label htmlFor="filter-compliance" className="block text-xs font-semibold text-slate-300">
                    Verdict
                  </label>
                  <select
                    id="filter-compliance"
                    value={filters.compliance}
                    onChange={(e) => setFilters({ ...filters, compliance: e.target.value })}
                    className="ui-field mt-1.5 rounded-lg px-3 py-2 text-sm"
                  >
                    <option value="">All</option>
                    {['Compliant', 'NeedsReview', 'NonCompliant', 'Pending'].map((c) => (
                      <option key={c} value={c}>
                        {c}
                      </option>
                    ))}
                  </select>
                </div>
                <div>
                  <label htmlFor="filter-status" className="block text-xs font-semibold text-slate-300">
                    Status
                  </label>
                  <select
                    id="filter-status"
                    value={filters.status}
                    onChange={(e) => setFilters({ ...filters, status: e.target.value })}
                    className="ui-field mt-1.5 rounded-lg px-3 py-2 text-sm"
                  >
                    <option value="">All</option>
                    <option value="Completed">Completed</option>
                    <option value="Failed">Failed</option>
                    <option value="Processing">Processing</option>
                    <option value="Queued">Queued</option>
                  </select>
                </div>
                <div>
                  <label htmlFor="filter-review" className="block text-xs font-semibold text-slate-300">
                    Your decision
                  </label>
                  <select
                    id="filter-review"
                    value={filters.review}
                    onChange={(e) => setFilters({ ...filters, review: e.target.value })}
                    className="ui-field mt-1.5 rounded-lg px-3 py-2 text-sm"
                  >
                    <option value="">All</option>
                    <option value="AwaitingReview">Awaiting review</option>
                    <option value="Approved">Approved</option>
                    <option value="Rejected">Rejected</option>
                  </select>
                </div>
                {hasFilters && (
                  <button
                    type="button"
                    onClick={() => setFilters(EMPTY_FILTERS)}
                    className="ui-btn-outline rounded-lg px-3 py-2 text-xs font-medium"
                  >
                    Clear
                  </button>
                )}
              </div>
              <ResponsiveDataTable
                regionRef={tableRegionRef}
                captionId="documents-table-caption"
                caption={
                  <>
                    Processed Insurance Documents{' '}
                    <span className="ui-text-muted font-normal">
                      ({documents.length} of {docTotal})
                    </span>
                  </>
                }
              >
                  <thead className="bg-slate-900 text-xs tracking-wider text-slate-400 uppercase">
                    <tr>
                      <th scope="col" className="border-b border-slate-800 px-4 py-3">Document</th>
                      <th scope="col" className="border-b border-slate-800 px-4 py-3">Category</th>
                      <th scope="col" className="border-b border-slate-800 px-4 py-3">Policy / Claim</th>
                      <th scope="col" className="border-b border-slate-800 px-4 py-3">Compliance</th>
                      <th scope="col" className="border-b border-slate-800 px-4 py-3">Privacy / Egress</th>
                      <th scope="col" className="border-b border-slate-800 px-4 py-3">Uploaded</th>
                      <th scope="col" className="border-b border-slate-800 px-4 py-3">Actions</th>
                    </tr>
                  </thead>
                  <tbody className="divide-y divide-slate-800/80">
                    {documents.length === 0 ? (
                      <tr>
                        <td colSpan={7} className="ui-text-muted px-4 py-8 text-center">
                          {summary ? (
                            hasFilters ? (
                              'No documents match your search.'
                            ) : (
                              <>
                                No documents processed yet. Upload a sample PDF from <code>ml-pipeline/data/generated_pdfs</code>.
                              </>
                            )
                          ) : loading ? (
                            'Loading documents…'
                          ) : (
                            'Documents could not be loaded. Check the backend, then press Refresh.'
                          )}
                        </td>
                      </tr>
                    ) : (
                      documents.map((doc) => (
                        <tr key={doc.id} className="hover:bg-slate-800/40">
                          <th scope="row" className="max-w-xs bg-slate-900/95 px-4 py-3 font-medium break-all text-white">
                            {doc.fileName}
                            {doc.isDuplicate && (
                              <span className="ml-2 inline-flex rounded-full bg-amber-500/15 px-2 py-0.5 text-xs font-medium break-normal text-amber-300">
                                Duplicate
                              </span>
                            )}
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
                                  : doc.status !== 'Completed'
                                    ? 'bg-slate-700/60 text-slate-300'
                                    : doc.complianceStatus === 'Compliant'
                                      ? 'bg-emerald-500/15 text-emerald-300'
                                      : doc.complianceStatus === 'NonCompliant'
                                        ? 'bg-rose-500/15 text-rose-300'
                                        : 'bg-amber-500/15 text-amber-300'
                              }`}
                            >
                              {statusOrVerdictLabel(doc)}
                            </span>
                            {reviewDecisionLabel(doc) && (
                              <div
                                className={`mt-1 text-xs ${
                                  doc.reviewDecision === 'Approved'
                                    ? 'text-emerald-300'
                                    : doc.reviewDecision === 'Rejected'
                                      ? 'text-rose-300'
                                      : 'ui-text-muted'
                                }`}
                              >
                                {reviewDecisionLabel(doc)}
                              </div>
                            )}
                          </td>
                          <td data-label="Privacy / Egress" className="px-4 py-3">
                            {doc.dataLeftNetwork ? (
                              <span
                                className={`inline-flex items-center gap-1 text-xs ${
                                  doc.externalCallState === 'DispatchedUncertain' || doc.externalCallState === 'Failed'
                                    ? 'text-rose-300'
                                    : 'text-amber-300'
                                }`}
                              >
                                <Icon icon={Globe} className="h-3.5 w-3.5" />{' '}
                                {doc.externalCallState === 'Succeeded' || doc.frontierEscalationExecuted
                                  ? 'Frontier Succeeded'
                                  : doc.externalCallState === 'Failed'
                                    ? 'Frontier Failed'
                                    : 'External Call Uncertain'}
                              </span>
                            ) : (
                              <span className="inline-flex items-center gap-1 text-xs text-emerald-300">
                                <Icon icon={CheckCircle2} className="h-3.5 w-3.5" />{' '}
                                {doc.externalCallState === 'BlockedByPolicy' ? '100% Local (Blocked)' : '100% Local'}
                              </span>
                            )}
                          </td>
                          <td data-label="Uploaded" className="px-4 py-3 text-xs text-slate-400">
                            {new Date(doc.uploadedAtUtc).toLocaleString()}
                          </td>
                          <td data-label="Actions" className="px-4 py-3">
                            <button
                              ref={(el) => {
                                if (el) {
                                  rowButtonRefs.current.set(doc.id, el);
                                } else {
                                  rowButtonRefs.current.delete(doc.id);
                                }
                              }}
                              type="button"
                              onClick={() => void handleOpenDocument(doc.id)}
                              className="ui-btn-outline rounded-lg px-3 py-1 text-xs font-medium"
                            >
                              Inspect Trace
                            </button>
                          </td>
                        </tr>
                      ))
                    )}
                  </tbody>
              </ResponsiveDataTable>
              {documents.length < docTotal && (
                <div className="mt-4 text-center">
                  <button
                    type="button"
                    onClick={() => void loadMore()}
                    disabled={loadingMore}
                    className="ui-btn-outline rounded-lg px-4 py-2 text-xs font-medium disabled:opacity-50"
                  >
                    {loadingMore ? 'Loading…' : `Show more (${docTotal - documents.length} left)`}
                  </button>
                </div>
              )}
            </section>
        </TabPanel>

        {/* Tab 2: Audit Logs */}
        <TabPanel id="logs" activeId={activeTab} idPrefix="admin-nav">
          <section
            aria-labelledby="audit-logs-heading"
            className="rounded-2xl border border-slate-800 bg-slate-900/60 p-5"
          >
            <h2 id="audit-logs-heading" className="mb-4 text-base font-semibold text-white">
              Audit &amp; Egress Logs
            </h2>
            {logsRestricted ? (
              <div role="status" className="flex items-center gap-3 rounded-xl border border-slate-700 bg-slate-950/60 px-4 py-4 text-sm text-slate-300">
                <Icon icon={Lock} className="h-4 w-4 shrink-0 text-slate-400" />
                <span>Audit &amp; egress logs are restricted to Admin and Auditor accounts.</span>
              </div>
            ) : (
            <ResponsiveDataTable
              captionId="audit-logs-caption"
              caption="Governance, Agent Execution & Data Egress Audit Logs"
            >
                <thead className="bg-slate-900 text-xs tracking-wider text-slate-400 uppercase">
                  <tr>
                    <th scope="col" className="border-b border-slate-800 px-4 py-3">Event</th>
                    <th scope="col" className="border-b border-slate-800 px-4 py-3">Severity</th>
                    <th scope="col" className="border-b border-slate-800 px-4 py-3">User</th>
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
                      <td data-label="User" className="px-4 py-3 text-xs text-slate-300">
                        {log.actor ?? 'system'}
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
            </ResponsiveDataTable>
            )}
          </section>
        </TabPanel>

        {/* Tab 3: Settings */}
        <TabPanel id="settings" activeId={activeTab} idPrefix="admin-nav" className="space-y-6">
          <form
            onSubmit={handleSaveSettings}
            onChange={() => {
              markSettingsDirty(true);
              setSettingsSavedMsg(null);
            }}
            className="grid gap-6 lg:grid-cols-2"
          >
            <section
              aria-labelledby="local-llm-settings-heading"
              className="space-y-4 rounded-2xl border border-slate-800 bg-slate-900/60 p-6"
            >
              <h2 id="local-llm-settings-heading" className="text-base font-semibold text-white">
                Local On-Premise LLM (LoRA)
              </h2>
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
                  className="ui-field mt-1.5 w-full rounded-lg px-3 py-2 text-sm"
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
                  className="ui-field mt-1.5 w-full rounded-lg px-3 py-2 text-sm"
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
                  className="ui-field mt-1.5 w-full rounded-lg px-3 py-2 text-sm"
                >
                  <option value="LocalOnly">LocalOnly — Strict Zero Data Egress</option>
                  <option value="RedactedFrontier">RedactedFrontier — Mask KVKK PII before Frontier</option>
                  <option value="AllowFrontier">AllowFrontier — Permit Frontier when requested</option>
                </select>
              </div>
            </section>

            <section
              aria-labelledby="frontier-settings-heading"
              className="space-y-4 rounded-2xl border border-slate-800 bg-slate-900/60 p-6"
            >
              <div className="flex items-center justify-between">
                <h2 id="frontier-settings-heading" className="text-base font-semibold text-white">
                  Optional Frontier Model Escalation
                </h2>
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
                  className="ui-field mt-1.5 w-full rounded-lg px-3 py-2 text-sm"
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
                  className="ui-field mt-1.5 w-full rounded-lg px-3 py-2 text-sm"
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
                  className="ui-field mt-1.5 w-full rounded-lg px-3 py-2 text-sm"
                />
              </div>

              <div className="flex items-center justify-between pt-2">
                {settingsSavedMsg ? (
                  <span className="text-xs text-emerald-400">{settingsSavedMsg}</span>
                ) : settingsDirty ? (
                  <span className="text-xs text-amber-300">Unsaved changes</span>
                ) : (
                  <span />
                )}
                <button
                  type="submit"
                  disabled={!settings}
                  className="ui-btn-primary rounded-lg px-5 py-2 text-sm font-semibold disabled:opacity-50"
                >
                  Save Settings
                </button>
              </div>
            </section>
          </form>
          <AccountSection username={username} onSessionEnded={() => onSignedOutRef.current()} />
        </TabPanel>
      </PageShell>

      <DocumentDetailDialog
        document={selectedDoc}
        defaultEgressPolicy={settings ? normalizePolicy(settings.defaultEgressPolicy) : 'LocalOnly'}
        onClose={() => setSelectedDoc(null)}
        onReview={handleReview}
        onDelete={handleDelete}
        onEscalate={handleEscalate}
      />
    </>
  );
}

function AppContent() {
  const [auth, setAuth] = useState<AuthStatus | null>(null);
  const [problem, setProblem] = useState<string | null>(null);

  const check = useCallback(async () => {
    setProblem(null);
    try {
      setAuth(await api.getAuthStatus());
    } catch (err) {
      setProblem(err instanceof Error ? err.message : 'Cannot reach the backend.');
    }
  }, []);

  useEffect(() => {
    void check();
  }, [check]);

  if (problem) {
    return (
      <PageShell variant="centered">
        <div className="max-w-md space-y-4 rounded-2xl border border-slate-800 bg-slate-900/60 p-6 text-center">
          <h1 className="text-lg font-bold text-white">MesGuard Local LLM</h1>
          <p role="alert" className="text-sm text-rose-200">
            {problem}
          </p>
          <button
            type="button"
            onClick={() => void check()}
            className="ui-btn-primary rounded-lg px-5 py-2 text-sm font-semibold"
          >
            Try again
          </button>
        </div>
      </PageShell>
    );
  }

  if (!auth) {
    return (
      <PageShell variant="centered">
        <div className="space-y-2 text-center">
          <h1 className="sr-only">MesGuard Local LLM</h1>
          <p role="status" aria-live="polite" className="text-sm text-slate-400">
            Loading…
          </p>
        </div>
      </PageShell>
    );
  }

  if (!auth.authenticated) {
    return (
      <LoginScreen
        setupRequired={auth.setupRequired}
        onSignedIn={(name) => setAuth({ authenticated: true, username: name, setupRequired: false })}
      />
    );
  }

  return (
    <MainApp
      username={auth.username ?? ''}
      onSignedOut={() => setAuth({ authenticated: false, username: null, setupRequired: false })}
    />
  );
}

export default function App() {
  return (
    <LiveAnnouncerProvider>
      <AppContent />
    </LiveAnnouncerProvider>
  );
}
