export function getNextTabIndex(key: string, currentIndex: number, count: number): number | null {
  if (count <= 0) return null;

  switch (key) {
    case 'ArrowRight':
      return (currentIndex + 1) % count;
    case 'ArrowLeft':
      return (currentIndex - 1 + count) % count;
    case 'Home':
      return 0;
    case 'End':
      return count - 1;
    default:
      return null;
  }
}

export function getTabId(prefix: string, id: string): string {
  return `${prefix}-tab-${id}`;
}

export function getTabPanelId(prefix: string, id: string): string {
  return `${prefix}-panel-${id}`;
}
