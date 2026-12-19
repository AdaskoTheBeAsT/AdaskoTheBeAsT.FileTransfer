import { useEffect, useId, useRef, useState } from 'react';
import type { FormEvent } from 'react';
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
} from '../client/live-snapshot-adapter';
import type { LiveBatchState } from '../client/live-snapshot-adapter';
import {
  cancelUpload,
  fileProgressView,
  formatCancelUrl,
  generateOperationId,
  initialProgress,
  isAsyncUploadAccepted,
  isTerminalJobStatus,
  pollUploadStatus,
  progressLabel,
  uploadAsync,
  uploadStageFromJobStatus,
} from '../client/upload-client';
import type {
  AsyncUploadAccepted,
  AsyncUploadOptions,
  UploadFileProgress,
  UploadJobStatusResult,
  UploadMode,
  UploadProgress,
  UploadProgressHandlers,
  UploadResult,
} from '../client/upload-client';

export interface AsyncUploadProps extends AsyncUploadOptions {
  showInlineList?: boolean;
  onAccepted?: (accepted: AsyncUploadAccepted) => void;
  onStatusChange?: (status: UploadJobStatusResult) => void;
  onCompleted?: (result: UploadJobStatusResult | UploadResult) => void;
  onLiveStateChange?: (state: LiveBatchState) => void;
}

export function AsyncUpload(props: AsyncUploadProps) {
  return <AsyncUploadControl {...props} mode={props.mode ?? 'multipart'} />;
}

export function HybridUpload(props: AsyncUploadProps) {
  return <AsyncUploadControl {...props} mode={props.mode ?? 'multipart'} />;
}

