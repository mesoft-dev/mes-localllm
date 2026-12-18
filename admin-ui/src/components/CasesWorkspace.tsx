import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import {
  FolderPlus,
  Play,
  Upload,
  CheckCircle2,
  AlertTriangle,
  HelpCircle,
  Edit3,
  FileText,
  ShieldCheck,
  History
} from 'lucide-react';
import { api } from '../api';
import { ResponsiveDataTable } from './ResponsiveDataTable';
import { StatusBanner } from './StatusBanner';
import { FormField } from './FormField';
import { FileUploadButton } from './FileUploadButton';
import { upsertCaseListItem } from '../caseListState';
import type {
  CaseDetail,
  CaseFieldEvidenceItem,
  CaseListItem,
  CaseRuleResultItem,
  ReviewDecision,
  ScenarioSummary
} from '../types';
import { Icon } from './Icon';

interface Props {
  onError: (err: unknown, fallback: string) => void;
  onMutated?: () => void;
  refreshToken?: number;
}

const COMPACT_TARGET_CLASS = 'inline-flex min-h-6 min-w-6 items-center justify-center rounded';

export function CasesWorkspace({ onError, onMutated, refreshToken = 0 }: Props) {
  const [scenarios, setScenarios] = useState<ScenarioSummary[]>([]);
  const [cases, setCases] = useState<CaseListItem[]>([]);
  const [selectedCase, setSelectedCase] = useState<CaseDetail | null>(null);
  const [caseUpdateSeq, setCaseUpdateSeq] = useState(0);
  const [newScenarioId, setNewScenarioId] = useState('');
  const [newTitle, setNewTitle] = useState('');
  const [busy, setBusy] = useState(false);

  // Source PDF & quote viewer state triggered when clicking any finding or evidence row.
  const [focusedEvidence, setFocusedEvidence] = useState<CaseFieldEvidenceItem | null>(null);
  const previewHeadingRef = useRef<HTMLHeadingElement>(null);
  const previewTriggerRef = useRef<HTMLElement | null>(null);
  const prevFocusedEvidenceRef = useRef<CaseFieldEvidenceItem | null>(null);

  // Inline field correction state (Ü4).
  const [editingEvidence, setEditingEvidence] = useState<CaseFieldEvidenceItem | null>(null);
  const editInputRef = useRef<HTMLInputElement>(null);
  const editTriggerRef = useRef<HTMLElement | null>(null);
  const prevEditingEvidenceRef = useRef<CaseFieldEvidenceItem | null>(null);
  const [editValue, setEditValue] = useState('');
  const [editUnit, setEditUnit] = useState('');
  const [editCurrency, setEditCurrency] = useState('');
  const [editReason, setEditReason] = useState('');

  // Human review note.
  const [reviewNote, setReviewNote] = useState('');

  const loadCases = useCallback(async () => {
    try {
      const cs = await api.getCases();
      setCases(cs);
    } catch (err) {
      onError(err, 'Failed to load cases.');
    }
  }, [onError]);

  useEffect(() => {
    let active = true;
    void Promise.all([api.getScenarios(), api.getCases()])
      .then(([sc, cs]) => {
        if (!active) return;
        setScenarios(sc);
        setCases(cs);
        setNewScenarioId((prev) => prev || sc[0]?.id || '');
      })
      .catch((err) => {
        if (active) onError(err, 'Failed to load scenarios and cases.');
      });
    return () => {
      active = false;
    };
  }, [onError]);

  useEffect(() => {
    if (refreshToken === 0) return;
    void loadCases();
  }, [refreshToken, loadCases]);

  useEffect(() => {
    const prev = prevFocusedEvidenceRef.current;
    prevFocusedEvidenceRef.current = focusedEvidence;

    if (focusedEvidence) {
      if (previewHeadingRef.current?.isConnected) {
        previewHeadingRef.current.focus();
      }
    } else if (prev) {
      const trigger = previewTriggerRef.current;
      previewTriggerRef.current = null;
      if (trigger?.isConnected) {
        trigger.focus();
      }
    }
  }, [focusedEvidence]);

  useEffect(() => {
    const prev = prevEditingEvidenceRef.current;
    prevEditingEvidenceRef.current = editingEvidence;

    if (editingEvidence) {
      if (editInputRef.current?.isConnected) {
        editInputRef.current.focus();
      }
    } else if (prev) {
      const trigger = editTriggerRef.current;
      editTriggerRef.current = null;
      if (trigger?.isConnected) {
        trigger.focus();
      }
    }
  }, [editingEvidence]);

  const activeScenario = useMemo(() => {
    if (!selectedCase) return null;
    return (
      scenarios.find((s) => s.id === selectedCase.scenarioId && s.version === selectedCase.scenarioVersion) ??
      scenarios.find((s) => s.id === selectedCase.scenarioId) ??
      null
    );
  }, [scenarios, selectedCase]);

  const updateSelectedCase = (detail: CaseDetail) => {
    setSelectedCase(detail);
    setCaseUpdateSeq((seq) => seq + 1);
  };

  const handleCreateCase = async (e: React.FormEvent) => {
    e.preventDefault();
    if (!newScenarioId) return;
    setBusy(true);
    try {
      const created = await api.createCase(newScenarioId, newTitle.trim() || undefined);
      setNewTitle('');
      previewTriggerRef.current = null;
      editTriggerRef.current = null;
      updateSelectedCase(created);
      setFocusedEvidence(null);
      setEditingEvidence(null);
      setCases((prev) => upsertCaseListItem(prev, created));
      onMutated?.();
    } catch (err) {
      onError(err, 'Could not create case.');
    } finally {
      setBusy(false);
    }
  };

  const handleSelectCase = async (id: string) => {
    setBusy(true);
    try {
      const detail = await api.getCase(id);
      previewTriggerRef.current = null;
      editTriggerRef.current = null;
      updateSelectedCase(detail);
      setFocusedEvidence(null);
      setEditingEvidence(null);
      setReviewNote('');
    } catch (err) {
      onError(err, 'Could not load case.');
    } finally {
      setBusy(false);
    }
  };

  const handleAttach = async (role: string, file: File | null) => {
    if (!selectedCase || !file) return;
    setBusy(true);
    try {
      const updated = await api.attachCaseDocument(selectedCase.id, role, file);
      updateSelectedCase(updated);
      setCases((prev) => upsertCaseListItem(prev, updated));
      onMutated?.();
    } catch (err) {
      onError(err, 'Could not attach document.');
    } finally {
      setBusy(false);
    }
  };

  const handleAnalyze = async () => {
    if (!selectedCase) return;
    setBusy(true);
    try {
      const updated = await api.analyzeCase(selectedCase.id);
      updateSelectedCase(updated);
      setCases((prev) => upsertCaseListItem(prev, updated));
      onMutated?.();
    } catch (err) {
      onError(err, 'Case analysis failed.');
    } finally {
      setBusy(false);
    }
  };

  const openSourcePreview = (ev: CaseFieldEvidenceItem, trigger?: HTMLElement | null) => {
    previewTriggerRef.current =
      trigger ?? (document.activeElement instanceof HTMLElement ? document.activeElement : null);
    setFocusedEvidence(ev);
    if (focusedEvidence === ev && previewHeadingRef.current?.isConnected) {
      previewHeadingRef.current.focus();
    }
  };

  const startEdit = (ev: CaseFieldEvidenceItem, trigger?: HTMLElement | null) => {
    editTriggerRef.current =
      trigger ?? (document.activeElement instanceof HTMLElement ? document.activeElement : null);
    setEditingEvidence(ev);
    setEditValue(ev.rawValue ?? '');
    setEditUnit(ev.unit ?? '');
    setEditCurrency(ev.currency ?? '');
    setEditReason('');
    if (editingEvidence === ev && editInputRef.current?.isConnected) {
      editInputRef.current.focus();
    }
  };

  const handleSaveCorrection = async (e: React.FormEvent) => {
    e.preventDefault();
    if (!selectedCase || !editingEvidence || !editReason.trim()) return;
    setBusy(true);
    try {
      const updated = await api.correctCaseField(selectedCase.id, editingEvidence.id, {
        rawValue: editValue.trim() ? editValue.trim() : null,
        unit: editUnit.trim() ? editUnit.trim() : undefined,
        currency: editCurrency.trim() ? editCurrency.trim() : undefined,
        reason: editReason.trim()
      });
      setSelectedCase(updated);
      setEditingEvidence(null);
      setCases((prev) => upsertCaseListItem(prev, updated));
      onMutated?.();
    } catch (err) {
      onError(err, 'Could not save field correction.');
    } finally {
      setBusy(false);
    }
  };

  const handleReview = async (decision: ReviewDecision) => {
    if (!selectedCase) return;
    setBusy(true);
    try {
      const updated = await api.reviewCase(selectedCase.id, decision, reviewNote);
      setSelectedCase(updated);
      setReviewNote('');
      setCases((prev) => upsertCaseListItem(prev, updated));
      onMutated?.();
    } catch (err) {
      onError(err, 'Could not save review decision.');
    } finally {
      setBusy(false);
    }
  };

  const jumpToRuleSource = (rule: CaseRuleResultItem, trigger?: HTMLElement | null) => {
    if (!selectedCase) return;
    const match = selectedCase.fieldEvidences.find((e) => rule.evidenceIds.includes(e.id));
    if (match) {
      openSourcePreview(match, trigger);
    }
  };

  const outcomeBadge = (outcome: string) => {
    if (outcome === 'Pass') {
      return (
        <span className="inline-flex items-center gap-1 rounded-full bg-emerald-500/15 px-2.5 py-0.5 text-xs font-medium text-emerald-300">
          <Icon icon={CheckCircle2} className="h-3.5 w-3.5" /> Pass
        </span>
      );
    }
    if (outcome === 'Mismatch') {
      return (
        <span className="inline-flex items-center gap-1 rounded-full bg-rose-500/15 px-2.5 py-0.5 text-xs font-medium text-rose-300">
          <Icon icon={AlertTriangle} className="h-3.5 w-3.5" /> Mismatch
        </span>
      );
    }
    if (outcome === 'Unknown') {
      return (
        <span className="inline-flex items-center gap-1 rounded-full bg-amber-500/15 px-2.5 py-0.5 text-xs font-medium text-amber-300">
          <Icon icon={HelpCircle} className="h-3.5 w-3.5" /> Unknown
        </span>
      );
    }
    return <span className="rounded-full bg-slate-800 px-2.5 py-0.5 text-xs text-slate-400">{outcome}</span>;
  };

  // Group repeating rows dynamically from schema (zero sector-specific conditionals).
  const repeatingRoleTables = useMemo(() => {
    if (!selectedCase || !activeScenario) return [];
    return activeScenario.roles
      .filter((r) => r.repeatingRows)
      .map((role) => {
        const columns = activeScenario.fields.filter((f) => f.role === role.id && f.showInTable);
        const evs = selectedCase.fieldEvidences.filter((e) => e.role === role.id);
        const rowIndices = Array.from(new Set(evs.map((e) => e.rowIndex ?? 0))).sort((a, b) => a - b);
        return { role, columns, evs, rowIndices };
      });
  }, [selectedCase, activeScenario]);

  const scalarEvidences = useMemo(() => {
    if (!selectedCase || !activeScenario) return [];
    const repeatingRoles = new Set(activeScenario.roles.filter((r) => r.repeatingRows).map((r) => r.id));
    return selectedCase.fieldEvidences.filter((e) => !repeatingRoles.has(e.role));
  }, [selectedCase, activeScenario]);

  const fieldLabel = (role: string, key: string) =>
    activeScenario?.fields.find((f) => f.role === role && f.key === key)?.label ?? `${role}.${key}`;

  return (
    <div className="space-y-6">
      {/* Create Case Bar */}
      <form onSubmit={handleCreateCase} className="rounded-2xl border border-slate-800 bg-slate-900/60 p-5">
        <div className="flex flex-wrap items-end gap-4">
          <div className="min-w-0 w-full sm:flex-1">
            <label htmlFor="scenario-select" className="block text-xs font-semibold text-slate-300">
              Scenario (Versioned Local Definition)
            </label>
            <select
              id="scenario-select"
              value={newScenarioId}
              onChange={(e) => setNewScenarioId(e.target.value)}
              className="ui-field mt-1.5 w-full rounded-lg px-3 py-2 text-sm"
            >
              {scenarios.map((s) => (
                <option key={`${s.id}@${s.version}`} value={s.id}>
                  {s.name} ({s.id}@{s.version} · {s.maxEgressPolicy})
                </option>
              ))}
            </select>
          </div>
          <div className="min-w-0 w-full sm:flex-1">
            <label htmlFor="case-title" className="block text-xs font-semibold text-slate-300">
              Case Title (optional)
            </label>
            <input
              id="case-title"
              type="text"
              value={newTitle}
              onChange={(e) => setNewTitle(e.target.value)}
              placeholder="e.g. Hasar Dosyası #2026-041 or Lot L-884"
              className="ui-field mt-1.5 w-full rounded-lg px-3 py-2 text-sm"
            />
          </div>
          <button
            type="submit"
            disabled={busy || !newScenarioId}
            className="ui-btn-primary inline-flex items-center gap-2 rounded-lg px-4 py-2 text-sm font-semibold disabled:opacity-50"
          >
            <Icon icon={FolderPlus} className="h-4 w-4" /> New Case
          </button>
        </div>
      </form>

      <div className="grid gap-6 lg:grid-cols-12">
        {/* Left: Cases List */}
        <section
          aria-labelledby="review-cases-heading"
          className="space-y-3 rounded-2xl border border-slate-800 bg-slate-900/60 p-4 lg:col-span-4"
        >
          <h2 id="review-cases-heading" className="text-xs font-semibold tracking-wider text-slate-400 uppercase">
            Review Cases ({cases.length})
          </h2>
          {cases.length === 0 ? (
            <p className="ui-text-muted py-6 text-center text-xs">
              No multi-document cases yet. Pick a scenario above to create one.
            </p>
          ) : (
            <ul className="space-y-2">
              {cases.map((c) => {
                const isSelected = selectedCase?.id === c.id;
                return (
                  <li key={c.id}>
                    <button
                      type="button"
                      aria-current={isSelected ? 'true' : undefined}
                      onClick={() => void handleSelectCase(c.id)}
                      className={`ui-card-selectable w-full rounded-xl p-3 text-left transition ${
                        isSelected
                          ? 'ui-card-selectable-active border-l-4 border-l-emerald-400'
                          : ''
                      }`}
                    >
                      <div className="flex items-start justify-between gap-2">
                        <span className="text-sm font-semibold text-white">{c.title}</span>
                        <div className="flex shrink-0 items-center gap-1.5">
                          {isSelected && (
                            <span className="rounded-full bg-emerald-500/20 px-2 py-0.5 text-[10px] font-semibold tracking-wide text-emerald-200 uppercase ring-1 ring-emerald-400/40">
                              Selected
                            </span>
                          )}
                          {outcomeBadge(c.evaluationOutcome)}
                        </div>
                      </div>
                      <p className="mt-1 font-mono text-[11px] text-slate-400">
                        {c.scenarioId}@{c.scenarioVersion} · {c.documentCount} doc(s)
                      </p>
                      <div className="mt-2 flex flex-wrap items-center gap-2 text-[11px] text-slate-400">
                        <span>Status: {c.processingStatus}</span>
                        <span>·</span>
                        <span>Decision: {c.reviewDecision}</span>
                        {c.mismatchCount > 0 && <span className="text-rose-300">· {c.mismatchCount} mismatch</span>}
                        {c.unknownCount > 0 && <span className="text-amber-300">· {c.unknownCount} unknown</span>}
                      </div>
                    </button>
                  </li>
                );
              })}
            </ul>
          )}
        </section>

        {/* Right: Active Case Workspace */}
        <section
          aria-labelledby="active-case-heading"
          className="space-y-5 rounded-2xl border border-slate-800 bg-slate-900/60 p-5 lg:col-span-8"
        >
          {!selectedCase ? (
            <div className="ui-text-muted py-16 text-center text-sm">
              <h2 id="active-case-heading" className="sr-only">
                Case workspace
              </h2>
              Select a case on the left or create a new one to attach PDFs, run deterministic rules, inspect source pages,
              and record corrections.
            </div>
          ) : (
            <>
              <div className="flex flex-wrap items-start justify-between gap-3 border-b border-slate-800 pb-4">
                <div>
                  <h2 id="active-case-heading" className="text-lg font-bold text-white">
                    {selectedCase.title}
                  </h2>
                  <p className="mt-1 text-xs text-slate-400">
                    Scenario: <span className="font-mono text-slate-200">{selectedCase.scenarioId}@{selectedCase.scenarioVersion}</span> ·
                    Processing: <span className="text-slate-200">{selectedCase.processingStatus}</span> ·
                    Decision: <span className="text-slate-200">{selectedCase.reviewDecision}</span>
                  </p>
                </div>
                <div className="flex flex-wrap items-center gap-2">
                  <span className="inline-flex items-center gap-1 rounded-full bg-emerald-500/15 px-3 py-1 text-xs font-medium text-emerald-300">
                    <Icon icon={ShieldCheck} className="h-3.5 w-3.5" /> {selectedCase.appliedEgressPolicy}
                  </span>
                  {outcomeBadge(selectedCase.evaluationOutcome)}
                  <button
                    type="button"
                    disabled={busy || selectedCase.documents.length === 0}
                    onClick={() => void handleAnalyze()}
                    className="ui-btn-info inline-flex items-center gap-1.5 rounded-lg px-3.5 py-1.5 text-xs font-semibold disabled:opacity-50"
                  >
                    <Icon icon={Play} className="h-3.5 w-3.5" /> Run Local Analysis
                  </button>
                </div>
              </div>

              {selectedCase.processingError && (
                <StatusBanner
                  variant="error"
                  message={`Processing error: ${selectedCase.processingError}`}
                  announcementKey={`${selectedCase.id}:${caseUpdateSeq}`}
                  showIcon={false}
                  className="p-3 text-xs"
                />
              )}

              {/* Role-based Document Attachment (Schema-Driven) */}
              {activeScenario && (
                <div className="space-y-3">
                  <h3 className="text-xs font-semibold tracking-wider text-slate-400 uppercase">
                    Step 1 — Attach Documents by Role
                  </h3>
                  <div className="grid gap-3 sm:grid-cols-2">
                    {activeScenario.roles.map((role) => {
                      const attached = selectedCase.documents.filter((d) => d.role === role.id);
                      const canAttachMore = attached.length < role.maxCount;
                      return (
                        <div key={role.id} className="rounded-xl border border-slate-800 bg-slate-950/60 p-3">
                          <div className="flex items-center justify-between gap-2">
                            <span className="text-xs font-semibold text-white">{role.label}</span>
                            <span className="font-mono text-[11px] text-slate-400">
                              {attached.length}/{role.maxCount}
                            </span>
                          </div>
                          {attached.length > 0 && (
                            <ul className="mt-2 space-y-1 text-xs text-slate-300">
                              {attached.map((doc) => (
                                <li key={doc.id} className="flex items-center gap-1.5">
                                  <Icon icon={FileText} className="h-3.5 w-3.5 text-emerald-400" />
                                  <span className="truncate">{doc.fileName}</span>
                                  <span className="ui-text-muted">({doc.pageCount}p)</span>
                                </li>
                              ))}
                            </ul>
                          )}
                          {canAttachMore && (
                            <FileUploadButton
                              accept=".pdf,application/pdf"
                              disabled={busy}
                              onFileSelect={(file) => void handleAttach(role.id, file)}
                              className="mt-2"
                            >
                              <Icon icon={Upload} className="h-3.5 w-3.5" />
                              <span>
                                Attach PDF<span className="sr-only"> for {role.label}</span>
                              </span>
                            </FileUploadButton>
                          )}
                        </div>
                      );
                    })}
                  </div>
                </div>
              )}

              {/* Rule Findings */}
              {selectedCase.ruleResults.length > 0 && (
                <div className="space-y-2">
                  <h3 className="text-xs font-semibold tracking-wider text-slate-400 uppercase">
                    Step 2 — Deterministic Rule Findings (Click a finding to inspect source PDF page &amp; quote)
                  </h3>
                  <div className="space-y-2">
                    {selectedCase.ruleResults.map((rule) => (
                      <button
                        key={rule.id}
                        type="button"
                        onClick={(e) => jumpToRuleSource(rule, e.currentTarget)}
                        className="ui-card-selectable w-full rounded-xl p-3 text-left"
                      >
                        <div className="flex flex-wrap items-center justify-between gap-2">
                          <span className="text-xs font-semibold text-white">
                            {rule.ruleTitle}
                            {rule.groupKey ? ` · ${rule.groupKey}` : ''}
                          </span>
                          {outcomeBadge(rule.outcome)}
                        </div>
                        <p className="mt-1 text-xs text-slate-300">{rule.message}</p>
                        {(rule.expectedValue || rule.actualValue) && (
                          <p className="mt-1 font-mono text-[11px] text-slate-400">
                            Expected: {rule.expectedValue ?? '—'} · Actual: {rule.actualValue ?? '—'}
                            {rule.difference !== null ? ` · Diff: ${rule.difference} ${rule.unit ?? ''}` : ''}
                          </p>
                        )}
                      </button>
                    ))}
                  </div>
                </div>
              )}

              {/* Source PDF Page & Quote Viewer */}
              {focusedEvidence && (
                <div className="space-y-2 rounded-xl border border-sky-500/40 bg-sky-500/5 p-4">
                  <div className="flex items-center justify-between">
                    <h3 ref={previewHeadingRef} tabIndex={-1} className="text-xs font-semibold text-sky-300">
                      Source Evidence — {fieldLabel(focusedEvidence.role, focusedEvidence.fieldKey)} (Page {focusedEvidence.pageNumber})
                    </h3>
                    <button
                      type="button"
                      onClick={() => setFocusedEvidence(null)}
                      className={`${COMPACT_TARGET_CLASS} px-2 py-1 text-xs text-slate-400 hover:text-white`}
                    >
                      Close preview
                    </button>
                  </div>
                  {focusedEvidence.quote && (
                    <blockquote className="rounded-lg bg-slate-950 px-3 py-2 font-mono text-xs text-sky-100">
                      “{focusedEvidence.quote}”
                    </blockquote>
                  )}
                  <iframe
                    src={`${api.documentFileUrl(focusedEvidence.documentId)}#page=${focusedEvidence.pageNumber}`}
                    title={`Source PDF page ${focusedEvidence.pageNumber}`}
                    className="h-72 w-full rounded-lg border border-slate-700 bg-white"
                  />
                </div>
              )}

              {/* Repeating Table Fields (Schema-Driven) */}
              {repeatingRoleTables.map(({ role, columns, evs, rowIndices }) =>
                rowIndices.length > 0 ? (
                  <div key={role.id} className="space-y-2">
                    <h3 className="text-xs font-semibold tracking-wider text-slate-400 uppercase">
                      Extracted Table — {role.label}
                    </h3>
                    <ResponsiveDataTable ariaLabel={`Extracted Table — ${role.label}`} tableClassName="text-left text-xs">
                        <thead className="bg-slate-900 text-slate-400 uppercase">
                          <tr>
                            <th scope="col" className="border-b border-slate-800 px-3 py-2">Row</th>
                            {columns.map((col) => (
                              <th key={col.key} scope="col" className="border-b border-slate-800 px-3 py-2">
                                {col.label}
                              </th>
                            ))}
                          </tr>
                        </thead>
                        <tbody className="divide-y divide-slate-800">
                          {rowIndices.map((rowIdx) => (
                            <tr key={rowIdx} className="hover:bg-slate-800/40">
                              <th scope="row" className="bg-slate-900/95 px-3 py-2 font-mono text-slate-400">
                                {rowIdx}
                              </th>
                              {columns.map((col) => {
                                const cell = evs.find((e) => (e.rowIndex ?? 0) === rowIdx && e.fieldKey === col.key);
                                return (
                                  <td key={col.key} data-label={col.label} className="px-3 py-1.5 text-slate-200">
                                    {cell ? (
                                      <div className="inline-flex flex-wrap items-center gap-1.5">
                                        <button
                                          type="button"
                                          onClick={(e) => openSourcePreview(cell, e.currentTarget)}
                                          className={`${COMPACT_TARGET_CLASS} px-1.5 py-1 text-left underline decoration-slate-600 hover:text-sky-300`}
                                        >
                                          {cell.rawValue ?? '—'}
                                        </button>
                                        <button
                                          type="button"
                                          aria-label={`Correct ${col.label} row ${rowIdx}`}
                                          onClick={(e) => startEdit(cell, e.currentTarget)}
                                          className={`${COMPACT_TARGET_CLASS} ui-text-muted shrink-0 p-1.5 hover:text-emerald-300`}
                                        >
                                          <Icon icon={Edit3} className="h-3 w-3" />
                                        </button>
                                      </div>
                                    ) : (
                                      <span className="ui-text-muted">—</span>
                                    )}
                                  </td>
                                );
                              })}
                            </tr>
                          ))}
                        </tbody>
                    </ResponsiveDataTable>
                  </div>
                ) : null
              )}

              {/* Scalar Extracted Fields */}
              {scalarEvidences.length > 0 && (
                <div className="space-y-2">
                  <h3 className="text-xs font-semibold tracking-wider text-slate-400 uppercase">
                    Extracted Fields &amp; Source Evidence
                  </h3>
                  <div className="grid gap-2 sm:grid-cols-2">
                    {scalarEvidences.map((ev) => (
                      <div key={ev.id} className="rounded-xl border border-slate-800 bg-slate-950/60 p-3 text-xs">
                        <div className="flex items-center justify-between gap-2">
                          <span className="font-semibold text-slate-300">{fieldLabel(ev.role, ev.fieldKey)}</span>
                          <div className="flex items-center gap-2">
                            <button
                              type="button"
                              onClick={(e) => openSourcePreview(ev, e.currentTarget)}
                              className={`${COMPACT_TARGET_CLASS} px-1.5 py-1 text-sky-400 hover:underline`}
                            >
                              p.{ev.pageNumber}
                            </button>
                            <button
                              type="button"
                              onClick={(e) => startEdit(ev, e.currentTarget)}
                              className={`${COMPACT_TARGET_CLASS} gap-1 px-1.5 py-1 text-slate-400 hover:text-emerald-300`}
                            >
                              <Icon icon={Edit3} className="h-3 w-3" /> Edit
                            </button>
                          </div>
                        </div>
                        <p className="mt-1 font-mono text-sm text-white">
                          {ev.rawValue ?? '—'}{' '}
                          {ev.currency && <span className="text-xs text-slate-400">({ev.currency})</span>}
                        </p>
                        {ev.isOverridden && (
                          <p className="mt-1 text-[11px] text-amber-300">
                            Corrected by {ev.overriddenBy} (was: {ev.originalRawValue ?? 'empty'})
                          </p>
                        )}
                      </div>
                    ))}
                  </div>
                </div>
              )}

              {/* Inline Field Correction Form */}
              {editingEvidence && (
                <form
                  onSubmit={handleSaveCorrection}
                  className="space-y-3 rounded-xl border border-emerald-500/40 bg-emerald-500/5 p-4 text-xs"
                >
                  <h3 className="font-semibold text-emerald-300">
                    Correct {fieldLabel(editingEvidence.role, editingEvidence.fieldKey)}
                    {editingEvidence.rowIndex ? ` (Row ${editingEvidence.rowIndex})` : ''}
                  </h3>
                  <div className="grid gap-3 sm:grid-cols-3">
                    <div>
                      <label htmlFor="edit-raw" className="block text-slate-300">New value</label>
                      <input
                        id="edit-raw"
                        ref={editInputRef}
                        type="text"
                        value={editValue}
                        onChange={(e) => setEditValue(e.target.value)}
                        className="ui-field mt-1 w-full rounded-lg px-2.5 py-1.5"
                      />
                    </div>
                    <div>
                      <label htmlFor="edit-currency" className="block text-slate-300">Currency (optional)</label>
                      <input
                        id="edit-currency"
                        type="text"
                        value={editCurrency}
                        onChange={(e) => setEditCurrency(e.target.value)}
                        placeholder="TRY / USD / EUR"
                        className="ui-field mt-1 w-full rounded-lg px-2.5 py-1.5"
                      />
                    </div>
                    <div>
                      <label htmlFor="edit-unit" className="block text-slate-300">Unit (optional)</label>
                      <input
                        id="edit-unit"
                        type="text"
                        value={editUnit}
                        onChange={(e) => setEditUnit(e.target.value)}
                        placeholder="mm / adet / kg"
                        className="ui-field mt-1 w-full rounded-lg px-2.5 py-1.5"
                      />
                    </div>
                  </div>
                  <div>
                    <label htmlFor="edit-reason" className="block text-slate-300">Reason (required)</label>
                    <input
                      id="edit-reason"
                      type="text"
                      required
                      value={editReason}
                      onChange={(e) => setEditReason(e.target.value)}
                      placeholder="Verified against original invoice line item"
                      className="ui-field mt-1 w-full rounded-lg px-2.5 py-1.5"
                    />
                  </div>
                  <div className="flex gap-2">
                    <button
                      type="submit"
                      disabled={busy || !editReason.trim()}
                      className="ui-btn-primary rounded-lg px-3.5 py-1.5 font-semibold disabled:opacity-50"
                    >
                      Save &amp; Recalculate Rules
                    </button>
                    <button
                      type="button"
                      onClick={() => setEditingEvidence(null)}
                      className="ui-btn-outline rounded-lg px-3.5 py-1.5"
                    >
                      Cancel
                    </button>
                  </div>
                </form>
              )}

              {/* Revision History */}
              {selectedCase.fieldRevisions.length > 0 && (
                <div className="space-y-2 rounded-xl border border-slate-800 bg-slate-950/60 p-4 text-xs">
                  <h3 className="flex items-center gap-1.5 font-semibold tracking-wider text-slate-400 uppercase">
                    <Icon icon={History} className="h-3.5 w-3.5" /> Field Correction History ({selectedCase.fieldRevisions.length})
                  </h3>
                  <ul className="space-y-1.5 text-slate-300">
                    {selectedCase.fieldRevisions.map((rev) => (
                      <li key={rev.id}>
                        <span className="font-mono text-sky-300">{rev.fieldKey}</span>
                        {rev.rowIndex ? ` [row ${rev.rowIndex}]` : ''}:{' '}
                        <span className="ui-text-muted line-through">{rev.oldRawValue ?? 'empty'}</span> →{' '}
                        <span className="font-semibold text-emerald-300">{rev.newRawValue ?? 'empty'}</span> by{' '}
                        <span className="text-white">{rev.actor}</span> — “{rev.reason}” ({rev.scenarioVersion})
                      </li>
                    ))}
                  </ul>
                </div>
              )}

              {/* Human Review Decision */}
              {selectedCase.processingStatus === 'Completed' && (
                <div className="space-y-3 rounded-xl border border-slate-800 bg-slate-950/60 p-4 text-xs">
                  <h3 className="font-semibold tracking-wider text-slate-400 uppercase">
                    Step 3 — Human Decision (Final approval stays with the specialist)
                  </h3>
                  <FormField
                    label="Decision note"
                    hint="Required to reject or to approve with Mismatch/Unknown findings."
                  >
                    {(controlProps) => (
                      <textarea
                        {...controlProps}
                        rows={2}
                        maxLength={1000}
                        value={reviewNote}
                        onChange={(e) => setReviewNote(e.target.value)}
                        className="ui-field mt-1.5 w-full rounded-lg px-3 py-2"
                      />
                    )}
                  </FormField>
                  <div className="flex flex-wrap gap-2">
                    <button
                      type="button"
                      disabled={busy}
                      onClick={() => void handleReview('Approved')}
                      className="ui-btn-primary rounded-lg px-4 py-1.5 font-semibold disabled:opacity-50"
                    >
                      Approve Case
                    </button>
                    <button
                      type="button"
                      disabled={busy}
                      onClick={() => void handleReview('Rejected')}
                      className="ui-btn-danger rounded-lg px-4 py-1.5 font-semibold disabled:opacity-50"
                    >
                      Reject Case
                    </button>
                  </div>
                </div>
              )}
            </>
          )}
        </section>
      </div>
    </div>
  );
}
