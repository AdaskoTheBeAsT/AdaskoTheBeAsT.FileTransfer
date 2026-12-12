import assert from 'node:assert/strict';
import test from 'node:test';
import {
  cancelUpload,
  createUploadForm,
  fileProgressView,
  formatCancelUrl,
  getUploadStatus,
  isAsyncUploadAccepted,
  isTerminalJobStatus,
  pollUploadStatus,
  progressLabel,
  uploadStageFromJobStatus,
} from '../dist/index.js';

const files = [new File(['one'], 'same.txt'), new File(['seven!!'], 'same.txt')];

test('streaming puts ordered file sizes first even with duplicate filenames', () => {
  const parts = [...createUploadForm(files, 'multipart')];
  assert.deepEqual(parts[0], ['__uploadFileSizes', '[3,7]']);
  assert.deepEqual(parts.slice(1), files.map(file => ['files', file]));
});

test('buffered sends ordinary form files and empty uploads are refused', () => {
  assert.deepEqual([...createUploadForm(files, 'buffered')], files.map(file => ['files', file]));
  assert.throws(() => createUploadForm([], 'buffered'), /non-empty/);
  assert.throws(() => createUploadForm([new File([], 'empty.txt')], 'multipart'), /non-empty/);
});

test('progressLabel and fileProgressView cover PendingScan and Promoting async stages', () => {
  assert.equal(
    progressLabel({ stage: 'PendingScan', fileNumber: null, bytes: null, totalBytes: null, percentage: null }),
    'Queued for security scan',
  );
  assert.equal(
    progressLabel({ stage: 'Promoting', fileNumber: 2, bytes: null, totalBytes: null, percentage: null }),
    'Promoting to final storage (file 2)',
  );
  assert.equal(
    progressLabel({ stage: 'Promoting', fileNumber: null, bytes: null, totalBytes: null, percentage: null }),
    'Promoting to final storage',
  );
  assert.deepEqual(
    fileProgressView(
      { operationId: 'op', fileNumber: 1, stage: 'PendingScan', status: 'InProgress', bytes: null, totalBytes: null, percentage: null },
      'PendingScan',
    ),
    { label: 'Waiting for scan…', showProgress: false, percentage: null },
  );
  assert.deepEqual(
    fileProgressView(
      { operationId: 'op', fileNumber: 1, stage: 'Promoting', status: 'InProgress', bytes: 50, totalBytes: 100, percentage: 50 },
      'Promoting',
    ),
    { label: 'Promoting', showProgress: true, percentage: 50 },
  );
});

test('isAsyncUploadAccepted distinguishes 202 accepted responses from synchronous UploadResult', () => {
  const accepted = {
    jobId: '00000000-0000-0000-0000-000000000001',
    status: 'PendingScan',
    mode: 'DeferredWorker',
    statusUrl: '/uploads/status/00000000-0000-0000-0000-000000000001',
    files: [],
    fields: [],
  };
  const syncResult = { files: [], fields: [] };
  assert.equal(isAsyncUploadAccepted(accepted), true);
  assert.equal(isAsyncUploadAccepted(syncResult), false);
});

test('getUploadStatus and cancelUpload send Authorization header and parse status JSON', async () => {
  const originalFetch = globalThis.fetch;
  const calls = [];
  globalThis.fetch = async (url, init) => {
    calls.push({ url, method: init?.method, auth: new Headers(init?.headers).get('Authorization') });
    return new Response(
      JSON.stringify({
        jobId: '00000000-0000-0000-0000-000000000001',
        status: init?.method === 'DELETE' ? 'Canceled' : 'PendingScan',
        mode: 'DeferredWorker',
        createdAtUtc: '2026-01-01T00:00:00Z',
        updatedAtUtc: '2026-01-01T00:00:01Z',
        files: [],
      }),
      { status: 200, headers: { 'Content-Type': 'application/json' } },
    );
  };

  try {
    const status = await getUploadStatus('/uploads/status/1', () => 'tok-1');
    assert.equal(status.status, 'PendingScan');
    const canceled = await cancelUpload('/uploads/cancel/1', () => 'tok-2');
    assert.equal(canceled.status, 'Canceled');
    assert.deepEqual(calls, [
      { url: '/uploads/status/1', method: 'GET', auth: 'Bearer tok-1' },
      { url: '/uploads/cancel/1', method: 'DELETE', auth: 'Bearer tok-2' },
    ]);
  } finally {
    globalThis.fetch = originalFetch;
  }
});

test('isTerminalJobStatus, uploadStageFromJobStatus, formatCancelUrl, and pollUploadStatus track async lifecycle', async () => {
  assert.equal(isTerminalJobStatus('PendingScan'), false);
  assert.equal(isTerminalJobStatus('Scanning'), false);
  assert.equal(isTerminalJobStatus('Promoting'), false);
  assert.equal(isTerminalJobStatus('Completed'), true);
  assert.equal(isTerminalJobStatus('Rejected'), true);
  assert.equal(isTerminalJobStatus('Canceled'), true);
  assert.equal(isTerminalJobStatus('Expired'), true);

  assert.equal(uploadStageFromJobStatus('PendingScan'), 'PendingScan');
  assert.equal(uploadStageFromJobStatus('Promoting'), 'Promoting');
  assert.equal(uploadStageFromJobStatus('Expired'), 'Failed');
  assert.equal(formatCancelUrl('abc-123'), '/uploads/abc-123/cancel');
  assert.equal(formatCancelUrl('abc-123', '/api/jobs/{jobId}/stop'), '/api/jobs/abc-123/stop');

  const originalFetch = globalThis.fetch;
  const states = ['PendingScan', 'Scanning', 'Completed'];
  let index = 0;
  const observed = [];
  globalThis.fetch = async () => {
    const status = states[Math.min(index++, states.length - 1)];
    return new Response(
      JSON.stringify({
        jobId: '00000000-0000-0000-0000-000000000002',
        status,
        mode: 'DeferredWorker',
        createdAtUtc: '2026-01-01T00:00:00Z',
        updatedAtUtc: '2026-01-01T00:00:02Z',
        files: [],
      }),
      { status: 200, headers: { 'Content-Type': 'application/json' } },
    );
  };

  try {
    const terminal = await pollUploadStatus('/uploads/status/2', {
      intervalMs: 50,
      onStatus: s => observed.push(s.status),
    });
    assert.equal(terminal.status, 'Completed');
    assert.deepEqual(observed, ['PendingScan', 'Scanning', 'Completed']);
  } finally {
    globalThis.fetch = originalFetch;
  }
});

