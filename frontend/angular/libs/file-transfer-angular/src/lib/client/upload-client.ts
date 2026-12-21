export type UploadMode = 'buffered' | 'multipart';
export type TransportChoice = 'sse' | 'signalr' | 'none';
export type UploadRouteKey = 'buffered' | 'streaming' | 'async' | 'hybrid';
export type AuthMode = 'auto' | 'demo' | 'bff' | 'msal';

export type UploadStage =
  | 'Receiving'
  | 'CheckingMime'
  | 'PendingScan'
  | 'Scanning'
  | 'Promoting'
  | 'Storing'
  | 'Completed'
  | 'Rejected'
  | 'Failed'
  | 'Canceled';

export type UploadJobStatus =
  | 'PendingScan'
  | 'Scanning'
  | 'Promoting'
  | 'Completed'
  | 'Rejected'
  | 'Failed'
  | 'Canceled'
  | 'Expired';

export interface RuntimeEnvConfig {
  apiBaseUrl: string;
  defaultTransport: TransportChoice;
  authMode: AuthMode;
  entraTenantId: string;
  entraClientId: string;
  entraApiScope: string;
}

export interface UploadProgress {
  stage: UploadStage;
  fileNumber: number | null;
  bytes: number | null;
  totalBytes: number | null;
  percentage: number | null;
}

export interface UploadProgressEvent extends UploadProgress {
  operationId: string;
}

export interface UploadFileProgress extends UploadProgress {
  operationId: string;
  fileNumber: number;
  stage: 'Receiving' | 'CheckingMime' | 'PendingScan' | 'Scanning' | 'Promoting' | 'Storing';
  status: 'InProgress' | 'Completed';
}

export interface UploadMimeDetectorProgress {
  operationId: string;
  fileNumber: number;
  detectorName: string;
  status: 'InProgress' | 'Completed' | 'Skipped' | 'Failed' | string;
  mimeType: string | null;
  extension: string | null;
  extensionMatchesMimeType: boolean | null;
  error: string | null;
}

export interface UploadScannerProgress {
  operationId: string;
  fileNumber: number;
  scannerName: string;
  status: 'InProgress' | 'Completed' | 'Skipped' | 'Failed' | string;
  verdict: 'Clean' | 'Infected' | 'Error' | string | null;
  detail: string | null;
  error: string | null;
  durationMilliseconds: number | null;
  rulesOrDatabaseVersion: string | null;
}

export interface UploadMimeDetectorOutcome {
  detectorName: string;
  status: 'InProgress' | 'Completed' | 'Skipped' | 'Failed' | string;
  mimeType?: string | null;
  extension?: string | null;
  extensionMatchesMimeType?: boolean | null;
  error?: string | null;
}

export interface UploadScanEngineOutcome {
  engineName: string;
  verdict: 'Clean' | 'Infected' | 'Error' | number | string;
  scannedBytes?: number;
  engineVersion?: string | null;
  rulesOrDatabaseVersion?: string | null;
  errorMessage?: string | null;
}

export interface UploadScanResultInfo {
  verdict: 'Clean' | 'Infected' | 'Error' | number | string;
  scannerName: string;
  engines?: UploadScanEngineOutcome[] | null;
  rulesOrDatabaseVersion?: string | null;
  errorMessage?: string | null;
}

export interface UploadStorageTargetProgress {
  operationId: string;
  fileNumber: number;
  targetName: string;
  status: 'InProgress' | 'Completed' | 'Failed' | string;
  bytes: number | null;
  totalBytes: number | null;
  percentage: number | null;
  aggregatedAverageBytes: number | null;
  aggregatedAveragePercentage: number | null;
  error: string | null;
}

export interface UploadProgressHandlers {
  onProgress: (progress: UploadProgress) => void;
  onFileProgress?: (progress: UploadFileProgress) => void;
  onMimeDetectorProgress?: (progress: UploadMimeDetectorProgress) => void;
  onScannerProgress?: (progress: UploadScannerProgress) => void;
  onStorageTargetProgress?: (progress: UploadStorageTargetProgress) => void;
}

