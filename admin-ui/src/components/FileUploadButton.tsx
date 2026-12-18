import type { ReactNode } from 'react';

export interface FileUploadButtonProps {
  children: ReactNode;
  accept?: string;
  disabled?: boolean;
  onFileSelect: (file: File | null) => void;
  className?: string;
  inputId?: string;
  ariaLabel?: string;
}

/**
 * Accessible file upload button pairing a visible <label> trigger with a native
 * sr-only <input type="file">. Keyboard focus on the hidden input is surfaced
 * on the visible trigger via `.file-upload-button` focus rules in index.css.
 */
export function FileUploadButton({
  children,
  accept,
  disabled = false,
  onFileSelect,
  className = '',
  inputId,
  ariaLabel
}: FileUploadButtonProps) {
  return (
    <label
      data-disabled={disabled ? '' : undefined}
      className={`file-upload-button inline-flex items-center gap-1.5 rounded-lg border border-slate-700 bg-slate-900 px-2.5 py-1 text-xs font-medium text-slate-200 ${
        disabled ? 'pointer-events-none cursor-not-allowed opacity-50' : 'cursor-pointer hover:bg-slate-800'
      } ${className}`.trim()}
    >
      {children}
      <input
        id={inputId}
        type="file"
        accept={accept}
        className="sr-only"
        disabled={disabled}
        aria-label={ariaLabel}
        onChange={(e) => {
          onFileSelect(e.target.files?.[0] ?? null);
          e.target.value = '';
        }}
      />
    </label>
  );
}
