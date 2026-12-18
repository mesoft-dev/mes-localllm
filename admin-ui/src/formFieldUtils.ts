/**
 * Joins optional ARIA ID reference strings into a single space-separated token list,
 * deduplicating tokens and returning `undefined` when no IDs are present.
 */
export function buildDescribedBy(...ids: Array<string | undefined | null | false>): string | undefined {
  const tokens = ids
    .flatMap((value) => (typeof value === 'string' ? value.trim().split(/\s+/) : []))
    .filter(Boolean);
  return tokens.length > 0 ? Array.from(new Set(tokens)).join(' ') : undefined;
}
