export type AnnouncementPoliteness = 'polite' | 'assertive';

export interface LiveAnnouncerQueue {
  announce: (message: string, politeness?: AnnouncementPoliteness) => void;
  dispose: () => void;
}

type TimerHandle = ReturnType<typeof setTimeout>;
type ScheduleFn = (callback: () => void, delayMs: number) => TimerHandle;
type CancelFn = (handle: TimerHandle) => void;

const DEFAULT_ANNOUNCE_DELAY_MS = 20;

/**
 * Coordinates polite and assertive live-region updates.
 * Clearing the channel before scheduling the next text ensures screen readers
 * (NVDA, JAWS, VoiceOver) re-announce identical consecutive messages.
 */
export function createLiveAnnouncerQueue(
  onUpdate: (politeness: AnnouncementPoliteness, message: string) => void,
  options?: {
    delayMs?: number;
    schedule?: ScheduleFn;
    cancel?: CancelFn;
  }
): LiveAnnouncerQueue {
  const delayMs = options?.delayMs ?? DEFAULT_ANNOUNCE_DELAY_MS;
  const schedule: ScheduleFn = options?.schedule ?? ((cb, ms) => globalThis.setTimeout(cb, ms));
  const cancel: CancelFn = options?.cancel ?? ((handle) => globalThis.clearTimeout(handle));

  const timers: Record<AnnouncementPoliteness, TimerHandle | null> = {
    polite: null,
    assertive: null
  };

  const clearTimer = (politeness: AnnouncementPoliteness) => {
    const existing = timers[politeness];
    if (existing !== null) {
      cancel(existing);
      timers[politeness] = null;
    }
  };

  return {
    announce(message: string, politeness: AnnouncementPoliteness = 'polite') {
      const trimmed = message.trim();
      if (!trimmed) return;

      clearTimer(politeness);
      // Clear first so a repeated identical message causes a distinct DOM mutation.
      onUpdate(politeness, '');
      timers[politeness] = schedule(() => {
        timers[politeness] = null;
        onUpdate(politeness, trimmed);
      }, delayMs);
    },

    dispose() {
      clearTimer('polite');
      clearTimer('assertive');
    }
  };
}

/**
 * Formats a complete sentence for polite screen reader announcements after a
 * debounced document filter/search request resolves.
 */
export function formatDocumentResultsAnnouncement(
  shownCount: number,
  totalCount: number,
  hasActiveFilters: boolean
): string {
  if (shownCount === 0 || totalCount === 0) {
    return hasActiveFilters ? 'No documents match your search.' : 'Showing 0 of 0 documents.';
  }
  const noun = totalCount === 1 ? 'document' : 'documents';
  return `Showing ${shownCount} of ${totalCount} ${noun}.`;
}
