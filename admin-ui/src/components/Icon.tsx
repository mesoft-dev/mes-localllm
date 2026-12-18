import type { LucideIcon, LucideProps } from 'lucide-react';

export interface IconProps extends Omit<LucideProps, 'aria-hidden' | 'aria-label' | 'role'> {
  icon: LucideIcon;
  /**
   * Accessible label for standalone informative icons.
   * Omit for decorative icons so they are hidden from assistive technology.
   */
  label?: string;
}

/**
 * Accessible wrapper for lucide-react icons.
 *
 * - Decorative (default, no `label`): sets `aria-hidden="true"` and `focusable="false"`.
 * - Informative (`label` provided): omits `aria-hidden`, sets `role="img"`, `aria-label={label}`, and `focusable="false"`.
 */
export function Icon({ icon: IconComponent, label, ...props }: IconProps) {
  const accessibleLabel = label?.trim();

  if (accessibleLabel) {
    return <IconComponent {...props} role="img" aria-label={accessibleLabel} focusable="false" />;
  }

  return <IconComponent {...props} aria-hidden="true" focusable="false" />;
}
