/**
 * Keeps answers to list requests in order. A request that replaces the list (a new search, a refresh)
 * makes every earlier request stale; a request that adds to the list (show more) goes stale when one
 * that replaces it starts. A stale answer must not be shown, even if it arrives last.
 */
export function createLatestOnly() {
  let latest = 0;
  return {
    /** Starts a request that replaces the list. Call the returned function before using its answer. */
    replace(): () => boolean {
      const id = ++latest;
      return () => id === latest;
    },
    /** Starts a request that adds to the current list. */
    extend(): () => boolean {
      const id = latest;
      return () => id === latest;
    }
  };
}
