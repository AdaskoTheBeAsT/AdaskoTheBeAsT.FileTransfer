import { useEffect, useId, useRef, useState } from 'react';
import type { FormEvent } from 'react';
import {
  cancelUpload,
  fileProgressView,
  formatCancelUrl,
  initialProgress,
  isAsyncUploadAccepted,
  isTerminalJobStatus,
  pollUploadStatus,
  progressLabel,
  upload,
  uploadAsync,
  uploadStageFromJobStatus,
} from '@adaskothebeast/upload-client';
import type {
  AsyncUploadAccepted,
  UploadFileProgress,
  UploadJobFileStatus,
  UploadJobStatus,
  UploadJobStatusResult,
  UploadMode,
  UploadOptions,
  UploadProgress,
  UploadResult,
} from '@adaskothebeast/upload-client';

export type {
  AsyncUploadAccepted,
  UploadJobFileStatus,
  UploadJobStatus,
  UploadJobStatusResult,
  UploadMode,
  UploadOptions,
  UploadProgress,
  UploadResult,
};
export { isAsyncUploadAccepted };

export interface UploadProps extends UploadOptions {
  onUploaded?: (result: UploadResult) => void;
}

export interface AsyncUploadProps extends UploadOptions {
  mode?: UploadMode;
  cancelUrlTemplate?: string;
  pollIntervalMs?: number;
  onAccepted?: (accepted: AsyncUploadAccepted) => void;
  onStatusChange?: (status: UploadJobStatusResult) => void;
  onCompleted?: (result: UploadJobStatusResult | UploadResult) => void;
}

export function BufferedUpload(props: UploadProps) {
  return <UploadControl {...props} mode="buffered" />;
}

export function MultipartUpload(props: UploadProps) {
  return <UploadControl {...props} mode="multipart" />;
}

export function AsyncUpload(props: AsyncUploadProps) {
  return <AsyncUploadControl {...props} mode={props.mode ?? 'multipart'} />;
}

export function HybridUpload(props: AsyncUploadProps) {
  return <AsyncUploadControl {...props} mode={props.mode ?? 'multipart'} />;
}

function UploadControl({ mode, onUploaded, ...options }: UploadProps & { mode: UploadMode }) {
  const input = useId();
  const active = useRef<AbortController | null>(null);
  const [files, setFiles] = useState<File[]>([]);
  const [busy, setBusy] = useState(false);
  const [progress, setProgress] = useState<UploadProgress | null>(null);
  const [fileProgress, setFileProgress] = useState<Partial<Record<number, UploadFileProgress>>>({});
  const [error, setError] = useState('');
  useEffect(() => () => active.current?.abort(), []);

  async function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (active.current || !files.length) return;
    const controller = new AbortController();
    active.current = controller;
    setBusy(true);
    setError('');
    setProgress(initialProgress);
    setFileProgress({});
    try {
      const result = await upload(options, mode, files, update => {
        if (update.stage !== 'Completed') setProgress(update);
      }, controller.signal, update => {
        setFileProgress(current => ({ ...current, [update.fileNumber]: update }));
      });
      controller.signal.throwIfAborted();
      setProgress({ ...initialProgress, stage: 'Completed' });
      onUploaded?.(result);
    } catch (failure) {
      if (controller.signal.aborted) {
        setProgress({ ...initialProgress, stage: 'Canceled' });
      } else {
        setProgress(current => current?.stage === 'Rejected' ? current : { ...initialProgress, stage: 'Failed' });
        setError(failure instanceof Error ? failure.message : 'Upload failed.');
      }
    } finally {
      active.current = null;
      setBusy(false);
    }
  }

  return (
    <form className="upload-control" onSubmit={submit}>
      <label htmlFor={input}>Files</label>
      <input id={input} type="file" accept={options.accept} multiple={options.multiple ?? true} disabled={busy}
        onChange={event => {
          setFiles(Array.from(event.currentTarget.files ?? []));
          setProgress(null);
          setFileProgress({});
          setError('');
        }} />
      <div className="upload-actions">
        <button type="submit" disabled={busy || !files.length}>Upload</button>
        <button type="button" disabled={!busy} onClick={() => active.current?.abort()}>Cancel</button>
      </div>
      <p role="status">{progress && progressLabel(progress)}
        {progress?.percentage != null && ` · ${progress.percentage}%`}
        {progress?.stage === 'Receiving' && progress.percentage === null && progress.bytes !== null
          && ` · ${progress.bytes.toLocaleString()} bytes`}
      </p>
      {progress && (progress.stage === 'Receiving' || progress.stage === 'Storing') &&
        <progress aria-label={progressLabel(progress)} max={100} value={progress.percentage ?? undefined} />}
      {files.length > 0 && <ul className="upload-file-list" aria-label="Selected files">
        {files.map((file, index) => {
          const row = fileProgressView(fileProgress[index + 1], progress?.stage);
          return <li key={index}>
            <span className="upload-file-name">{file.name}</span>
            <span>{row.label}{row.percentage !== null && ` · ${row.percentage}%`}</span>
            {row.showProgress && <progress aria-label={`${row.label} file ${index + 1}: ${file.name}`}
              max={100} value={row.percentage ?? undefined} />}
          </li>;
        })}
      </ul>}
      {error && <p role="alert">{error}</p>}
    </form>
  );
}

