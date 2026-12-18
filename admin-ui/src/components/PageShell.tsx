import type { ReactNode } from 'react';
import { SkipLink } from './SkipLink';

interface PageShellProps {
  variant?: 'workspace' | 'centered';
  header?: ReactNode;
  mainId?: string;
  children: ReactNode;
}

export function PageShell({
  variant = 'workspace',
  header,
  mainId = 'main-content',
  children
}: PageShellProps) {
  const isCentered = variant === 'centered';

  return (
    <div className={isCentered ? 'flex min-h-screen flex-col bg-slate-950 text-slate-100' : 'min-h-screen bg-slate-950 text-slate-100'}>
      {header && <SkipLink href={`#${mainId}`} />}
      {header}
      <main
        id={mainId}
        tabIndex={-1}
        className={
          isCentered
            ? 'flex flex-1 items-center justify-center px-4 focus:outline-none'
            : 'mx-auto max-w-7xl space-y-6 px-6 py-6 focus:outline-none'
        }
      >
        {children}
      </main>
    </div>
  );
}