export interface UploadProgressTransport {
  connect(
    operationId: string,
    fileCount: number,
    handlers: UploadProgressHandlers,
    signal: AbortSignal,
  ): Promise<() => Promise<void>>;
}

export interface UploadOptions {
  endpoint: string;
  /** Optional real-time notification transport (e.g. createSseProgressTransport or createSignalRProgressTransport). */
  progress?: UploadProgressTransport;
  /** Same identity for progress transport and HTTP POST/status/cancel. Omit for cookie authentication. */
  accessToken?: () => string | Promise<string>;
  /** Optional pre-generated correlation ID sent in X-Upload-Id (for sharing one progress stream across async polling). */
  operationId?: string;
  accept?: string;
  multiple?: boolean;
}

export interface AsyncUploadOptions extends UploadOptions {
  mode?: UploadMode;
  cancelUrlTemplate?: string;
  pollIntervalMs?: number;
}

export interface UploadResult {
  files: {
    file: {
      length: number;
      mimeType: string;
      sha256?: string | null;
      mimeDetectors?: UploadMimeDetectorOutcome[] | null;
    };
    storage: { id: string; version: string | null };
    scanResult?: UploadScanResultInfo | null;
  }[];
  fields: { name: string; value: string }[];
}

export interface UploadJobFileStatus {
  key: string;
  fileName: string;
  mimeType: string;
  length: number;
  sha256?: string | null;
  quarantineId: string;
  destinationId?: string | null;
  destinationVersion?: string | null;
  verdict?: string | null;
  scannerDetail?: string | null;
  mimeDetectors?: UploadMimeDetectorOutcome[] | null;
  engineVerdicts?: Record<string, string> | null;
}

export interface AsyncUploadAccepted {
  jobId: string;
  status: UploadJobStatus;
  mode: string;
  statusUrl: string;
  files: UploadJobFileStatus[];
  fields: { name: string; value: string }[];
}

export interface UploadJobStatusResult {
  jobId: string;
  status: UploadJobStatus;
  mode: string;
  createdAtUtc: string;
  updatedAtUtc: string;
  expiresAtUtc?: string | null;
  files: UploadJobFileStatus[];
  errorCode?: string | null;
  errorMessage?: string | null;
}

export interface PollUploadStatusOptions {
  accessToken?: () => string | Promise<string>;
  intervalMs?: number;
  onStatus?: (status: UploadJobStatusResult) => void;
  signal?: AbortSignal;
}

export interface FileProgressRowView {
  label: string;
  showProgress: boolean;
  percentage: number | null;
}

export function getRuntimeEnvConfig(): RuntimeEnvConfig {
  const globalWindow =
    typeof window !== 'undefined'
      ? (window as Window & { _env_?: Partial<RuntimeEnvConfig> })
      : undefined;
  const raw = globalWindow?._env_;
  const transport = raw?.defaultTransport;
  const authMode = raw?.authMode;
  return {
    apiBaseUrl: typeof raw?.apiBaseUrl === 'string' ? raw.apiBaseUrl.trim() : '',
    defaultTransport:
      transport === 'sse' || transport === 'signalr' || transport === 'none' ? transport : 'sse',
    authMode:
      authMode === 'demo' || authMode === 'bff' || authMode === 'msal' || authMode === 'auto'
        ? authMode
        : 'auto',
    entraTenantId: typeof raw?.entraTenantId === 'string' ? raw.entraTenantId.trim() : '',
    entraClientId: typeof raw?.entraClientId === 'string' ? raw.entraClientId.trim() : '',
    entraApiScope: typeof raw?.entraApiScope === 'string' ? raw.entraApiScope.trim() : '',
  };
}

export function resolveApiUrl(baseUrl: string | undefined, path: string): string {
  const trimmedBase = (baseUrl ?? '').trim().replace(/\/+$/, '');
  if (!trimmedBase) {
    return path;
  }
  const normalizedPath = path.startsWith('/') ? path : `/${path}`;
  return `${trimmedBase}${normalizedPath}`;
}

export function isAsyncUploadAccepted(
  result: AsyncUploadAccepted | UploadResult,
): result is AsyncUploadAccepted {
  return 'jobId' in result && 'statusUrl' in result;
}

