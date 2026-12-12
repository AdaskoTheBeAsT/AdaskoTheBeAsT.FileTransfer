import { HubConnectionBuilder } from '@microsoft/signalr';

export type UploadMode = 'buffered' | 'multipart';
export type UploadStage = 'Receiving' | 'CheckingMime' | 'PendingScan' | 'Scanning' | 'Promoting' | 'Storing'
  | 'Completed' | 'Rejected' | 'Failed' | 'Canceled';

export type UploadJobStatus = 'PendingScan' | 'Scanning' | 'Promoting' | 'Completed'
  | 'Rejected' | 'Failed' | 'Canceled' | 'Expired';

export interface UploadProgress {
  stage: UploadStage;
  fileNumber: number | null;
  bytes: number | null;
  totalBytes: number | null;
  percentage: number | null;
}

export interface UploadFileProgress extends UploadProgress {
  operationId: string;
  fileNumber: number;
  stage: 'Receiving' | 'CheckingMime' | 'PendingScan' | 'Scanning' | 'Promoting' | 'Storing';
  status: 'InProgress' | 'Completed';
}

export interface UploadOptions {
  endpoint: string;
  hubUrl: string;
  /** Same identity for the hub and the POST. Omit for cookie authentication. */
  accessToken?: () => string | Promise<string>;
  accept?: string;
  multiple?: boolean;
}

