import assert from 'node:assert/strict';
import test from 'node:test';
import { loadAuditLogs } from '../src/auditLogs.ts';
import type { AuditLogItem } from '../src/types.ts';

class FakeApiError extends Error {
  readonly status: number;
  constructor(message: string, status: number) {
    super(message);
    this.status = status;
  }
}

test('loadAuditLogs returns logs and restricted=false when request succeeds', async () => {
  const sample: AuditLogItem[] = [
    {
      id: 'log-1',
      documentId: null,
      eventType: 'LoginSucceeded',
      severity: 'Info',
      actor: 'admin',
      message: "'admin' signed in.",
      dataLeftNetwork: false,
      metadataJson: '{}',
      createdAtUtc: '2026-01-01T00:00:00Z'
    }
  ];

  const result = await loadAuditLogs(async () => sample);
  assert.equal(result.restricted, false);
  assert.deepEqual(result.logs, sample);
});

test('loadAuditLogs degrades to empty array and restricted=true on 403 Forbidden', async () => {
  const result = await loadAuditLogs(async () => {
    throw new FakeApiError('Forbidden', 403);
  });

  assert.equal(result.restricted, true);
  assert.deepEqual(result.logs, []);
});

test('loadAuditLogs re-throws 401 Unauthorized so session expiry redirects to sign-in', async () => {
  await assert.rejects(
    () =>
      loadAuditLogs(async () => {
        throw new FakeApiError('Unauthorized', 401);
      }),
    (err: unknown) => err instanceof FakeApiError && err.status === 401
  );
});

test('loadAuditLogs re-throws 500 and network errors', async () => {
  await assert.rejects(
    () =>
      loadAuditLogs(async () => {
        throw new FakeApiError('Internal Server Error', 500);
      }),
    (err: unknown) => err instanceof FakeApiError && err.status === 500
  );

  await assert.rejects(
    () =>
      loadAuditLogs(async () => {
        throw new Error('Cannot reach backend');
      }),
    { message: 'Cannot reach backend' }
  );
});