export function isTerminalJobStatus(status: UploadJobStatus): boolean {
  return (
    status === 'Completed' ||
    status === 'Rejected' ||
    status === 'Failed' ||
    status === 'Canceled' ||
    status === 'Expired'
  );
}

export function uploadStageFromJobStatus(status: UploadJobStatus): UploadStage {
  switch (status) {
    case 'PendingScan':
      return 'PendingScan';
    case 'Scanning':
      return 'Scanning';
    case 'Promoting':
      return 'Promoting';
    case 'Completed':
      return 'Completed';
    case 'Rejected':
      return 'Rejected';
    case 'Canceled':
      return 'Canceled';
    case 'Failed':
    case 'Expired':
      return 'Failed';
  }
}

export function formatCancelUrl(
  jobId: string,
  cancelUrlTemplate = '/uploads/{jobId}/cancel',
): string {
  return cancelUrlTemplate.replace('{jobId}', encodeURIComponent(jobId));
}

export async function pollUploadStatus(
  statusUrl: string,
  options: PollUploadStatusOptions = {},
): Promise<UploadJobStatusResult> {
  const intervalMs = Math.max(50, options.intervalMs ?? 500);
  let terminal: UploadJobStatusResult | undefined;

  while (!terminal) {
    options.signal?.throwIfAborted();
    const status = await getUploadStatus(statusUrl, options.accessToken, options.signal);
    options.onStatus?.(status);
    if (isTerminalJobStatus(status.status)) {
      terminal = status;
    } else {
      await delayWithAbort(intervalMs, options.signal);
    }
  }

  return terminal;
}

function delayWithAbort(ms: number, signal?: AbortSignal): Promise<void> {
  if (!signal) {
    return new Promise((resolve) => setTimeout(resolve, ms));
  }
  signal.throwIfAborted();
  return new Promise((resolve, reject) => {
    const onAbort = () => {
      clearTimeout(timer);
      reject(signal.reason ?? new DOMException('Aborted', 'AbortError'));
    };
    const timer = setTimeout(() => {
      signal.removeEventListener('abort', onAbort);
      resolve();
    }, ms);
    signal.addEventListener('abort', onAbort, { once: true });
  });
}

export const initialProgress: UploadProgress = {
  stage: 'Receiving',
  fileNumber: null,
  bytes: null,
  totalBytes: null,
  percentage: null,
};

export function progressLabel(progress: UploadProgress): string {
  switch (progress.stage) {
    case 'Receiving':
      return 'Receiving upload';
    case 'CheckingMime':
      return `Checking MIME type (file ${progress.fileNumber})`;
    case 'PendingScan':
      return 'Queued for security scan';
    case 'Scanning':
      return `Scanning for threats (file ${progress.fileNumber})`;
    case 'Promoting':
      return progress.fileNumber !== null
        ? `Promoting to final storage (file ${progress.fileNumber})`
        : 'Promoting to final storage';
    case 'Storing':
      return 'Saving to final storage';
    case 'Completed':
      return 'Upload complete';
    case 'Rejected':
      return 'Upload rejected';
    case 'Failed':
      return 'Upload failed';
    case 'Canceled':
      return 'Upload canceled';
  }
}

export function fileProgressView(
  progress: UploadFileProgress | undefined,
  batchStage: UploadStage | undefined,
): FileProgressRowView {
  const withoutBar = (label: string): FileProgressRowView => ({
    label,
    showProgress: false,
    percentage: null,
  });
  if (batchStage === 'Completed') return withoutBar('Uploaded');
  if (batchStage === 'Rejected' || batchStage === 'Failed' || batchStage === 'Canceled') {
    return withoutBar('Upload not confirmed');
  }
  if (!progress) return withoutBar(batchStage ? 'Waiting to be received' : 'Ready to upload');
  const completed = progress.status === 'Completed';
  switch (progress.stage) {
    case 'Receiving':
      return completed
        ? withoutBar('Received · Waiting for checks')
        : { label: 'Receiving', showProgress: true, percentage: progress.percentage };
    case 'CheckingMime':
      return withoutBar(completed ? 'File type verified' : 'Checking file type…');
    case 'PendingScan':
      return withoutBar(completed ? 'Queued for scan' : 'Waiting for scan…');
    case 'Scanning':
      return withoutBar(completed ? 'Checks passed · Waiting to save' : 'Scanning for viruses…');
    case 'Promoting':
      return completed
        ? withoutBar('Promoted · Awaiting batch result')
        : { label: 'Promoting', showProgress: true, percentage: progress.percentage };
    case 'Storing':
      return completed
        ? withoutBar('Saved · Awaiting batch result')
        : { label: 'Saving', showProgress: true, percentage: progress.percentage };
  }
}

