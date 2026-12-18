import { useRef, type KeyboardEvent, type ReactNode } from 'react';
import { getNextTabIndex, getTabId, getTabPanelId } from '../tabNavigation';

export interface TabItem<T extends string = string> {
  id: T;
  label: ReactNode;
  icon?: ReactNode;
}

export interface TabsProps<T extends string = string> {
  items: readonly TabItem<T>[];
  activeId: T;
  onChange: (id: T) => void;
  ariaLabel: string;
  idPrefix?: string;
  activationMode?: 'automatic' | 'manual';
  className?: string;
}

export function Tabs<T extends string>({
  items,
  activeId,
  onChange,
  ariaLabel,
  idPrefix = 'tabs',
  activationMode = 'automatic',
  className = ''
}: TabsProps<T>) {
  const tabRefs = useRef<Array<HTMLButtonElement | null>>([]);

  const handleKeyDown = (event: KeyboardEvent<HTMLButtonElement>, index: number) => {
    const nextIndex = getNextTabIndex(event.key, index, items.length);
    if (nextIndex === null) return;

    event.preventDefault();
    tabRefs.current[nextIndex]?.focus();
    if (activationMode === 'automatic') {
      onChange(items[nextIndex].id);
    }
  };

  return (
    <div
      role="tablist"
      aria-label={ariaLabel}
      className={`flex flex-wrap gap-2 border-b border-slate-800 pb-2 ${className}`.trim()}
    >
      {items.map((item, index) => {
        const isActive = item.id === activeId;
        return (
          <button
            key={item.id}
            ref={(el) => {
              tabRefs.current[index] = el;
            }}
            id={getTabId(idPrefix, item.id)}
            type="button"
            role="tab"
            aria-selected={isActive}
            aria-controls={getTabPanelId(idPrefix, item.id)}
            tabIndex={isActive ? 0 : -1}
            onClick={() => onChange(item.id)}
            onKeyDown={(e) => handleKeyDown(e, index)}
            className={`relative inline-flex items-center gap-2 rounded-lg px-4 py-2 text-sm font-medium transition focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-emerald-400 ${
              isActive
                ? 'bg-emerald-500/15 font-semibold text-emerald-300 ring-1 ring-emerald-500/30'
                : 'text-slate-400 hover:bg-slate-800 hover:text-white'
            }`}
          >
            {item.icon}
            <span>{item.label}</span>
            {isActive && (
              <span
                aria-hidden="true"
                className="pointer-events-none absolute right-2 bottom-0 left-2 h-0.5 rounded-full bg-emerald-400"
              />
            )}
          </button>
        );
      })}
    </div>
  );
}

export interface TabPanelProps<T extends string = string> {
  id: T;
  activeId: T;
  idPrefix?: string;
  className?: string;
  children: ReactNode;
}

export function TabPanel<T extends string>({
  id,
  activeId,
  idPrefix = 'tabs',
  className,
  children
}: TabPanelProps<T>) {
  if (id !== activeId) return null;

  return (
    <div
      role="tabpanel"
      id={getTabPanelId(idPrefix, id)}
      aria-labelledby={getTabId(idPrefix, id)}
      tabIndex={0}
      className={className ? `${className} focus:outline-none focus-visible:ring-2 focus-visible:ring-emerald-400/60` : 'focus:outline-none focus-visible:ring-2 focus-visible:ring-emerald-400/60'}
    >
      {children}
    </div>
  );
}