export interface UploadResult {
  files: { file: { length: number; mimeType: string; sha256?: string | null }; storage: { id: string; version: string | null } }[];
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

export function isAsyncUploadAccepted(result: AsyncUploadAccepted | UploadResult): result is AsyncUploadAccepted {
  return 'jobId' in result && 'statusUrl' in result;
}

export function isTerminalJobStatus(status: UploadJobStatus): boolean {
  return status === 'Completed'
    || status === 'Rejected'
    || status === 'Failed'
    || status === 'Canceled'
    || status === 'Expired';
}

export function uploadStageFromJobStatus(status: UploadJobStatus): UploadStage {
  switch (status) {
    case 'PendingScan': return 'PendingScan';
    case 'Scanning': return 'Scanning';
    case 'Promoting': return 'Promoting';
    case 'Completed': return 'Completed';
    case 'Rejected': return 'Rejected';
    case 'Canceled': return 'Canceled';
    case 'Failed':
    case 'Expired': return 'Failed';
  }
}

export function formatCancelUrl(jobId: string, cancelUrlTemplate = '/uploads/{jobId}/cancel'): string {
  return cancelUrlTemplate.replace('{jobId}', encodeURIComponent(jobId));
}

export interface PollUploadStatusOptions {
  accessToken?: () => string | Promise<string>;
  intervalMs?: number;
  onStatus?: (status: UploadJobStatusResult) => void;
  signal?: AbortSignal;
}

export async function pollUploadStatus(
  statusUrl: string,
  options: PollUploadStatusOptions = {},
): Promise<UploadJobStatusResult> {
  const intervalMs = Math.max(50, options.intervalMs ?? 500);
  while (true) {
    options.signal?.throwIfAborted();
    const status = await getUploadStatus(statusUrl, options.accessToken, options.signal);
    options.onStatus?.(status);
    if (isTerminalJobStatus(status.status)) {
      return status;
    }
    await delayWithAbort(intervalMs, options.signal);
  }
}

function delayWithAbort(ms: number, signal?: AbortSignal): Promise<void> {
  if (!signal) {
    return new Promise(resolve => setTimeout(resolve, ms));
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
  stage: 'Receiving', fileNumber: null, bytes: null, totalBytes: null, percentage: null,
};

export function progressLabel(progress: UploadProgress): string {
  switch (progress.stage) {
    case 'Receiving': return 'Receiving upload';
    case 'CheckingMime': return `Checking MIME type (file ${progress.fileNumber})`;
    case 'PendingScan': return 'Queued for security scan';
    case 'Scanning': return `Scanning for threats (file ${progress.fileNumber})`;
    case 'Promoting': return progress.fileNumber !== null
      ? `Promoting to final storage (file ${progress.fileNumber})`
      : 'Promoting to final storage';
    case 'Storing': return 'Saving to final storage';
    case 'Completed': return 'Upload complete';
    case 'Rejected': return 'Upload rejected';
    case 'Failed': return 'Upload failed';
    case 'Canceled': return 'Upload canceled';
  }
}

export function fileProgressView(progress: UploadFileProgress | undefined, batchStage: UploadStage | undefined) {
  const withoutBar = (label: string) => ({ label, showProgress: false, percentage: null });
  if (batchStage === 'Completed') return withoutBar('Uploaded');
  if (batchStage === 'Rejected' || batchStage === 'Failed' || batchStage === 'Canceled') {
    return withoutBar('Upload not confirmed');
  }
  if (!progress) return withoutBar(batchStage ? 'Waiting to be received' : 'Ready to upload');
  const completed = progress.status === 'Completed';
  switch (progress.stage) {
    case 'Receiving': return completed ? withoutBar('Received · Waiting for checks')
      : { label: 'Receiving', showProgress: true, percentage: progress.percentage };
    case 'CheckingMime': return withoutBar(completed ? 'File type verified' : 'Checking file type…');
    case 'PendingScan': return withoutBar(completed ? 'Queued for scan' : 'Waiting for scan…');
    case 'Scanning': return withoutBar(completed ? 'Checks passed · Waiting to save' : 'Scanning for viruses…');
    case 'Promoting': return completed ? withoutBar('Promoted · Awaiting batch result')
      : { label: 'Promoting', showProgress: true, percentage: progress.percentage };
    case 'Storing': return completed ? withoutBar('Saved · Awaiting batch result')
      : { label: 'Saving', showProgress: true, percentage: progress.percentage };
  }
}

export function createUploadForm(files: readonly File[], mode: UploadMode): FormData {
  if (!files.length || files.some(file => !file.size)) {
    throw new Error('Choose at least one non-empty file.');
  }

  const form = new FormData();
  if (mode === 'multipart') {
    form.append('__uploadFileSizes', JSON.stringify(files.map(file => file.size)));
  }
  files.forEach(file => form.append('files', file));
  return form;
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

  const response = await fetch(statusUrl, { method: 'GET', headers, signal });
  if (!response.ok) {
    const problem: { error?: string } | null = await response.json().catch(() => null);
    throw new Error(`HTTP ${response.status}${problem?.error ? `: ${problem.error}` : ''}`);
  }
  return await response.json() as UploadJobStatusResult;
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

  const response = await fetch(cancelUrl, { method: 'DELETE', headers, signal });
  if (!response.ok) {
    const problem: { error?: string } | null = await response.json().catch(() => null);
    throw new Error(`HTTP ${response.status}${problem?.error ? `: ${problem.error}` : ''}`);
  }
  return await response.json() as UploadJobStatusResult;
}

export async function upload(
  options: UploadOptions, mode: UploadMode, files: readonly File[],
  onProgress: (progress: UploadProgress) => void, signal: AbortSignal,
  onFileProgress?: (progress: UploadFileProgress) => void,
): Promise<UploadResult> {
  const result = await uploadCore(options, mode, files, onProgress, signal, onFileProgress);
  if (isAsyncUploadAccepted(result)) {
    throw new Error(`Expected synchronous 200 OK upload result, received 202 Accepted for job ${result.jobId}.`);
  }
  return result;
}

export async function uploadAsync(
  options: UploadOptions, mode: UploadMode, files: readonly File[],
  onProgress: (progress: UploadProgress) => void, signal: AbortSignal,
  onFileProgress?: (progress: UploadFileProgress) => void,
): Promise<AsyncUploadAccepted | UploadResult> {
  return await uploadCore(options, mode, files, onProgress, signal, onFileProgress);
}

async function uploadCore(
  options: UploadOptions, mode: UploadMode, files: readonly File[],
  onProgress: (progress: UploadProgress) => void, signal: AbortSignal,
  onFileProgress?: (progress: UploadFileProgress) => void,
): Promise<AsyncUploadAccepted | UploadResult> {
  const form = createUploadForm(files, mode);
  signal.throwIfAborted();
  const id = crypto.randomUUID();
  const hub = new HubConnectionBuilder()
    .withUrl(options.hubUrl, { accessTokenFactory: options.accessToken })
    .build();
  hub.on('UploadProgressDetailed', (
    operationId: string, stage: UploadStage, fileNumber: number | null,
    bytes: number | null, totalBytes: number | null, percentage: number | null,
  ) => {
    if (!signal.aborted && operationId.toLowerCase() === id) {
      onProgress({ stage, fileNumber, bytes, totalBytes, percentage });
    }
  });
  if (onFileProgress) {
    hub.on('UploadFileProgress', (progress: UploadFileProgress) => {
      if (!signal.aborted && progress.operationId.toLowerCase() === id
        && Number.isInteger(progress.fileNumber) && progress.fileNumber > 0 && progress.fileNumber <= files.length) {
        onFileProgress(progress);
      }
    });
  }

  const stop = () => { void hub.stop().catch(() => undefined); };
  signal.addEventListener('abort', stop, { once: true });
  try {
    await hub.start();
    signal.throwIfAborted();
    const headers = new Headers({ 'X-Upload-Id': id });
    if (mode === 'multipart') {
      headers.set('X-Upload-Manifest', '1');
    }
    if (options.accessToken) {
      headers.set('Authorization', `Bearer ${await options.accessToken()}`);
    }

    const response = await fetch(options.endpoint, { method: 'POST', body: form, headers, signal });
    if (!response.ok) {
      const problem: { error?: string } | null = await response.json().catch(() => null);
      throw new Error(`HTTP ${response.status}${problem?.error ? `: ${problem.error}` : ''}`);
    }
    if (response.status === 202) {
      return await response.json() as AsyncUploadAccepted;
    }
    return await response.json() as UploadResult;
  } finally {
    signal.removeEventListener('abort', stop);
    await hub.stop().catch(() => undefined);
  }
}