export function createUploadForm(files: readonly File[], mode: UploadMode): FormData {
  if (!files.length || files.some((file) => !file.size)) {
    throw new Error('Choose at least one non-empty file.');
  }

  const form = new FormData();
  if (mode === 'multipart') {
    form.append('__uploadFileSizes', JSON.stringify(files.map((file) => file.size)));
  }
  files.forEach((file) => form.append('files', file));
  return form;
}

export function dispatchProgressEvent(
  eventType: string,
  payload: unknown,
  operationId: string,
  fileCount: number,
  handlers: UploadProgressHandlers,
  signal: AbortSignal,
): void {
  if (signal.aborted || !payload || typeof payload !== 'object') {
    return;
  }

  const normalizedId = operationId.toLowerCase();
  const candidate = payload as Record<string, unknown>;
  if (
    typeof candidate['operationId'] !== 'string' ||
    candidate['operationId'].toLowerCase() !== normalizedId
  ) {
    return;
  }

  switch (eventType) {
    case 'UploadProgress': {
      const evt = payload as UploadProgressEvent;
      handlers.onProgress({
        stage: evt.stage,
        fileNumber: evt.fileNumber ?? null,
        bytes: evt.bytes ?? null,
        totalBytes: evt.totalBytes ?? null,
        percentage: evt.percentage ?? null,
      });
      break;
    }
    case 'UploadFileProgress': {
      const evt = payload as UploadFileProgress;
      if (
        handlers.onFileProgress &&
        Number.isInteger(evt.fileNumber) &&
        evt.fileNumber > 0 &&
        evt.fileNumber <= fileCount
      ) {
        handlers.onFileProgress(evt);
      }
      break;
    }
    case 'UploadMimeDetectorProgress': {
      const evt = payload as UploadMimeDetectorProgress;
      if (
        handlers.onMimeDetectorProgress &&
        Number.isInteger(evt.fileNumber) &&
        evt.fileNumber > 0 &&
        evt.fileNumber <= fileCount
      ) {
        handlers.onMimeDetectorProgress(evt);
      }
      break;
    }
    case 'UploadScannerProgress': {
      const evt = payload as UploadScannerProgress;
      if (
        handlers.onScannerProgress &&
        Number.isInteger(evt.fileNumber) &&
        evt.fileNumber > 0 &&
        evt.fileNumber <= fileCount
      ) {
        handlers.onScannerProgress(evt);
      }
      break;
    }
    case 'UploadStorageTargetProgress': {
      const evt = payload as UploadStorageTargetProgress;
      if (
        handlers.onStorageTargetProgress &&
        Number.isInteger(evt.fileNumber) &&
        evt.fileNumber > 0 &&
        evt.fileNumber <= fileCount
      ) {
        handlers.onStorageTargetProgress(evt);
      }
      break;
    }
    default:
      break;
  }
}

/**
 * Creates a zero-dependency Server-Sent Events (SSE) progress transport.
 * Uses native EventSource with cookie credentials when no accessToken is supplied,
 * and falls back to fetch() streaming with an Authorization Bearer header when accessToken is provided
 * (avoiding JWT tokens in URL query strings).
 */
export function createSseProgressTransport(
  sseUrl: string,
  accessToken?: () => string | Promise<string>,
): UploadProgressTransport {
  return {
    async connect(
      operationId: string,
      fileCount: number,
      handlers: UploadProgressHandlers,
      signal: AbortSignal,
    ): Promise<() => Promise<void>> {
      signal.throwIfAborted();
      const separator = sseUrl.includes('?') ? '&' : '?';
      const url = `${sseUrl}${separator}operationId=${encodeURIComponent(operationId)}`;

      if (!accessToken && typeof EventSource !== 'undefined') {
        return await connectEventSource(url, operationId, fileCount, handlers, signal);
      }

      return await connectFetchSse(url, operationId, fileCount, handlers, signal, accessToken);
    },
  };
}

