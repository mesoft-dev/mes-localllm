import { useId, type ReactNode } from 'react';
import { buildDescribedBy } from '../formFieldUtils';

export interface FormFieldControlProps {
  id: string;
  'aria-invalid'?: true;
  'aria-describedby'?: string;
}

export interface FormFieldProps {
  /** Visible label text rendered in `<label htmlFor={inputId}>`. */
  label: ReactNode;
  /** Optional explicit control id; defaults to a stable `useId()` value. */
  id?: string;
  /** Optional persistent hint/instruction text linked via `aria-describedby`. */
  hint?: ReactNode;
  /** Optional inline error message rendered with `role="alert"` and linked via `aria-describedby`. */
  error?: ReactNode;
  /** Marks the control invalid when its error alert is rendered outside this field (e.g. a form-level alert). */
  invalid?: boolean;
  /** Optional extra space-separated element IDs to include in `aria-describedby`. */
  describedBy?: string;
  /** Optional className for the outer wrapper `<div>`. */
  className?: string;
  /** Optional className override for the `<label>`. */
  labelClassName?: string;
  /** Optional className override for the hint `<p>`. */
  hintClassName?: string;
  /** Optional className override for the inline error `<p>`. */
  errorClassName?: string;
  /** Render prop receiving accessible control attributes (`id`, `aria-invalid`, `aria-describedby`). */
  children: (controlProps: FormFieldControlProps) => ReactNode;
}

export function FormField({
  label,
  id,
  hint,
  error,
  invalid,
  describedBy,
  className,
  labelClassName = 'block text-xs font-medium text-slate-300',
  hintClassName = 'mt-1 text-xs text-slate-400',
  errorClassName = 'mt-1.5 text-xs text-rose-300',
  children
}: FormFieldProps) {
  const generatedId = useId();
  const inputId = id ?? generatedId;
  const hintId = `${generatedId}-hint`;
  const errorId = `${generatedId}-error`;

  const hasHint = Boolean(hint);
  const hasInlineError = Boolean(error);
  const isInvalid = Boolean(invalid || hasInlineError);

  const ariaDescribedBy = buildDescribedBy(
    hasHint && hintId,
    hasInlineError && errorId,
    describedBy
  );

  const controlProps: FormFieldControlProps = {
    id: inputId,
    ...(isInvalid ? { 'aria-invalid': true } : {}),
    ...(ariaDescribedBy ? { 'aria-describedby': ariaDescribedBy } : {})
  };

  return (
    <div className={className}>
      <label htmlFor={inputId} className={labelClassName}>
        {label}
      </label>
      {hasHint && (
        <p id={hintId} className={hintClassName}>
          {hint}
        </p>
      )}
      {children(controlProps)}
      {hasInlineError && (
        <p id={errorId} role="alert" className={errorClassName}>
          {error}
        </p>
      )}
    </div>
  );
}