function AsyncUploadControl({
  mode,
  cancelUrlTemplate,
  pollIntervalMs,
  showInlineList = true,
  onAccepted,
  onStatusChange,
  onCompleted,
  onLiveStateChange,
  ...options
}: AsyncUploadProps & { mode: UploadMode }) {
  const input = useId();
  const active = useRef<AbortController | null>(null);
  const activeJobId = useRef<string | null>(null);
  const liveStateRef = useRef<LiveBatchState>({ files: [], events: [], nextEventSeq: 1 });
  const [files, setFiles] = useState<File[]>([]);
  const [busy, setBusy] = useState(false);
  const [progress, setProgress] = useState<UploadProgress | null>(null);
  const [fileProgress, setFileProgress] = useState<Partial<Record<number, UploadFileProgress>>>({});
  const [jobStatus, setJobStatus] = useState<UploadJobStatusResult | null>(null);
  const [error, setError] = useState('');

  useEffect(() => () => active.current?.abort(), []);

  function updateLiveState(next: LiveBatchState) {
    liveStateRef.current = next;
    onLiveStateChange?.(next);
  }

  async function handleCancel() {
    const jobId = activeJobId.current;
    active.current?.abort();
    if (jobId) {
      try {
        const canceled = await cancelUpload(
          formatCancelUrl(jobId, cancelUrlTemplate),
          options.accessToken,
        );
        setJobStatus(canceled);
        setProgress({ ...initialProgress, stage: 'Canceled' });
        updateLiveState(applyJobStatus(liveStateRef.current, canceled));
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
    updateLiveState(applyBatchProgress(createLiveBatchState(files), initialProgress));

    const operationId = options.operationId ?? generateOperationId();
    const handlers: UploadProgressHandlers = {
      onProgress: (update) => {
        if (update.stage !== 'Completed') {
          setProgress(update);
          updateLiveState(applyBatchProgress(liveStateRef.current, update));
        }
      },
      onFileProgress: (update) => {
        setFileProgress((current) => ({ ...current, [update.fileNumber]: update }));
        updateLiveState(applyFileProgress(liveStateRef.current, update));
      },
      onMimeDetectorProgress: (detectorUpdate) => {
        updateLiveState(applyMimeDetectorProgress(liveStateRef.current, detectorUpdate));
      },
      onScannerProgress: (scannerUpdate) => {
        updateLiveState(applyScannerProgress(liveStateRef.current, scannerUpdate));
      },
      onStorageTargetProgress: (targetUpdate) => {
        updateLiveState(applyStorageTargetProgress(liveStateRef.current, targetUpdate));
      },
    };
    let disconnectProgress: (() => Promise<void>) | undefined;

    try {
      if (options.progress) {
        disconnectProgress = await options.progress.connect(
          operationId,
          files.length,
          handlers,
          controller.signal,
        );
      }

      const response = await uploadAsync(
        { ...options, progress: undefined, operationId },
        mode,
        files,
        handlers.onProgress,
        controller.signal,
        handlers.onFileProgress,
        handlers.onStorageTargetProgress,
        handlers.onMimeDetectorProgress,
        handlers.onScannerProgress,
      );
      controller.signal.throwIfAborted();

      if (!isAsyncUploadAccepted(response)) {
        setProgress({ ...initialProgress, stage: 'Completed' });
        updateLiveState(applySyncResult(liveStateRef.current, response));
        onCompleted?.(response);
        return;
      }

      activeJobId.current = response.jobId;
      const acceptedProgress: UploadProgress = {
        ...initialProgress,
        stage: uploadStageFromJobStatus(response.status),
      };
      setProgress(acceptedProgress);
      updateLiveState(applyBatchProgress(liveStateRef.current, acceptedProgress));
      onAccepted?.(response);

      const terminal = await pollUploadStatus(response.statusUrl, {
        accessToken: options.accessToken,
        intervalMs: pollIntervalMs,
        signal: controller.signal,
        onStatus: (status) => {
          setJobStatus(status);
          setProgress({ ...initialProgress, stage: uploadStageFromJobStatus(status.status) });
          updateLiveState(applyJobStatus(liveStateRef.current, status));
          onStatusChange?.(status);
        },
      });

      activeJobId.current = null;
      if (
        terminal.status === 'Rejected' ||
        terminal.status === 'Failed' ||
        terminal.status === 'Expired'
      ) {
        setError(terminal.errorMessage || `Upload ${terminal.status.toLowerCase()}.`);
      }
      onCompleted?.(terminal);
    } catch (failure) {
      if (controller.signal.aborted) {
        setProgress({ ...initialProgress, stage: 'Canceled' });
        updateLiveState(applyUploadFailure(liveStateRef.current, 'Canceled by user', true));
      } else {
        const message = failure instanceof Error ? failure.message : 'Upload failed.';
        setProgress((current) =>
          current?.stage === 'Rejected' ? current : { ...initialProgress, stage: 'Failed' },
        );
        setError(message);
        updateLiveState(applyUploadFailure(liveStateRef.current, message, false));
      }
    } finally {
      await disconnectProgress?.().catch(() => undefined);
      active.current = null;
      activeJobId.current = null;
      setBusy(false);
    }
  }

  const canCancel = busy || (jobStatus !== null && !isTerminalJobStatus(jobStatus.status));

  return (
    <form className="upload-control" onSubmit={submit}>
      <label htmlFor={input}>
        Select files
        <input
          id={input}
          type="file"
          accept={options.accept}
          multiple={options.multiple ?? true}
          disabled={busy}
          onChange={(event) => {
            const selected = Array.from(event.currentTarget.files ?? []);
            setFiles(selected);
            setProgress(null);
            setFileProgress({});
            setJobStatus(null);
            setError('');
            updateLiveState(createLiveBatchState(selected));
          }}
        />
      </label>
      <div className="upload-actions">
        <button type="submit" disabled={busy || !files.length}>
          Upload
        </button>
        <button type="button" disabled={!canCancel} onClick={() => void handleCancel()}>
          Cancel
        </button>
      </div>
      {progress && (
        <p role="status">
          {progressLabel(progress)}
          {jobStatus && ` · Job ${jobStatus.jobId.slice(0, 8)} (${jobStatus.status})`}
          {progress.percentage != null && ` · ${progress.percentage}%`}
          {progress.stage === 'Receiving' &&
            progress.percentage === null &&
            progress.bytes !== null &&
            ` · ${progress.bytes.toLocaleString()} bytes`}
        </p>
      )}
      {progress &&
        (progress.stage === 'Receiving' ||
          progress.stage === 'Storing' ||
          progress.stage === 'Promoting') && (
          <progress
            aria-label={progressLabel(progress)}
            max={100}
            value={progress.percentage ?? undefined}
          />
        )}
      {showInlineList && files.length > 0 && (
        <ul className="upload-file-list" aria-label="Selected files">
          {files.map((file, index) => {
            const serverFile = jobStatus?.files[index];
            const row = fileProgressView(fileProgress[index + 1], progress?.stage);
            const verdictText = serverFile?.verdict
              ? ` · ${serverFile.verdict}${serverFile.scannerDetail ? ` (${serverFile.scannerDetail})` : ''}`
              : '';
            return (
              <li key={index}>
                <span className="upload-file-name">{file.name}</span>
                <span>
                  {row.label}
                  {row.percentage !== null && ` · ${row.percentage}%`}
                  {verdictText}
                </span>
                {row.showProgress && (
                  <progress
                    aria-label={`${row.label} file ${index + 1}: ${file.name}`}
                    max={100}
                    value={row.percentage ?? undefined}
                  />
                )}
              </li>
            );
          })}
        </ul>
      )}
      {error && <p role="alert">{error}</p>}
    </form>
  );
}