function connectEventSource(
  url: string,
  operationId: string,
  fileCount: number,
  handlers: UploadProgressHandlers,
  signal: AbortSignal,
): Promise<() => Promise<void>> {
  return new Promise((resolve, reject) => {
    const source = new EventSource(url, { withCredentials: true });
    let settled = false;

    const handleEvent = (eventType: string) => (event: MessageEvent) => {
      if (typeof event.data !== 'string') return;
      try {
        const parsed: unknown = JSON.parse(event.data);
        dispatchProgressEvent(eventType, parsed, operationId, fileCount, handlers, signal);
      } catch {
        // Ignore malformed frames on best-effort live progress stream.
      }
    };

    const onUploadProgress = handleEvent('UploadProgress');
    const onFileProgress = handleEvent('UploadFileProgress');
    const onMimeDetectorProgress = handleEvent('UploadMimeDetectorProgress');
    const onScannerProgress = handleEvent('UploadScannerProgress');
    const onStorageProgress = handleEvent('UploadStorageTargetProgress');

    source.addEventListener('UploadProgress', onUploadProgress);
    source.addEventListener('UploadFileProgress', onFileProgress);
    source.addEventListener('UploadMimeDetectorProgress', onMimeDetectorProgress);
    source.addEventListener('UploadScannerProgress', onScannerProgress);
    source.addEventListener('UploadStorageTargetProgress', onStorageProgress);

    const cleanup = () => {
      signal.removeEventListener('abort', onAbort);
      source.removeEventListener('UploadProgress', onUploadProgress);
      source.removeEventListener('UploadFileProgress', onFileProgress);
      source.removeEventListener('UploadMimeDetectorProgress', onMimeDetectorProgress);
      source.removeEventListener('UploadScannerProgress', onScannerProgress);
      source.removeEventListener('UploadStorageTargetProgress', onStorageProgress);
      source.close();
    };

    const onAbort = () => {
      cleanup();
      if (!settled) {
        settled = true;
        reject(signal.reason ?? new DOMException('Aborted', 'AbortError'));
      }
    };

    signal.addEventListener('abort', onAbort, { once: true });

    source.onopen = () => {
      if (settled) return;
      settled = true;
      resolve(async () => {
        cleanup();
      });
    };

    source.onerror = () => {
      if (settled) return;
      settled = true;
      cleanup();
      reject(new Error('Failed to open SSE upload progress stream.'));
    };
  });
}

async function connectFetchSse(
  url: string,
  operationId: string,
  fileCount: number,
  handlers: UploadProgressHandlers,
  signal: AbortSignal,
  accessToken?: () => string | Promise<string>,
): Promise<() => Promise<void>> {
  const streamController = new AbortController();
  const onAbort = () => streamController.abort(signal.reason);
  signal.addEventListener('abort', onAbort, { once: true });

  const headers = new Headers({ Accept: 'text/event-stream' });
  if (accessToken) {
    headers.set('Authorization', `Bearer ${await accessToken()}`);
  }

  let response: Response;
  try {
    response = await fetch(url, {
      method: 'GET',
      headers,
      credentials: accessToken ? 'omit' : 'include',
      signal: streamController.signal,
    });
  } catch (error) {
    signal.removeEventListener('abort', onAbort);
    throw error;
  }

  if (!response.ok) {
    signal.removeEventListener('abort', onAbort);
    streamController.abort();
    const problem: { error?: string } | null = await response.json().catch(() => null);
    throw new Error(`SSE HTTP ${response.status}${problem?.error ? `: ${problem.error}` : ''}`);
  }

  const body = response.body;
  if (!body) {
    signal.removeEventListener('abort', onAbort);
    return async () => {
      streamController.abort();
    };
  }

  const reader = body.getReader();
  const readerDone = readSseStream(reader, (eventType, data) => {
    if (eventType === 'Heartbeat' || !data) return;
    try {
      const parsed: unknown = JSON.parse(data);
      dispatchProgressEvent(eventType, parsed, operationId, fileCount, handlers, signal);
    } catch {
      // Ignore malformed frames on best-effort live progress stream.
    }
  });

  return async () => {
    signal.removeEventListener('abort', onAbort);
    streamController.abort();
    await reader.cancel().catch(() => undefined);
    await readerDone.catch(() => undefined);
  };
}