function AsyncUploadControl({
  mode,
  cancelUrlTemplate,
  pollIntervalMs,
  onAccepted,
  onStatusChange,
  onCompleted,
  ...options
}: AsyncUploadProps & { mode: UploadMode }) {
  const input = useId();
  const active = useRef<AbortController | null>(null);
  const activeJobId = useRef<string | null>(null);
  const [files, setFiles] = useState<File[]>([]);
  const [busy, setBusy] = useState(false);
  const [progress, setProgress] = useState<UploadProgress | null>(null);
  const [fileProgress, setFileProgress] = useState<Partial<Record<number, UploadFileProgress>>>({});
  const [jobStatus, setJobStatus] = useState<UploadJobStatusResult | null>(null);
  const [error, setError] = useState('');
  useEffect(() => () => active.current?.abort(), []);

  async function handleCancel() {
    const jobId = activeJobId.current;
    active.current?.abort();
    if (jobId) {
      try {
        const canceled = await cancelUpload(formatCancelUrl(jobId, cancelUrlTemplate), options.accessToken);
        setJobStatus(canceled);
        setProgress({ ...initialProgress, stage: 'Canceled' });
        onStatusChange?.(canceled);
      } catch {
        // Ignore cancel race if the job already reached a terminal state.
      }
    }
  }

  async function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (active.current || !files.length) return;
    const controller = new AbortController();
    active.current = controller;
    activeJobId.current = null;
    setBusy(true);
    setError('');
    setJobStatus(null);
    setProgress(initialProgress);
    setFileProgress({});
    try {
      const response = await uploadAsync(options, mode, files, update => {
        if (update.stage !== 'Completed') setProgress(update);
      }, controller.signal, update => {
        setFileProgress(current => ({ ...current, [update.fileNumber]: update }));
      });
      controller.signal.throwIfAborted();

      if (!isAsyncUploadAccepted(response)) {
        setProgress({ ...initialProgress, stage: 'Completed' });
        onCompleted?.(response);
        return;
      }

      activeJobId.current = response.jobId;
      setProgress({ ...initialProgress, stage: uploadStageFromJobStatus(response.status) });
      onAccepted?.(response);

      const terminal = await pollUploadStatus(response.statusUrl, {
        accessToken: options.accessToken,
        intervalMs: pollIntervalMs,
        signal: controller.signal,
        onStatus: status => {
          setJobStatus(status);
          setProgress({ ...initialProgress, stage: uploadStageFromJobStatus(status.status) });
          onStatusChange?.(status);
        },
      });

      activeJobId.current = null;
      if (terminal.status === 'Rejected' || terminal.status === 'Failed' || terminal.status === 'Expired') {
        setError(terminal.errorMessage || `Upload ${terminal.status.toLowerCase()}.`);
      }
      onCompleted?.(terminal);
    } catch (failure) {
      if (controller.signal.aborted) {
        setProgress({ ...initialProgress, stage: 'Canceled' });
      } else {
        setProgress(current => current?.stage === 'Rejected' ? current : { ...initialProgress, stage: 'Failed' });
        setError(failure instanceof Error ? failure.message : 'Upload failed.');
      }
    } finally {
      active.current = null;
      activeJobId.current = null;
      setBusy(false);
    }
  }

  const canCancel = busy || (jobStatus !== null && !isTerminalJobStatus(jobStatus.status));

  return (
    <form className="upload-control" onSubmit={submit}>
      <label htmlFor={input}>Files</label>
      <input id={input} type="file" accept={options.accept} multiple={options.multiple ?? true} disabled={busy}
        onChange={event => {
          setFiles(Array.from(event.currentTarget.files ?? []));
          setProgress(null);
          setFileProgress({});
          setJobStatus(null);
          setError('');
        }} />
      <div className="upload-actions">
        <button type="submit" disabled={busy || !files.length}>Upload</button>
        <button type="button" disabled={!canCancel} onClick={() => void handleCancel()}>Cancel</button>
      </div>
      <p role="status">{progress && progressLabel(progress)}
        {jobStatus && ` · Job ${jobStatus.jobId.slice(0, 8)} (${jobStatus.status})`}
        {progress?.percentage != null && ` · ${progress.percentage}%`}
        {progress?.stage === 'Receiving' && progress.percentage === null && progress.bytes !== null
          && ` · ${progress.bytes.toLocaleString()} bytes`}
      </p>
      {progress && (progress.stage === 'Receiving' || progress.stage === 'Storing' || progress.stage === 'Promoting') &&
        <progress aria-label={progressLabel(progress)} max={100} value={progress.percentage ?? undefined} />}
      {files.length > 0 && <ul className="upload-file-list" aria-label="Selected files">
        {files.map((file, index) => {
          const serverFile = jobStatus?.files[index];
          const row = fileProgressView(fileProgress[index + 1], progress?.stage);
          const verdictText = serverFile?.verdict
            ? ` · ${serverFile.verdict}${serverFile.scannerDetail ? ` (${serverFile.scannerDetail})` : ''}`
            : '';
          return <li key={index}>
            <span className="upload-file-name">{file.name}</span>
            <span>{row.label}{row.percentage !== null && ` · ${row.percentage}%`}{verdictText}</span>
            {row.showProgress && <progress aria-label={`${row.label} file ${index + 1}: ${file.name}`}
              max={100} value={row.percentage ?? undefined} />}
          </li>;
        })}
      </ul>}
      {error && <p role="alert">{error}</p>}
    </form>
  );
}
