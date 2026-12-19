import {
  cancelUpload,
  createSseProgressTransport,
  createUploadForm,
  dispatchProgressEvent,
  fileProgressView,
  formatCancelUrl,
  getUploadStatus,
  isAsyncUploadAccepted,
  isTerminalJobStatus,
  pollUploadStatus,
  progressLabel,
  resolveApiUrl,
  upload,
  uploadAsync,
  uploadStageFromJobStatus,
} from './upload-client';
import { createSignalRProgressTransport } from './signalr-transport';
import {
  applyBatchProgress,
  applyFileProgress,
  applyJobStatus,
  applyMimeDetectorProgress,
  applyScannerProgress,
  applyStorageTargetProgress,
  applySyncResult,
  applyUploadFailure,
  createLiveBatchState,
} from './live-snapshot-adapter';
import { toFileViews } from '../core/presentation';
import { demoActivityEvents, demoFiles } from '../core/demo';

const sampleFiles = [
  new File(['one'], 'same.txt', { type: 'text/plain' }),
  new File(['seven!!'], 'same.txt', { type: 'text/plain' }),
];

describe('upload-client', () => {
  it('puts ordered file sizes first for multipart streaming even with duplicate filenames', () => {
    const parts = [...createUploadForm(sampleFiles, 'multipart')];
    expect(parts[0]).toEqual(['__uploadFileSizes', '[3,7]']);
    expect(parts.slice(1)).toEqual(sampleFiles.map((file) => ['files', file]));
  });

  it('sends ordinary form files for buffered uploads and rejects empty selections', () => {
    expect([...createUploadForm(sampleFiles, 'buffered')]).toEqual(
      sampleFiles.map((file) => ['files', file]),
    );
    expect(() => createUploadForm([], 'buffered')).toThrow(/non-empty/);
    expect(() => createUploadForm([new File([], 'empty.txt')], 'multipart')).toThrow(/non-empty/);
  });

  it('resolves relative and absolute API URLs cleanly', () => {
    expect(resolveApiUrl('', '/uploads/form')).toBe('/uploads/form');
    expect(resolveApiUrl('https://api.example.com/', '/uploads/form')).toBe(
      'https://api.example.com/uploads/form',
    );
    expect(resolveApiUrl('https://api.example.com', 'events/uploads')).toBe(
      'https://api.example.com/events/uploads',
    );
  });

  it('covers PendingScan and Promoting async stages in labels and row views', () => {
    expect(
      progressLabel({
        stage: 'PendingScan',
        fileNumber: null,
        bytes: null,
        totalBytes: null,
        percentage: null,
      }),
    ).toBe('Queued for security scan');
    expect(
      progressLabel({
        stage: 'Promoting',
        fileNumber: 2,
        bytes: null,
        totalBytes: null,
        percentage: null,
      }),
    ).toBe('Promoting to final storage (file 2)');
    expect(
      fileProgressView(
        {
          operationId: 'op',
          fileNumber: 1,
          stage: 'Promoting',
          status: 'InProgress',
          bytes: 50,
          totalBytes: 100,
          percentage: 50,
        },
        'Promoting',
      ),
    ).toEqual({ label: 'Promoting', showProgress: true, percentage: 50 });
  });

  it('distinguishes 202 async accepted responses from synchronous results', () => {
    const accepted = {
      jobId: '00000000-0000-0000-0000-000000000001',
      status: 'PendingScan' as const,
      mode: 'DeferredWorker',
      statusUrl: '/uploads/status/00000000-0000-0000-0000-000000000001',
      files: [],
      fields: [],
    };
    expect(isAsyncUploadAccepted(accepted)).toBe(true);
    expect(isAsyncUploadAccepted({ files: [], fields: [] })).toBe(false);
  });

  it('tracks terminal job statuses, stage mapping, and cancel URL formatting', () => {
    expect(isTerminalJobStatus('PendingScan')).toBe(false);
    expect(isTerminalJobStatus('Scanning')).toBe(false);
    expect(isTerminalJobStatus('Promoting')).toBe(false);
    expect(isTerminalJobStatus('Completed')).toBe(true);
    expect(isTerminalJobStatus('Rejected')).toBe(true);
    expect(isTerminalJobStatus('Canceled')).toBe(true);
    expect(isTerminalJobStatus('Expired')).toBe(true);

    expect(uploadStageFromJobStatus('PendingScan')).toBe('PendingScan');
    expect(uploadStageFromJobStatus('Promoting')).toBe('Promoting');
    expect(uploadStageFromJobStatus('Expired')).toBe('Failed');
    expect(formatCancelUrl('abc-123')).toBe('/uploads/abc-123/cancel');
    expect(formatCancelUrl('abc-123', '/api/jobs/{jobId}/stop')).toBe('/api/jobs/abc-123/stop');
  });

  it('sends Authorization headers for status/cancel and polls to terminal status', async () => {
    const originalFetch = globalThis.fetch;
    const states = ['PendingScan', 'Scanning', 'Completed'] as const;
    let pollIdx = 0;
    const calls: { url: string; method?: string; auth: string | null }[] = [];

    globalThis.fetch = (async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      calls.push({
        url,
        method: init?.method,
        auth: new Headers(init?.headers).get('Authorization'),
      });
      const status =
        init?.method === 'DELETE'
          ? 'Canceled'
          : url.includes('/poll')
            ? states[Math.min(pollIdx++, states.length - 1)]
            : 'PendingScan';
      return {
        ok: true,
        status: 200,
        json: async () => ({
          jobId: '00000000-0000-0000-0000-000000000002',
          status,
          mode: 'DeferredWorker',
          createdAtUtc: '2026-01-01T00:00:00Z',
          updatedAtUtc: '2026-01-01T00:00:02Z',
          files: [],
        }),
      } as Response;
    }) as typeof fetch;

    try {
      const status = await getUploadStatus('/uploads/status/1', () => 'tok-1');
      expect(status.status).toBe('PendingScan');
      const canceled = await cancelUpload('/uploads/cancel/1', () => 'tok-2');
      expect(canceled.status).toBe('Canceled');

      const observed: string[] = [];
      const terminal = await pollUploadStatus('/uploads/status/poll', {
        intervalMs: 50,
        onStatus: (s) => observed.push(s.status),
      });
      expect(terminal.status).toBe('Completed');
      expect(observed).toEqual(['PendingScan', 'Scanning', 'Completed']);
      expect(calls.slice(0, 2)).toEqual([
        { url: '/uploads/status/1', method: 'GET', auth: 'Bearer tok-1' },
        { url: '/uploads/cancel/1', method: 'DELETE', auth: 'Bearer tok-2' },
      ]);
    } finally {
      globalThis.fetch = originalFetch;
    }
  });

  it('connects progress transport before POST, disconnects in finally, and handles polling-only mode', async () => {
    const originalFetch = globalThis.fetch;
    const sequence: string[] = [];
    const progressSeen: number[] = [];

    globalThis.fetch = (async (input: RequestInfo | URL) => {
      const url = String(input);
      sequence.push(`post:${url}`);
      if (url === '/uploads/async') {
        return {
          ok: true,
          status: 202,
          json: async () => ({
            jobId: '00000000-0000-0000-0000-000000000010',
            status: 'PendingScan',
            mode: 'DeferredWorker',
            statusUrl: '/uploads/status/00000000-0000-0000-0000-000000000010',
            files: [],
            fields: [],
          }),
        } as Response;
      }
      return {
        ok: true,
        status: 200,
        json: async () => ({
          files: [{ file: { length: 3, mimeType: 'text/plain' }, storage: { id: 's1', version: null } }],
          fields: [],
        }),
      } as Response;
    }) as typeof fetch;

    try {
      const controller = new AbortController();
      const syncResult = await upload(
        { endpoint: '/uploads/stream' },
        'multipart',
        [sampleFiles[0]],
        () => undefined,
        controller.signal,
      );
      expect(syncResult.files).toHaveLength(1);

      const transport = {
        async connect(
          _opId: string,
          fileCount: number,
          handlers: { onProgress: (p: { stage: 'Receiving'; fileNumber: number; bytes: number; totalBytes: number; percentage: number }) => void },
        ) {
          sequence.push(`connect:${fileCount}`);
          handlers.onProgress({
            stage: 'Receiving',
            fileNumber: 1,
            bytes: 2,
            totalBytes: 3,
            percentage: 67,
          });
          return async () => {
            sequence.push('disconnect');
          };
        },
      };

      const asyncRes = await uploadAsync(
        { endpoint: '/uploads/async', progress: transport },
        'multipart',
        [sampleFiles[0]],
        (p) => {
          if (p.percentage !== null) progressSeen.push(p.percentage);
        },
        controller.signal,
      );
      expect(isAsyncUploadAccepted(asyncRes)).toBe(true);
      expect(sequence).toEqual(['post:/uploads/stream', 'connect:1', 'post:/uploads/async', 'disconnect']);
      expect(progressSeen).toEqual([67]);
    } finally {
      globalThis.fetch = originalFetch;
    }
  });

  it('rejects out-of-range fileNumber and aborted signals in dispatchProgressEvent', () => {
    const opId = '12345678-1234-1234-1234-1234567890ab';
    const controller = new AbortController();
    const seen: unknown[] = [];
    const handlers = {
      onProgress: (p: unknown) => seen.push(['p', p]),
      onFileProgress: (f: unknown) => seen.push(['f', f]),
      onStorageTargetProgress: (s: unknown) => seen.push(['s', s]),
    };

    dispatchProgressEvent('UploadFileProgress', { operationId: opId, fileNumber: 0 }, opId, 1, handlers, controller.signal);
    dispatchProgressEvent('UploadFileProgress', { operationId: opId, fileNumber: 2 }, opId, 1, handlers, controller.signal);
    dispatchProgressEvent('UploadStorageTargetProgress', { operationId: opId, fileNumber: 2 }, opId, 1, handlers, controller.signal);
    expect(seen).toHaveLength(0);

    controller.abort();
    dispatchProgressEvent('UploadProgress', { operationId: opId, stage: 'Receiving' }, opId, 1, handlers, controller.signal);
    expect(seen).toHaveLength(0);
  });

  it('dispatches UploadMimeDetectorProgress and UploadScannerProgress with fileNumber validation', () => {
    const opId = '12345678-1234-1234-1234-1234567890ab';
    const controller = new AbortController();
    const detectors: unknown[] = [];
    const scanners: unknown[] = [];
    const handlers = {
      onProgress: () => undefined,
      onMimeDetectorProgress: (d: unknown) => detectors.push(d),
      onScannerProgress: (s: unknown) => scanners.push(s),
    };

    dispatchProgressEvent(
      'UploadMimeDetectorProgress',
      {
        operationId: opId,
        fileNumber: 1,
        detectorName: 'libmagic',
        status: 'Completed',
        mimeType: 'application/pdf',
        extension: '.pdf',
        extensionMatchesMimeType: true,
        error: null,
      },
      opId,
      1,
      handlers,
      controller.signal,
    );
    dispatchProgressEvent(
      'UploadMimeDetectorProgress',
      { operationId: opId, fileNumber: 2, detectorName: 'libmagic', status: 'Completed' },
      opId,
      1,
      handlers,
      controller.signal,
    );
    dispatchProgressEvent(
      'UploadScannerProgress',
      {
        operationId: opId,
        fileNumber: 1,
        scannerName: 'ClamAV',
        status: 'Completed',
        verdict: 'Clean',
        detail: null,
        error: null,
        durationMilliseconds: 15,
        rulesOrDatabaseVersion: 'ClamAV 1.4.2',
      },
      opId,
      1,
      handlers,
      controller.signal,
    );
    dispatchProgressEvent(
      'UploadScannerProgress',
      { operationId: opId, fileNumber: 0, scannerName: 'ClamAV', status: 'Completed' },
      opId,
      1,
      handlers,
      controller.signal,
    );

    expect(detectors).toHaveLength(1);
    expect(scanners).toHaveLength(1);
  });

  it('uses explicit operationId in X-Upload-Id and forwards detector and scanner callbacks', async () => {
    const originalFetch = globalThis.fetch;
    const explicitId = 'aaaaaaaa-bbbb-4ccc-8ddd-eeeeeeeeeeee';
    let sentUploadId: string | null = null;
    const seenDetectors: string[] = [];
    const seenScanners: string[] = [];

    globalThis.fetch = (async (_input: RequestInfo | URL, init?: RequestInit) => {
      sentUploadId = new Headers(init?.headers).get('X-Upload-Id');
      return {
        ok: true,
        status: 200,
        json: async () => ({
          files: [
            {
              file: { length: 3, mimeType: 'text/plain' },
              storage: { id: 's1', version: null },
            },
          ],
          fields: [],
        }),
      } as Response;
    }) as typeof fetch;

    try {
      const controller = new AbortController();
      const transport = {
        async connect(
          opId: string,
          _fileCount: number,
          handlers: {
            onMimeDetectorProgress?: (d: {
              operationId: string;
              fileNumber: number;
              detectorName: string;
              status: string;
              mimeType: string | null;
              extension: string | null;
              extensionMatchesMimeType: boolean | null;
              error: string | null;
            }) => void;
            onScannerProgress?: (s: {
              operationId: string;
              fileNumber: number;
              scannerName: string;
              status: string;
              verdict: string | null;
              detail: string | null;
              error: string | null;
              durationMilliseconds: number | null;
              rulesOrDatabaseVersion: string | null;
            }) => void;
          },
        ) {
          handlers.onMimeDetectorProgress?.({
            operationId: opId,
            fileNumber: 1,
            detectorName: 'file-signatures',
            status: 'Completed',
            mimeType: 'text/plain',
            extension: '.txt',
            extensionMatchesMimeType: true,
            error: null,
          });
          handlers.onScannerProgress?.({
            operationId: opId,
            fileNumber: 1,
            scannerName: 'YARA-X',
            status: 'Completed',
            verdict: 'Clean',
            detail: null,
            error: null,
            durationMilliseconds: 8,
            rulesOrDatabaseVersion: null,
          });
          return async () => undefined;
        },
      };

      await upload(
        { endpoint: '/uploads/stream', progress: transport, operationId: explicitId },
        'multipart',
        [sampleFiles[0]],
        () => undefined,
        controller.signal,
        undefined,
        undefined,
        (d) => seenDetectors.push(d.detectorName),
        (s) => seenScanners.push(s.scannerName),
      );

      expect(sentUploadId).toBe(explicitId);
      expect(seenDetectors).toEqual(['file-signatures']);
      expect(seenScanners).toEqual(['YARA-X']);
    } finally {
      globalThis.fetch = originalFetch;
    }
  });

  it('exposes SSE and SignalR transport factories', () => {
    expect(typeof createSseProgressTransport('/events/uploads').connect).toBe('function');
    expect(typeof createSignalRProgressTransport('/hubs/uploads').connect).toBe('function');
  });
});