async function readSseStream(
  reader: ReadableStreamDefaultReader<Uint8Array>,
  onFrame: (eventType: string, data: string) => void,
): Promise<void> {
  const decoder = new TextDecoder();
  let buffer = '';
  let eventType = 'message';
  let dataLines: string[] = [];

  const flushFrame = () => {
    if (dataLines.length > 0) {
      onFrame(eventType, dataLines.join('\n'));
    }
    eventType = 'message';
    dataLines = [];
  };

  const processLine = (rawLine: string) => {
    const line = rawLine.endsWith('\r') ? rawLine.slice(0, -1) : rawLine;
    if (line.length === 0) {
      flushFrame();
      return;
    }
    if (line.startsWith(':')) {
      return;
    }
    const colonIndex = line.indexOf(':');
    const field = colonIndex === -1 ? line : line.slice(0, colonIndex);
    let value = colonIndex === -1 ? '' : line.slice(colonIndex + 1);
    if (value.startsWith(' ')) {
      value = value.slice(1);
    }
    if (field === 'event') {
      eventType = value || 'message';
    } else if (field === 'data') {
      dataLines.push(value);
    }
  };

  try {
    let done = false;
    while (!done) {
      const chunk = await reader.read();
      done = chunk.done;
      if (done) {
        buffer += decoder.decode();
        if (buffer.length > 0) {
          for (const line of buffer.split('\n')) {
            processLine(line);
          }
        }
        flushFrame();
        break;
      }

      buffer += decoder.decode(chunk.value, { stream: true });
      let newlineIndex = buffer.indexOf('\n');
      while (newlineIndex !== -1) {
        processLine(buffer.slice(0, newlineIndex));
        buffer = buffer.slice(newlineIndex + 1);
        newlineIndex = buffer.indexOf('\n');
      }
    }
  } catch {
    // Expected on stream abort / cancellation.
  } finally {
    reader.releaseLock();
  }
}

export async function getUploadStatus(
  statusUrl: string,
  accessToken?: () => string | Promise<string>,
  signal?: AbortSignal,
): Promise<UploadJobStatusResult> {
  const headers = new Headers();
  if (accessToken) {
    headers.set('Authorization', `Bearer ${await accessToken()}`);
  }

  const response = await fetch(statusUrl, {
    method: 'GET',
    headers,
    credentials: accessToken ? 'omit' : 'include',
    signal,
  });
  if (!response.ok) {
    const problem: { error?: string } | null = await response.json().catch(() => null);
    throw new Error(`HTTP ${response.status}${problem?.error ? `: ${problem.error}` : ''}`);
  }
  return (await response.json()) as UploadJobStatusResult;
}

export async function cancelUpload(
  cancelUrl: string,
  accessToken?: () => string | Promise<string>,
  signal?: AbortSignal,
): Promise<UploadJobStatusResult> {
  const headers = new Headers();
  if (accessToken) {
    headers.set('Authorization', `Bearer ${await accessToken()}`);
  }

  const response = await fetch(cancelUrl, {
    method: 'DELETE',
    headers,
    credentials: accessToken ? 'omit' : 'include',
    signal,
  });
  if (!response.ok) {
    const problem: { error?: string } | null = await response.json().catch(() => null);
    throw new Error(`HTTP ${response.status}${problem?.error ? `: ${problem.error}` : ''}`);
  }
  return (await response.json()) as UploadJobStatusResult;
}

