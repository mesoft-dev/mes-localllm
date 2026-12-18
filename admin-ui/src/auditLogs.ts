import type { AuditLogItem } from './types';

export interface AuditLogsLoadResult {
  logs: AuditLogItem[];
  restricted: boolean;
}

export function isForbiddenError(err: unknown): boolean {
  return typeof err === 'object' && err !== null && 'status' in err && (err as { status?: unknown }).status === 403;
}

/**
 * Loads audit logs while degrading gracefully on 403 Forbidden (e.g. Specialist sessions).
 * All other errors (including 401 Unauthorized) are re-thrown so callers can redirect or display them.
 */
export async function loadAuditLogs(fetchLogs: () => Promise<AuditLogItem[]>): Promise<AuditLogsLoadResult> {
  try {
    const logs = await fetchLogs();
    return { logs, restricted: false };
  } catch (err) {
    if (isForbiddenError(err)) {
      return { logs: [], restricted: true };
    }
    throw err;
  }
}
