import { useEffect, useId, useRef, useState } from 'react';
import type { FormEvent } from 'react';
import {
  applyBatchProgress,
  applyFileProgress,
  applyMimeDetectorProgress,
  applyScannerProgress,
  applyStorageTargetProgress,
  applySyncResult,
  applyUploadFailure,
  createLiveBatchState,
} from '../client/live-snapshot-adapter';
import type { LiveBatchState } from '../client/live-snapshot-adapter';
import {
  fileProgressView,
  initialProgress,
  progressLabel,
  upload,
} from '../client/upload-client';
import type {
  UploadFileProgress,
  UploadMode,
  UploadOptions,
  UploadProgress,
  UploadResult,
} from '../client/upload-client';

export interface UploadProps extends UploadOptions {
  showInlineList?: boolean;
  onUploaded?: (result: UploadResult) => void;
  onLiveStateChange?: (state: LiveBatchState) => void;
}

export function BufferedUpload(props: UploadProps) {
  return <UploadControl {...props} mode="buffered" />;
}

export function MultipartUpload(props: UploadProps) {
  return <UploadControl {...props} mode="multipart" />;
}

function UploadControl({
  mode,
  showInlineList = true,
  onUploaded,
  onLiveStateChange,
  ...options
}: UploadProps & { mode: UploadMode }) {
  const input = useId();
  const active = useRef<AbortController | null>(null);
  const liveStateRef = useRef<LiveBatchState>({ files: [], events: [], nextEventSeq: 1 });
  const [files, setFiles] = useState<File[]>([]);
  const [busy, setBusy] = useState(false);
  const [progress, setProgress] = useState<UploadProgress | null>(null);
  const [fileProgress, setFileProgress] = useState<Partial<Record<number, UploadFileProgress>>>({});
  const [error, setError] = useState('');

  useEffect(() => () => active.current?.abort(), []);

  function updateLiveState(next: LiveBatchState) {
    liveStateRef.current = next;
    onLiveStateChange?.(next);
  }

  async function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (active.current || !files.length) return;
    const controller = new AbortController();
    active.current = controller;
    setBusy(true);
    setError('');
    setProgress(initialProgress);
    setFileProgress({});
    updateLiveState(applyBatchProgress(createLiveBatchState(files), initialProgress));

    try {
      const result = await upload(
        options,
        mode,
        files,
        (update) => {
          if (update.stage !== 'Completed') {
            setProgress(update);
            updateLiveState(applyBatchProgress(liveStateRef.current, update));
          }
        },
        controller.signal,
        (update) => {
          setFileProgress((current) => ({ ...current, [update.fileNumber]: update }));
          updateLiveState(applyFileProgress(liveStateRef.current, update));
        },
        (targetUpdate) => {
          updateLiveState(applyStorageTargetProgress(liveStateRef.current, targetUpdate));
        },
        (detectorUpdate) => {
          updateLiveState(applyMimeDetectorProgress(liveStateRef.current, detectorUpdate));
        },
        (scannerUpdate) => {
          updateLiveState(applyScannerProgress(liveStateRef.current, scannerUpdate));
        },
      );
      controller.signal.throwIfAborted();
      setProgress({ ...initialProgress, stage: 'Completed' });
      updateLiveState(applySyncResult(liveStateRef.current, result));
      onUploaded?.(result);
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
      active.current = null;
      setBusy(false);
    }
  }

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
            setError('');
            updateLiveState(createLiveBatchState(selected));
          }}
        />
      </label>
      <div className="upload-actions">
        <button type="submit" disabled={busy || !files.length}>
          Upload
        </button>
        <button type="button" disabled={!busy} onClick={() => active.current?.abort()}>
          Cancel
        </button>
      </div>
      {progress && (
        <p role="status">
          {progressLabel(progress)}
          {progress.percentage != null && ` · ${progress.percentage}%`}
          {progress.stage === 'Receiving' &&
            progress.percentage === null &&
            progress.bytes !== null &&
            ` · ${progress.bytes.toLocaleString()} bytes`}
        </p>
      )}
      {progress && (progress.stage === 'Receiving' || progress.stage === 'Storing') && (
        <progress
          aria-label={progressLabel(progress)}
          max={100}
          value={progress.percentage ?? undefined}
        />
      )}
      {showInlineList && files.length > 0 && (
        <ul className="upload-file-list" aria-label="Selected files">
          {files.map((file, index) => {
            const row = fileProgressView(fileProgress[index + 1], progress?.stage);
            return (
              <li key={index}>
                <span className="upload-file-name">{file.name}</span>
                <span>
                  {row.label}
                  {row.percentage !== null && ` · ${row.percentage}%`}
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