describe('live-snapshot-adapter & inspiration core', () => {
  it('maps live upload, storage target, and sync completion events to UploadFile views and activity events', () => {
    const clock = () => '12:00:00';
    let state = createLiveBatchState([new File(['hello world'], 'report.pdf')], clock);
    expect(state.files).toHaveLength(1);

    state = applyFileProgress(
      state,
      {
        operationId: 'op-1',
        fileNumber: 1,
        stage: 'Receiving',
        status: 'InProgress',
        bytes: 5,
        totalBytes: 11,
        percentage: 45,
      },
      clock,
    );
    expect(state.files[0].stages.upload.status).toBe('running');

    state = applyStorageTargetProgress(
      state,
      {
        operationId: 'op-1',
        fileNumber: 1,
        targetName: 'disk-primary',
        status: 'Completed',
        bytes: 11,
        totalBytes: 11,
        percentage: 100,
        aggregatedAverageBytes: 11,
        aggregatedAveragePercentage: 100,
        error: null,
      },
      clock,
    );
    const saveStage = state.files[0].stages.save;
    expect('checks' in saveStage && saveStage.checks?.[0].label).toBe('Target: disk-primary');

    state = applySyncResult(
      state,
      {
        files: [{ file: { length: 11, mimeType: 'application/pdf' }, storage: { id: 'obj-1', version: null } }],
        fields: [],
      },
      clock,
    );
    const views = toFileViews(state.files);
    expect(views[0].outcome.label).toBe('Ready');
    expect(state.events.length).toBeGreaterThanOrEqual(3);
  });

  it('maps async rejected job status and failure states cleanly', () => {
    const clock = () => '12:01:00';
    let state = createLiveBatchState([new File(['bad'], 'evil.pdf')], clock);
    state = applyBatchProgress(
      state,
      { stage: 'PendingScan', fileNumber: null, bytes: null, totalBytes: null, percentage: null },
      clock,
    );
    state = applyJobStatus(
      state,
      {
        jobId: 'aaaaaaaa-1111-2222-3333-444444444444',
        status: 'Rejected',
        mode: 'DeferredWorker',
        createdAtUtc: '2026-01-01T00:00:00Z',
        updatedAtUtc: '2026-01-01T00:00:05Z',
        files: [
          {
            key: 'f1',
            fileName: 'evil.pdf',
            mimeType: 'application/pdf',
            length: 3,
            quarantineId: 'q1',
            verdict: 'Infected',
            scannerDetail: 'Eicar-Signature',
          },
        ],
        errorMessage: 'Threat detected',
      },
      clock,
    );
    const views = toFileViews(state.files);
    expect(views[0].outcome.tone).toBe('danger');

    let canceled = createLiveBatchState([new File(['ok'], 'doc.txt')], clock);
    canceled = applyUploadFailure(canceled, 'Canceled by user', true, clock);
    expect(toFileViews(canceled.files)[0].outcome.tone).toBe('warning');
  });

  it('tracks individual MIME detector and malware scanner progress and preserves real checks across transitions', () => {
    const clock = () => '12:02:00';
    let state = createLiveBatchState([new File(['pdf-bytes'], 'invoice.pdf')], clock);

    state = applyMimeDetectorProgress(
      state,
      {
        operationId: 'op-2',
        fileNumber: 1,
        detectorName: 'libmagic',
        status: 'InProgress',
        mimeType: null,
        extension: null,
        extensionMatchesMimeType: null,
        error: null,
      },
      clock,
    );
    state = applyMimeDetectorProgress(
      state,
      {
        operationId: 'op-2',
        fileNumber: 1,
        detectorName: 'libmagic',
        status: 'Completed',
        mimeType: 'application/pdf',
        extension: '.pdf',
        extensionMatchesMimeType: true,
        error: null,
      },
      clock,
    );
    state = applyMimeDetectorProgress(
      state,
      {
        operationId: 'op-2',
        fileNumber: 1,
        detectorName: 'file-signatures',
        status: 'Completed',
        mimeType: 'application/pdf',
        extension: '.pdf',
        extensionMatchesMimeType: true,
        error: null,
      },
      clock,
    );
    state = applyMimeDetectorProgress(
      state,
      {
        operationId: 'op-2',
        fileNumber: 1,
        detectorName: 'managedcode-mimetypes',
        status: 'Skipped',
        mimeType: null,
        extension: null,
        extensionMatchesMimeType: null,
        error: null,
      },
      clock,
    );

    state = applyFileProgress(
      state,
      {
        operationId: 'op-2',
        fileNumber: 1,
        stage: 'CheckingMime',
        status: 'Completed',
        bytes: null,
        totalBytes: null,
        percentage: null,
      },
      clock,
    );

    const typeStage = state.files[0].stages.type;
    expect(typeStage.status).toBe('complete');
    expect('checks' in typeStage && typeStage.checks?.map((c) => [c.label, c.status])).toEqual([
      ['libmagic', 'passed'],
      ['FileSignatures', 'passed'],
      ['ManagedCode.MimeTypes', 'skipped'],
    ]);

    state = applyScannerProgress(
      state,
      {
        operationId: 'op-2',
        fileNumber: 1,
        scannerName: 'ClamAV',
        status: 'Completed',
        verdict: 'Clean',
        detail: null,
        error: null,
        durationMilliseconds: 18.4,
        rulesOrDatabaseVersion: 'ClamAV 1.4.2',
      },
      clock,
    );
    state = applyScannerProgress(
      state,
      {
        operationId: 'op-2',
        fileNumber: 1,
        scannerName: 'YARA-X',
        status: 'Completed',
        verdict: 'Infected',
        detail: 'TestRule',
        error: null,
        durationMilliseconds: 6.2,
        rulesOrDatabaseVersion: 'rules-v1',
      },
      clock,
    );

    state = applyJobStatus(
      state,
      {
        jobId: 'bbbbbbbb-1111-2222-3333-444444444444',
        status: 'Rejected',
        mode: 'DeferredWorker',
        createdAtUtc: '2026-01-01T00:00:00Z',
        updatedAtUtc: '2026-01-01T00:00:05Z',
        files: [
          {
            key: 'f1',
            fileName: 'invoice.pdf',
            mimeType: 'application/pdf',
            length: 9,
            quarantineId: 'q1',
            verdict: 'Infected',
            scannerDetail: 'YARA-X:TestRule',
            engineVerdicts: { ClamAV: 'Clean', 'YARA-X': 'Infected' },
          },
        ],
        errorMessage: 'Threat detected',
      },
      clock,
    );

    const scanStage = state.files[0].stages.scan;
    expect(scanStage.status).toBe('rejected');
    expect('checks' in scanStage && scanStage.checks?.map((c) => [c.label, c.status, c.detail])).toEqual([
      ['ClamAV', 'passed', '18 ms · ClamAV 1.4.2'],
      ['YARA-X', 'rejected', 'TestRule · 6 ms · rules-v1'],
    ]);
  });

  it('populates per-detector and per-scanner checks from sync result metadata in polling-only mode', () => {
    const clock = () => '12:03:00';
    let state = createLiveBatchState([new File(['abc'], 'photo.png')], clock);

    state = applySyncResult(
      state,
      {
        files: [
          {
            file: {
              length: 3,
              mimeType: 'image/png',
              mimeDetectors: [
                { detectorName: 'libmagic', status: 'Completed', mimeType: 'image/png', extensionMatchesMimeType: true },
                { detectorName: 'file-signatures', status: 'Completed', mimeType: 'image/png', extensionMatchesMimeType: true },
              ],
            },
            storage: { id: 'obj-99', version: null },
            scanResult: {
              verdict: 0,
              scannerName: 'composite',
              engines: [
                { engineName: 'ClamAV', verdict: 0, rulesOrDatabaseVersion: 'db-1' },
                { engineName: 'YARA-X', verdict: 'Clean', rulesOrDatabaseVersion: 'rules-2' },
              ],
            },
          },
        ],
        fields: [],
      },
      clock,
    );

    const typeStage = state.files[0].stages.type;
    const scanStage = state.files[0].stages.scan;
    expect('checks' in typeStage && typeStage.checks?.map((c) => c.label)).toEqual([
      'libmagic',
      'FileSignatures',
    ]);
    expect('checks' in scanStage && scanStage.checks?.map((c) => [c.label, c.status, c.detail])).toEqual([
      ['ClamAV', 'passed', 'db-1'],
      ['YARA-X', 'passed', 'rules-2'],
    ]);
  });

  it('generates simulated demo files and chronological demo activity events', () => {
    const files = demoFiles(10_000);
    const events = demoActivityEvents(10_000);
    expect(files).toHaveLength(7);
    expect(events.length).toBeGreaterThan(7);
    expect(events[0].time).toBe('+00:07');
  });
});
