import { useCallback, useEffect, useId, useRef, useState, type ReactNode, type RefObject } from 'react';

type ResponsiveDataTableAccessibilityProps =
  | {
      /** Visible caption rendered inside `<table>` and linked to the scrollable region via `aria-labelledby`. */
      caption: ReactNode;
      captionId?: string;
      captionClassName?: string;
      ariaLabel?: string;
    }
  | {
      /** Explicit accessible name for the scrollable region and table when a visible heading already names the table. */
      ariaLabel: string;
      caption?: ReactNode;
      captionId?: string;
      captionClassName?: string;
    };

export type ResponsiveDataTableProps = ResponsiveDataTableAccessibilityProps & {
  /** Additional classes for the `<table>` element (e.g. `text-sm` or `text-xs`). */
  tableClassName?: string;
  /** Additional classes for the `.table-wrapper` scrollable region. */
  wrapperClassName?: string;
  /** Optional ref to the focusable scroll region, e.g. to move focus there after a row is removed. */
  regionRef?: RefObject<HTMLDivElement | null>;
  /** Table sections (`<thead>`, `<tbody>`, optional `<tfoot>`). */
  children: ReactNode;
};

/**
 * Shared accessible data table container preserving native HTML `<table>` semantics
 * across all viewport widths with a keyboard-focusable scrollable region and overflow hint.
 */
export function ResponsiveDataTable({
  caption,
  captionId,
  captionClassName = 'mb-3 text-left text-sm font-semibold text-slate-200',
  ariaLabel,
  tableClassName = 'text-left text-sm',
  wrapperClassName = '',
  regionRef,
  children
}: ResponsiveDataTableProps) {
  const generatedId = useId();
  const resolvedCaptionId = captionId ?? `table-caption-${generatedId}`;
  const wrapperRef = useRef<HTMLDivElement | null>(null);
  const setWrapper = useCallback(
    (el: HTMLDivElement | null) => {
      wrapperRef.current = el;
      if (regionRef) regionRef.current = el;
    },
    [regionRef]
  );
  const [scrollState, setScrollState] = useState({
    hasOverflow: false,
    canScrollLeft: false,
    canScrollRight: false
  });

  const updateScrollState = useCallback(() => {
    const el = wrapperRef.current;
    if (!el) return;
    const maxScrollLeft = el.scrollWidth - el.clientWidth;
    const hasOverflow = maxScrollLeft > 1;
    const canScrollLeft = hasOverflow && el.scrollLeft > 1;
    const canScrollRight = hasOverflow && el.scrollLeft < maxScrollLeft - 1;
    setScrollState((prev) =>
      prev.hasOverflow === hasOverflow &&
      prev.canScrollLeft === canScrollLeft &&
      prev.canScrollRight === canScrollRight
        ? prev
        : { hasOverflow, canScrollLeft, canScrollRight }
    );
  }, []);

  useEffect(() => {
    updateScrollState();
    const el = wrapperRef.current;
    if (!el) return;

    if (typeof ResizeObserver !== 'undefined') {
      const observer = new ResizeObserver(updateScrollState);
      observer.observe(el);
      const table = el.querySelector('table');
      if (table) observer.observe(table);
      return () => observer.disconnect();
    }

    window.addEventListener('resize', updateScrollState);
    return () => window.removeEventListener('resize', updateScrollState);
  }, [updateScrollState]);

  const hasVisibleCaption = caption !== undefined && caption !== null;

  return (
    <div className="table-scroll-container">
      {scrollState.hasOverflow && (
        <p aria-hidden="true" className="mb-1.5 text-right text-[11px] text-slate-400">
          Scroll horizontally to view all columns →
        </p>
      )}
      <div className="relative">
        <div
          ref={setWrapper}
          tabIndex={0}
          role="region"
          aria-labelledby={hasVisibleCaption ? resolvedCaptionId : undefined}
          aria-label={!hasVisibleCaption ? ariaLabel : undefined}
          onScroll={updateScrollState}
          className={`table-wrapper${wrapperClassName ? ` ${wrapperClassName}` : ''}`}
        >
          <table className={`responsive-table${tableClassName ? ` ${tableClassName}` : ''}`}>
            {hasVisibleCaption ? (
              <caption id={resolvedCaptionId} className={captionClassName}>
                {caption}
              </caption>
            ) : (
              <caption className="sr-only">{ariaLabel}</caption>
            )}
            {children}
          </table>
        </div>
        {scrollState.canScrollLeft && (
          <div
            aria-hidden="true"
            className="pointer-events-none absolute inset-y-0 left-0 z-10 w-6 bg-gradient-to-r from-slate-900/90 to-transparent"
          />
        )}
        {scrollState.canScrollRight && (
          <div
            aria-hidden="true"
            className="pointer-events-none absolute inset-y-0 right-0 z-10 w-6 bg-gradient-to-l from-slate-900/90 to-transparent"
          />
        )}
      </div>
    </div>
  );
}
