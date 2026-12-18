import { useEffect } from 'react';
import { AlertTriangle } from 'lucide-react';
import { Icon } from './Icon';
import { useLiveAnnouncer } from './LiveAnnouncer';

export type StatusBannerVariant = 'error' | 'notice';

export interface StatusBannerProps {
  variant: StatusBannerVariant;
  message: string;
  /** Change this value to re-announce an identical message on repeated triggers. */
  announcementKey?: string | number;
  /** Whether to render the leading warning icon (defaults to true). */
  showIcon?: boolean;
  /** Optional class override for padding/typography when embedded in compact cards. */
  className?: string;
}

const VARIANT_CLASSES: Record<StatusBannerVariant, string> = {
  error: 'border-rose-500/40 bg-rose-500/10 text-rose-200',
  notice: 'border-amber-500/40 bg-amber-500/10 text-amber-200'
};

const ICON_CLASSES: Record<StatusBannerVariant, string> = {
  error: 'text-rose-400',
  notice: 'text-amber-400'
};

export function StatusBanner({
  variant,
  message,
  announcementKey,
  showIcon = true,
  className
}: StatusBannerProps) {
  const { announce } = useLiveAnnouncer();

  useEffect(() => {
    if (!message.trim()) return;
    announce(message, variant === 'error' ? 'assertive' : 'polite');
  }, [announce, message, variant, announcementKey]);

  const sizeClass = className ?? 'px-4 py-3 text-sm';
  const baseClass = showIcon
    ? `flex items-center gap-2 rounded-xl border ${sizeClass} ${VARIANT_CLASSES[variant]}`
    : `rounded-xl border ${sizeClass} ${VARIANT_CLASSES[variant]}`;

  return (
    <div className={baseClass}>
      {showIcon && (
        <Icon icon={AlertTriangle} className={`h-4 w-4 shrink-0 ${ICON_CLASSES[variant]}`} />
      )}
      {showIcon ? <span>{message}</span> : message}
    </div>
  );
}
