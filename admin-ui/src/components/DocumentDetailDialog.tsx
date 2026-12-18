import { useEffect, useId, useRef, useState } from 'react';
import { ShieldCheck, Globe, Cpu, AlertTriangle, X, Trash2, ExternalLink } from 'lucide-react';
import { Icon } from './Icon';
import { api } from '../api';
import type { DataEgressPolicy, DocumentDetail, FrontierPreviewResponse, ReviewDecision } from '../types';
import { FormField } from './FormField';

interface Props {
  document: DocumentDetail | null;
  defaultEgressPolicy?: DataEgressPolicy;
  onClose: () => void;
  onReview: (id: string, decision: ReviewDecision, note: string) => Promise<void>;
  onDelete: (id: string, reason?: string) => Promise<void>;
  onEscalate?: (
    id: string,
    contentDigest: string,
    policyVersion: string,
    egressPolicy: DataEgressPolicy
  ) => Promise<void>;
}

export function DocumentDetailDialog({
  document,
  defaultEgressPolicy = 'LocalOnly',
  onClose,
  onReview,
  onDelete,
  onEscalate
}: Props) {
  const dialogRef = useRef<HTMLDialogElement>(null);
  const titleId = useId();
  const [note, setNote] = useState('');
  const [busy, setBusy] = useState(false);
  // Each error is shown next to the action that caused it, and nowhere else.
  const [actionError, setActionError] = useState<{ where: 'review' | 'delete' | 'frontier'; text: string } | null>(null);
  const [confirmDelete, setConfirmDelete] = useState(false);
  const [deleteReason, setDeleteReason] = useState('');
  const [showPdf, setShowPdf] = useState(false);
  const [frontierPolicy, setFrontierPolicy] = useState<DataEgressPolicy>('RedactedFrontier');
  const [frontierPreview, setFrontierPreview] = useState<FrontierPreviewResponse | null>(null);
  const [loadingPreview, setLoadingPreview] = useState(false);
  const deleteTriggerRef = useRef<HTMLButtonElement>(null);
  const keepItBtnRef = useRef<HTMLButtonElement>(null);
  const prevConfirmDeleteRef = useRef(false);
  const prevDocumentIdRef = useRef<string | undefined>(undefined);

  // A different document starts with a clean form.
  const documentId = document?.id;
  useEffect(() => {
    setNote('');
    setActionError(null);
    setConfirmDelete(false);
    setDeleteReason('');
    setShowPdf(false);
    setFrontierPreview(null);
    setFrontierPolicy(defaultEgressPolicy === 'AllowFrontier' ? 'AllowFrontier' : 'RedactedFrontier');
  }, [documentId, defaultEgressPolicy]);

  useEffect(() => {
    const sameDocument = documentId !== undefined && prevDocumentIdRef.current === documentId;
    const wasConfirming = prevConfirmDeleteRef.current;
    prevDocumentIdRef.current = documentId;

    if (!sameDocument) {
      prevConfirmDeleteRef.current = false;
      return;
    }

    prevConfirmDeleteRef.current = confirmDelete;

    if (confirmDelete && !wasConfirming) {
      if (keepItBtnRef.current?.isConnected) {
        keepItBtnRef.current.focus();
      }
    } else if (!confirmDelete && wasConfirming) {
      if (deleteTriggerRef.current?.isConnected) {
        deleteTriggerRef.current.focus();
      }
    }
  }, [confirmDelete, documentId]);

  const run = async (where: 'review' | 'delete' | 'frontier', action: () => Promise<void>) => {
    setBusy(true);
    setActionError(null);
    try {
      await action();
      setNote('');
      setConfirmDelete(false);
    } catch (err) {
      setActionError({ where, text: err instanceof Error ? err.message : 'That did not work.' });
    } finally {
      setBusy(false);
    }
  };

  const handleLoadPreview = async () => {
    if (!document) return;
    setLoadingPreview(true);
    setActionError(null);
    try {
      const preview = await api.getFrontierPreview(document.id, frontierPolicy);
      setFrontierPreview(preview);
    } catch (err) {
      setActionError({ where: 'frontier', text: err instanceof Error ? err.message : 'Could not load Frontier preview.' });
    } finally {
      setLoadingPreview(false);
    }
  };

  useEffect(() => {
    const dialog = dialogRef.current;
    if (!dialog) return;

    if (document && !dialog.open) {
      dialog.showModal();
    } else if (!document && dialog.open) {
      dialog.close();
    }
  }, [document]);

  useEffect(() => {
    const dialog = dialogRef.current;
    if (!dialog) return;

    const handleClose = () => {
      dialog.returnValue = '';
      onClose();
    };
    dialog.addEventListener('close', handleClose);

    // Fallback for browsers without native <dialog closedby="any"> support (e.g. Safari)
    let cleanupFallback: (() => void) | undefined;
    if (!('closedBy' in HTMLDialogElement.prototype)) {
      const outside = (e: PointerEvent) => {
        const r = dialog.getBoundingClientRect();
        return e.clientX < r.left || e.clientX > r.right || e.clientY < r.top || e.clientY > r.bottom;
      };
      let pressedOutside = false;
      const onDown = (e: PointerEvent) => {
        pressedOutside = outside(e);
      };
      const onUp = (e: PointerEvent) => {
        if (pressedOutside && outside(e)) {
          dialog.close();
        }
      };
      dialog.addEventListener('pointerdown', onDown);
      dialog.addEventListener('pointerup', onUp);
      cleanupFallback = () => {
        dialog.removeEventListener('pointerdown', onDown);
        dialog.removeEventListener('pointerup', onUp);
      };
    }

    return () => {
      dialog.removeEventListener('close', handleClose);
      cleanupFallback?.();
    };
  }, [onClose]);

  return (
    <dialog
      ref={dialogRef}
      className="doc-dialog shadow-2xl"
      aria-labelledby={titleId}
      {...({ closedby: 'any' } as Record<string, string>)}
    >
      {document && (
        <>
          <header className="flex items-start justify-between gap-4 border-b border-slate-800 px-6 py-4">
            <div>
              <h1 id={titleId} className="text-lg font-semibold text-white">
                {document.fileName}
              </h1>
              <p className="mt-1 text-xs text-slate-400">
                Policy: <span className="text-slate-200">{document.policyNumber ?? 'N/A'}</span> · Claim:{' '}
                <span className="text-slate-200">{document.claimNumber ?? 'N/A'}</span> · Pages: {document.pageCount}
              </p>
            </div>
            <form method="dialog">
              <button
                type="submit"
                value="close"
                autoFocus
                aria-label="Close document details"
                className="rounded-lg p-1.5 text-slate-400 hover:bg-slate-800 hover:text-white"
              >
                <Icon icon={X} className="h-5 w-5" />
              </button>
            </form>
          </header>

          <div className="space-y-6 overflow-y-auto px-6 py-5 text-sm">
            <dl className="grid gap-4 rounded-xl border border-slate-800 bg-slate-900/60 p-4 sm:grid-cols-3">
              <div>
                <dt className="text-xs text-slate-400">Verdict</dt>
                <dd
                  className={`mt-1 font-semibold ${
                    document.status === 'Failed' || document.complianceStatus === 'NonCompliant'
                      ? 'text-rose-300'
                      : document.status !== 'Completed'
                        ? 'text-slate-300'
                        : document.complianceStatus === 'Compliant'
                          ? 'text-emerald-300'
                          : 'text-amber-300'
                  }`}
                >
                  {document.status === 'Failed'
                    ? 'Processing failed'
                    : document.status !== 'Completed'
                      ? document.status
                      : document.complianceStatus}
                </dd>
              </div>
              <div>
                <dt className="text-xs text-slate-400">Risk level</dt>
                <dd className="mt-1 font-semibold text-slate-100">
                  {document.status !== 'Completed' ? '—' : document.riskLevel}
                </dd>
              </div>
              <div>
                <dt className="text-xs text-slate-400">Amount</dt>
                <dd className="mt-1 font-semibold text-slate-100">
                  {document.totalAmountTry === null ? '—' : `${document.totalAmountTry.toLocaleString('tr-TR')} TL`}
                </dd>
              </div>
            </dl>

            <p className="text-xs text-slate-400">
              Uploaded {new Date(document.uploadedAtUtc).toLocaleString()} · Policy applied: {document.appliedEgressPolicy}
            </p>

            {document.status === 'Completed' && (
              <section
                aria-labelledby="review-heading"
                className={`rounded-xl border p-4 ${
                  document.reviewDecision === 'Approved'
                    ? 'border-emerald-500/40 bg-emerald-500/5'
                    : document.reviewDecision === 'Rejected'
                      ? 'border-rose-500/40 bg-rose-500/5'
                      : 'border-slate-800 bg-slate-900/60'
                }`}
              >
                <h2 id="review-heading" className="text-xs font-semibold tracking-wider text-slate-400 uppercase">
                  Your decision
                </h2>
                <p className="mt-2 font-semibold text-slate-100">
                  {document.reviewDecision === 'Pending' ? 'Awaiting review' : document.reviewDecision}
                  {document.reviewedBy && (
                    <span className="ml-2 text-xs font-normal text-slate-400">
                      by {document.reviewedBy}
                      {document.reviewedAtUtc ? `, ${new Date(document.reviewedAtUtc).toLocaleString()}` : ''}
                    </span>
                  )}
                </p>
                {document.reviewNote && <p className="mt-1 text-slate-300">“{document.reviewNote}”</p>}

                <FormField
                  id="review-note"
                  label={`Note (needed to reject${document.approvalNoteReason ? ', and to approve this document' : ''})`}
                  hint={
                    document.approvalNoteReason
                      ? `Approving needs a note because ${document.approvalNoteReason}.`
                      : undefined
                  }
                  hintClassName="mt-1 text-xs text-amber-300"
                  error={actionError?.where === 'review' ? actionError.text : undefined}
                  errorClassName="mt-2 text-xs text-rose-300"
                  className="mt-3"
                >
                  {(controlProps) => (
                    <textarea
                      {...controlProps}
                      rows={2}
                      maxLength={1000}
                      value={note}
                      onChange={(e) => setNote(e.target.value)}
                      className="ui-field mt-1.5 w-full rounded-lg px-3 py-2 text-sm"
                    />
                  )}
                </FormField>
                <div className="mt-3 flex flex-wrap gap-2">
                  <button
                    type="button"
                    disabled={busy}
                    onClick={() => void run('review', () => onReview(document.id, 'Approved', note))}
                    className="ui-btn-primary rounded-lg px-4 py-1.5 text-xs font-semibold disabled:opacity-50"
                  >
                    Approve
                  </button>
                  <button
                    type="button"
                    disabled={busy}
                    onClick={() => void run('review', () => onReview(document.id, 'Rejected', note))}
                    className="ui-btn-danger rounded-lg px-4 py-1.5 text-xs font-semibold disabled:opacity-50"
                  >
                    Reject
                  </button>
                  {document.reviewDecision !== 'Pending' && (
                    <button
                      type="button"
                      disabled={busy}
                      onClick={() => void run('review', () => onReview(document.id, 'Pending', ''))}
                      className="ui-btn-outline rounded-lg px-4 py-1.5 text-xs font-medium disabled:opacity-50"
                    >
                      Reopen
                    </button>
                  )}
                </div>
              </section>
            )}

            <div className="flex flex-wrap gap-2">
              <span className="inline-flex items-center gap-1.5 rounded-full bg-slate-800 px-3 py-1 text-xs font-medium text-slate-200">
                Category: {document.category} ({Math.round(document.classificationConfidence * 100)}%)
              </span>
              <span
                className={`inline-flex items-center gap-1.5 rounded-full px-3 py-1 text-xs font-medium ${
                  document.dataLeftNetwork
                    ? 'bg-amber-500/15 text-amber-300 ring-1 ring-amber-500/30'
                    : 'bg-emerald-500/15 text-emerald-300 ring-1 ring-emerald-500/30'
                }`}
              >
                <Icon icon={document.dataLeftNetwork ? Globe : ShieldCheck} className="h-3.5 w-3.5" />
                {!document.dataLeftNetwork
                  ? document.externalCallState === 'BlockedByPolicy'
                    ? '100% Local — External Blocked by Policy'
                    : '100% Local — Zero Data Egress'
                  : document.externalCallState === 'Succeeded' || document.frontierEscalationExecuted
                    ? 'Frontier Call Succeeded'
                    : document.externalCallState === 'Failed'
                      ? 'Frontier Reply Invalid / Failed'
                      : 'External Call Uncertain (No Reply)'}
                {document.externalCallRequestId ? ` · #${document.externalCallRequestId.slice(0, 8)}` : ''}
              </span>
              {document.piiDetected && (
                <span className="inline-flex items-center gap-1.5 rounded-full bg-indigo-500/15 px-3 py-1 text-xs font-medium text-indigo-300 ring-1 ring-indigo-500/30">
                  KVKK PII Detected ({document.piiRedactedCount} fields)
                </span>
              )}
              {document.isDuplicate && (
                <span className="inline-flex items-center gap-1.5 rounded-full bg-amber-500/15 px-3 py-1 text-xs font-medium text-amber-300 ring-1 ring-amber-500/30">
                  Duplicate of {document.duplicateOfFileName ?? document.duplicateOfId ?? 'earlier upload'}
                </span>
              )}
            </div>

            {document.summary && (
              <section className="rounded-xl border border-slate-800 bg-slate-900/60 p-4">
                <h2 className="text-xs font-semibold tracking-wider text-slate-400 uppercase">AI Summary</h2>
                <p className="mt-2 text-slate-200">{document.summary}</p>
              </section>
            )}

            {document.findings.length > 0 && (
              <section className="rounded-xl border border-slate-800 bg-slate-900/60 p-4">
                <h2 className="flex items-center gap-2 text-xs font-semibold tracking-wider text-slate-400 uppercase">
                  <Icon icon={AlertTriangle} className="h-4 w-4 text-amber-400" /> Compliance & Audit Findings
                </h2>
                <ul className="mt-2 list-disc space-y-1 pl-5 text-slate-200">
                  {document.findings.map((finding, idx) => (
                    <li key={idx}>{finding}</li>
                  ))}
                </ul>
              </section>
            )}

            {document.frontierAnalysisSummary && (
              <section className="rounded-xl border border-amber-500/30 bg-amber-500/10 p-4">
                <h2 className="text-xs font-semibold tracking-wider text-amber-300 uppercase">
                  Frontier Specialist Analysis
                </h2>
                <p className="mt-2 text-amber-100">{document.frontierAnalysisSummary}</p>
              </section>
            )}

            {document.status === 'Completed' && onEscalate && (
              <section
                aria-labelledby="frontier-heading"
                className="rounded-xl border border-slate-800 bg-slate-900/60 p-4"
              >
                <div className="flex flex-wrap items-center justify-between gap-2">
                  <h2 id="frontier-heading" className="text-xs font-semibold tracking-wider text-slate-400 uppercase">
                    Frontier Escalation (Preview &amp; Approve)
                  </h2>
                  {document.frontierEscalationRecommended && !document.frontierEscalationExecuted && (
                    <span className="rounded-full bg-amber-500/15 px-2.5 py-0.5 text-xs font-medium text-amber-300">
                      Recommended by local audit
                    </span>
                  )}
                </div>
                <p className="mt-1.5 text-xs text-slate-400">
                  Review the exact payload and digest before sending any data to an external Frontier model.
                </p>

                <div className="mt-3 flex flex-wrap items-center gap-2">
                  <select
                    aria-label="Frontier escalation mode"
                    value={frontierPolicy}
                    onChange={(e) => {
                      setFrontierPolicy(e.target.value as DataEgressPolicy);
                      setFrontierPreview(null);
                    }}
                    className="rounded-lg border border-slate-700 bg-slate-950 px-3 py-1.5 text-xs text-slate-100"
                  >
                    <option value="RedactedFrontier">RedactedFrontier (Allowlisted Fields Only)</option>
                    <option value="AllowFrontier" disabled={defaultEgressPolicy !== 'AllowFrontier'}>
                      AllowFrontier (Raw Text)
                    </option>
                  </select>
                  <button
                    type="button"
                    disabled={loadingPreview || busy}
                    onClick={() => void handleLoadPreview()}
                    className="rounded-lg border border-slate-700 px-3 py-1.5 text-xs font-medium text-slate-200 hover:bg-slate-800 disabled:opacity-50"
                  >
                    {loadingPreview ? 'Loading preview…' : 'Preview Frontier Payload'}
                  </button>
                </div>

                {frontierPreview && (
                  <div className="mt-3 space-y-3 rounded-lg border border-slate-800 bg-slate-950/80 p-3 text-xs">
                    <div className="flex flex-wrap gap-x-4 gap-y-1 text-slate-400">
                      <span>
                        Effective policy: <strong className="text-slate-200">{frontierPreview.effectivePolicy}</strong>
                      </span>
                      <span>
                        Policy version: <code className="text-slate-200">{frontierPreview.policyVersion}</code>
                      </span>
                      <span>
                        Digest: <code className="text-slate-200">{frontierPreview.contentDigest.slice(0, 16)}…</code>
                      </span>
                    </div>

                    <div>
                      <p className="font-medium text-slate-300">Allowlisted Structured Package</p>
                      <pre className="mt-1 overflow-x-auto rounded bg-slate-900 p-2 text-slate-300">
                        {JSON.stringify(frontierPreview.package, null, 2)}
                      </pre>
                    </div>

                    {frontierPreview.rawText !== null && (
                      <div>
                        <p className="font-medium text-amber-300">
                          Raw Document Text (included under AllowFrontier)
                        </p>
                        <pre className="mt-1 max-h-40 overflow-auto rounded border border-amber-500/30 bg-slate-900 p-2 whitespace-pre-wrap text-amber-100">
                          {frontierPreview.rawText}
                        </pre>
                      </div>
                    )}

                    {!frontierPreview.allowed ? (
                      <p className="text-amber-300">
                        External dispatch is currently blocked by the active egress policy or Frontier settings.
                      </p>
                    ) : (
                      <button
                        type="button"
                        disabled={busy}
                        onClick={() =>
                          void run('frontier', async () => {
                            await onEscalate(
                              document.id,
                              frontierPreview.contentDigest,
                              frontierPreview.policyVersion,
                              frontierPreview.effectivePolicy
                            );
                            setFrontierPreview(null);
                          })
                        }
                        className="inline-flex items-center gap-1.5 rounded-lg bg-amber-600 px-4 py-1.5 text-xs font-semibold text-white hover:bg-amber-500 disabled:opacity-50"
                      >
                        <Icon icon={Globe} className="h-3.5 w-3.5" />
                        {busy ? 'Dispatching…' : 'Approve & Send to Frontier'}
                      </button>
                    )}
                  </div>
                )}

                {actionError?.where === 'frontier' && (
                  <p role="alert" className="mt-2 text-xs text-rose-300">
                    {actionError.text}
                  </p>
                )}
              </section>
            )}

            <section aria-labelledby="original-heading" className="rounded-xl border border-slate-800 bg-slate-900/60 p-4">
              <h2 id="original-heading" className="text-xs font-semibold tracking-wider text-slate-400 uppercase">
                Original PDF
              </h2>
              {document.hasOriginalFile ? (
                <>
                  <div className="mt-3 flex flex-wrap gap-2">
                    <button
                      type="button"
                      aria-expanded={showPdf}
                      aria-controls="original-pdf-preview"
                      onClick={() => setShowPdf((v) => !v)}
                      className="ui-btn-outline rounded-lg px-3 py-1 text-xs font-medium"
                    >
                      {showPdf ? 'Hide here' : 'Show here'}
                    </button>
                    <a
                      href={api.documentFileUrl(document.id)}
                      target="_blank"
                      rel="noreferrer"
                      className="ui-btn-outline inline-flex items-center gap-1 rounded-lg px-3 py-1 text-xs font-medium"
                    >
                      <Icon icon={ExternalLink} className="h-3.5 w-3.5" /> Open in a new tab
                    </a>
                  </div>
                  {showPdf && (
                    <div id="original-pdf-preview" className="mt-3">
                      <iframe
                        src={api.documentFileUrl(document.id)}
                        title={`Original PDF: ${document.fileName}`}
                        className="h-[28rem] w-full rounded-lg border border-slate-700 bg-white"
                      />
                    </div>
                  )}
                </>
              ) : (
                <p className="mt-2 text-slate-400">
                  The original file was not kept. Documents uploaded before this feature existed have none.
                </p>
              )}
            </section>

            <section>
              <h2 className="mb-3 text-xs font-semibold tracking-wider text-slate-400 uppercase">
                Microsoft Agent Framework Execution Trace ({document.agentSteps.length} Steps)
              </h2>
              <div className="space-y-3">
                {document.agentSteps.map((step) => (
                  <div key={step.id} className="rounded-xl border border-slate-800 bg-slate-900/70 p-4">
                    <div className="flex flex-wrap items-center justify-between gap-2">
                      <div className="flex items-center gap-2 font-medium text-white">
                        <Icon icon={Cpu} className="h-4 w-4 text-sky-400" />
                        <span>
                          #{step.stepOrder} {step.agentName}
                        </span>
                        <span className="rounded bg-slate-800 px-2 py-0.5 text-xs text-slate-300">
                          {step.modelName}
                        </span>
                      </div>
                      <div className="flex items-center gap-2 text-xs text-slate-400">
                        <span>{step.durationMs} ms</span>
                        {!step.succeeded ? (
                          <span className="rounded-full bg-rose-500/20 px-2 py-0.5 text-rose-300">Call failed</span>
                        ) : step.outputValid === false ? (
                          <span className="rounded-full bg-amber-500/20 px-2 py-0.5 text-amber-300">Invalid output</span>
                        ) : null}
                        <span
                          className={`rounded-full px-2 py-0.5 ${
                            step.dataLeftNetwork
                              ? 'bg-amber-500/20 text-amber-300'
                              : 'bg-emerald-500/20 text-emerald-300'
                          }`}
                        >
                          {step.dataLeftNetwork ? 'External API' : 'Local On-Prem'}
                        </span>
                      </div>
                    </div>
                    {step.validationError && (
                      <p className="mt-2 text-xs text-amber-300">Validation: {step.validationError}</p>
                    )}
                    <pre className="mt-3 overflow-x-auto rounded-lg bg-slate-950 p-3 text-xs text-slate-300">
                      {step.outputJson}
                    </pre>
                  </div>
                ))}
              </div>
            </section>

            <section aria-labelledby="delete-heading" className="rounded-xl border border-rose-500/30 p-4">
              <h2 id="delete-heading" className="text-xs font-semibold tracking-wider text-rose-300 uppercase">
                Delete
              </h2>
              {confirmDelete ? (
                <div className="mt-2 space-y-3">
                  <p className="text-slate-200">
                    Delete this document, its stored PDF and its agent steps? This cannot be undone. The audit log keeps a record that
                    you deleted it.
                  </p>
                  <div>
                    <label htmlFor="delete-reason" className="block text-xs font-medium text-slate-300">
                      Reason (optional, saved in the audit log)
                    </label>
                    <input
                      id="delete-reason"
                      type="text"
                      maxLength={300}
                      value={deleteReason}
                      onChange={(e) => setDeleteReason(e.target.value)}
                      placeholder="e.g. Uploaded wrong file or duplicate test"
                      className="ui-field mt-1 w-full rounded-lg px-3 py-1.5 text-xs"
                    />
                  </div>
                  <div className="flex gap-2">
                    <button
                      type="button"
                      disabled={busy}
                      onClick={() => void run('delete', () => onDelete(document.id, deleteReason))}
                      className="ui-btn-danger inline-flex items-center gap-1.5 rounded-lg px-4 py-1.5 text-xs font-semibold disabled:opacity-50"
                    >
                      <Icon icon={Trash2} className="h-3.5 w-3.5" /> Yes, delete it
                    </button>
                    <button
                      ref={keepItBtnRef}
                      type="button"
                      onClick={() => setConfirmDelete(false)}
                      className="ui-btn-outline rounded-lg px-4 py-1.5 text-xs font-medium"
                    >
                      Keep it
                    </button>
                  </div>
                  {actionError?.where === 'delete' && (
                    <p role="alert" className="text-xs text-rose-300">
                      {actionError.text}
                    </p>
                  )}
                </div>
              ) : (
                <button
                  ref={deleteTriggerRef}
                  type="button"
                  onClick={() => setConfirmDelete(true)}
                  className="mt-2 inline-flex items-center gap-1.5 rounded-lg border border-rose-500/40 px-3 py-1 text-xs font-medium text-rose-300 hover:bg-rose-500/10"
                >
                  <Icon icon={Trash2} className="h-3.5 w-3.5" /> Delete this document
                </button>
              )}
            </section>
          </div>
        </>
      )}
    </dialog>
  );
}
