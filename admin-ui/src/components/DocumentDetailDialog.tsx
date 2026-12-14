import { useEffect, useId, useRef } from 'react';
import { ShieldCheck, Globe, Cpu, AlertTriangle, X } from 'lucide-react';
import type { DocumentDetail } from '../types';

interface Props {
  document: DocumentDetail | null;
  onClose: () => void;
}

export function DocumentDetailDialog({ document, onClose }: Props) {
  const dialogRef = useRef<HTMLDialogElement>(null);
  const titleId = useId();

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
                <X className="h-5 w-5" />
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
                      : document.complianceStatus === 'Compliant'
                        ? 'text-emerald-300'
                        : 'text-amber-300'
                  }`}
                >
                  {document.status === 'Failed' ? 'Processing failed' : document.complianceStatus}
                </dd>
              </div>
              <div>
                <dt className="text-xs text-slate-400">Risk level</dt>
                <dd className="mt-1 font-semibold text-slate-100">
                  {document.status === 'Failed' ? '—' : document.riskLevel}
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
                {document.dataLeftNetwork ? <Globe className="h-3.5 w-3.5" /> : <ShieldCheck className="h-3.5 w-3.5" />}
                {!document.dataLeftNetwork
                  ? '100% Local — Zero Data Egress'
                  : document.frontierEscalationExecuted
                    ? 'Frontier Escalated'
                    : 'Sent to Frontier, no reply'}
              </span>
              {document.piiDetected && (
                <span className="inline-flex items-center gap-1.5 rounded-full bg-indigo-500/15 px-3 py-1 text-xs font-medium text-indigo-300 ring-1 ring-indigo-500/30">
                  KVKK PII Detected ({document.piiRedactedCount} fields)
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
                  <AlertTriangle className="h-4 w-4 text-amber-400" /> Compliance & Audit Findings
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

            <section>
              <h2 className="mb-3 text-xs font-semibold tracking-wider text-slate-400 uppercase">
                Microsoft Agent Framework Execution Trace ({document.agentSteps.length} Steps)
              </h2>
              <div className="space-y-3">
                {document.agentSteps.map((step) => (
                  <div key={step.id} className="rounded-xl border border-slate-800 bg-slate-900/70 p-4">
                    <div className="flex flex-wrap items-center justify-between gap-2">
                      <div className="flex items-center gap-2 font-medium text-white">
                        <Cpu className="h-4 w-4 text-sky-400" />
                        <span>
                          #{step.stepOrder} {step.agentName}
                        </span>
                        <span className="rounded bg-slate-800 px-2 py-0.5 text-xs text-slate-300">
                          {step.modelName}
                        </span>
                      </div>
                      <div className="flex items-center gap-2 text-xs text-slate-400">
                        <span>{step.durationMs} ms</span>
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
                    <pre className="mt-3 overflow-x-auto rounded-lg bg-slate-950 p-3 text-xs text-slate-300">
                      {step.outputJson}
                    </pre>
                  </div>
                ))}
              </div>
            </section>
          </div>
        </>
      )}
    </dialog>
  );
}