export async function upload(
  options: UploadOptions,
  mode: UploadMode,
  files: readonly File[],
  onProgress: (progress: UploadProgress) => void,
  signal: AbortSignal,
  onFileProgress?: (progress: UploadFileProgress) => void,
  onStorageTargetProgress?: (progress: UploadStorageTargetProgress) => void,
  onMimeDetectorProgress?: (progress: UploadMimeDetectorProgress) => void,
  onScannerProgress?: (progress: UploadScannerProgress) => void,
): Promise<UploadResult> {
  const result = await uploadCore(
    options,
    mode,
    files,
    onProgress,
    signal,
    onFileProgress,
    onStorageTargetProgress,
    onMimeDetectorProgress,
    onScannerProgress,
  );
  if (isAsyncUploadAccepted(result)) {
    throw new Error(
      `Expected synchronous 200 OK upload result, received 202 Accepted for job ${result.jobId}.`,
    );
  }
  return result;
}

export async function uploadAsync(
  options: UploadOptions,
  mode: UploadMode,
  files: readonly File[],
  onProgress: (progress: UploadProgress) => void,
  signal: AbortSignal,
  onFileProgress?: (progress: UploadFileProgress) => void,
  onStorageTargetProgress?: (progress: UploadStorageTargetProgress) => void,
  onMimeDetectorProgress?: (progress: UploadMimeDetectorProgress) => void,
  onScannerProgress?: (progress: UploadScannerProgress) => void,
): Promise<AsyncUploadAccepted | UploadResult> {
  return await uploadCore(
    options,
    mode,
    files,
    onProgress,
    signal,
    onFileProgress,
    onStorageTargetProgress,
    onMimeDetectorProgress,
    onScannerProgress,
  );
}

export function generateOperationId(): string {
  if (typeof globalThis.crypto?.randomUUID === 'function') {
    return globalThis.crypto.randomUUID();
  }
  return 'xxxxxxxx-xxxx-4xxx-yxxx-xxxxxxxxxxxx'.replace(/[xy]/g, (char) => {
    const value = Math.floor(Math.random() * 16);
    const nibble = char === 'x' ? value : (value & 0x3) | 0x8;
    return nibble.toString(16);
  });
}

async function uploadCore(
  options: UploadOptions,
  mode: UploadMode,
  files: readonly File[],
  onProgress: (progress: UploadProgress) => void,
  signal: AbortSignal,
  onFileProgress?: (progress: UploadFileProgress) => void,
  onStorageTargetProgress?: (progress: UploadStorageTargetProgress) => void,
  onMimeDetectorProgress?: (progress: UploadMimeDetectorProgress) => void,
  onScannerProgress?: (progress: UploadScannerProgress) => void,
): Promise<AsyncUploadAccepted | UploadResult> {
  const form = createUploadForm(files, mode);
  signal.throwIfAborted();
  const id = options.operationId ?? generateOperationId();
  const disconnect = options.progress
    ? await options.progress.connect(
        id,
        files.length,
        {
          onProgress,
          onFileProgress,
          onMimeDetectorProgress,
          onScannerProgress,
          onStorageTargetProgress,
        },
        signal,
      )
    : undefined;

  try {
    signal.throwIfAborted();
    const headers = new Headers({ 'X-Upload-Id': id });
    if (mode === 'multipart') {
      headers.set('X-Upload-Manifest', '1');
    }
    if (options.accessToken) {
      headers.set('Authorization', `Bearer ${await options.accessToken()}`);
    }

    const response = await fetch(options.endpoint, {
      method: 'POST',
      body: form,
      headers,
      credentials: options.accessToken ? 'omit' : 'include',
      signal,
    });
    if (!response.ok) {
      const problem: { error?: string } | null = await response.json().catch(() => null);
      throw new Error(`HTTP ${response.status}${problem?.error ? `: ${problem.error}` : ''}`);
    }
    if (response.status === 202) {
      return (await response.json()) as AsyncUploadAccepted;
    }
    return (await response.json()) as UploadResult;
  } finally {
    await disconnect?.().catch(() => undefined);
  }
}

export function describeUploadOutcome(outcome: UploadResult | UploadJobStatusResult): string {
  if ('jobId' in outcome) {
    return `Async job ${outcome.jobId.slice(0, 8)} finished with status ${outcome.status} (${outcome.files.length} file(s)).`;
  }
  return `Last successful upload: ${outcome.files.length} file(s) stored.`;
}
