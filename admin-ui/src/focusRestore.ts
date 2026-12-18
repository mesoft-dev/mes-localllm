export function pickPostDeleteTargetId(
  items: readonly { id: string }[],
  deletedId: string
): string | null {
  const index = items.findIndex((item) => item.id === deletedId);
  if (index === -1) return null;
  return items[index + 1]?.id ?? items[index - 1]?.id ?? null;
}
