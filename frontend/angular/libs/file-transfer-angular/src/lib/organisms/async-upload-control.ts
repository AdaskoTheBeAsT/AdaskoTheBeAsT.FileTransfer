import {
  ChangeDetectionStrategy,
  Component,
  computed,
  DestroyRef,
  inject,
  input,
  output,
  signal,
} from '@angular/core';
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
  UploadProgress,
  UploadProgressHandlers,
  UploadResult,
} from '../client/upload-client';

@Component({
  selector: 'adasko-async-upload-control',
  standalone: true,
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <form class="upload-control" (submit)="submit($event)">
      <label>
        Select files
        <input
          type="file"
          [attr.accept]="options().accept ?? null"
          [multiple]="options().multiple ?? true"
          [disabled]="busy()"
          (change)="select($event)"
        />
      </label>
      <div class="upload-actions">
        <button type="submit" [disabled]="busy() || !files().length">Upload</button>
        <button type="button" [disabled]="!canCancel()" (click)="cancel()">Cancel</button>
      </div>
      @if (progress(); as update) {
        <p role="status">
          {{ label(update) }}
          @if (jobStatus(); as status) {
            · Job {{ status.jobId.slice(0, 8) }} ({{ status.status }})
          }
          @if (update.percentage !== null) {
            · {{ update.percentage }}%
          } @else if (update.stage === 'Receiving' && update.bytes !== null) {
            · {{ update.bytes.toLocaleString() }} bytes
          }
        </p>
        @if (
          update.stage === 'Receiving' ||
          update.stage === 'Storing' ||
          update.stage === 'Promoting'
        ) {
          <progress
            [attr.aria-label]="label(update)"
            max="100"
            [attr.value]="update.percentage"
          ></progress>
        }
      }
      @if (files().length && showInlineList()) {
        <ul class="upload-file-list" aria-label="Selected files">
          @for (file of files(); track $index) {
            @let row = fileView(fileProgress()[$index + 1], progress()?.stage);
            @let serverFile = jobStatus()?.files?.[$index];
            <li>
              <span class="upload-file-name">{{ file.name }}</span>
              <span>
                {{ row.label }}
                @if (row.percentage !== null) {
                  · {{ row.percentage }}%
                }
                @if (serverFile?.verdict; as verdict) {
                  · {{ verdict }}
                  @if (serverFile?.scannerDetail; as detail) {
                    ({{ detail }})
                  }
                }
              </span>
              @if (row.showProgress) {
                <progress
                  [attr.aria-label]="row.label + ' file ' + ($index + 1) + ': ' + file.name"
                  max="100"
                  [attr.value]="row.percentage"
                ></progress>
              }
            </li>
          }
        </ul>
      }
      @if (error()) {
        <p role="alert">{{ error() }}</p>
      }
    </form>
  `,
})
export class AsyncUploadControl {
  readonly options = input.required<AsyncUploadOptions>();
  readonly showInlineList = input(true);
  readonly accepted = output<AsyncUploadAccepted>();
  readonly statusChanged = output<UploadJobStatusResult>();
  readonly completed = output<UploadJobStatusResult | UploadResult>();
  readonly liveStateChange = output<LiveBatchState>();

  protected readonly files = signal<File[]>([]);
  protected readonly busy = signal(false);
  protected readonly progress = signal<UploadProgress | null>(null);
  protected readonly fileProgress = signal<Partial<Record<number, UploadFileProgress>>>({});
  protected readonly jobStatus = signal<UploadJobStatusResult | null>(null);
  protected readonly error = signal('');
  protected readonly canCancel = computed(() => {
    const status = this.jobStatus();
    return this.busy() || (status !== null && !isTerminalJobStatus(status.status));
  });
  protected readonly label = progressLabel;
  protected readonly fileView = fileProgressView;

  private active?: AbortController;
  private activeJobId?: string;
  private liveState: LiveBatchState = { files: [], events: [], nextEventSeq: 1 };

  constructor() {
    inject(DestroyRef).onDestroy(() => this.active?.abort());
  }

  private updateLiveState(next: LiveBatchState): void {
    this.liveState = next;
    this.liveStateChange.emit(next);
  }

  protected select(event: Event): void {
    const selected = Array.from((event.target as HTMLInputElement).files ?? []);
    this.files.set(selected);
    this.progress.set(null);
    this.fileProgress.set({});
    this.jobStatus.set(null);
    this.error.set('');
    this.updateLiveState(createLiveBatchState(selected));
  }

  protected async cancel(): Promise<void> {
    const jobId = this.activeJobId;
    this.active?.abort();
    if (jobId) {
      try {
        const opts = this.options();
        const canceled = await cancelUpload(
          formatCancelUrl(jobId, opts.cancelUrlTemplate),
          opts.accessToken,
        );
        this.jobStatus.set(canceled);
        this.progress.set({ ...initialProgress, stage: 'Canceled' });
        this.updateLiveState(applyJobStatus(this.liveState, canceled));
        this.statusChanged.emit(canceled);
      } catch {
        // Ignore cancel race if the job already reached a terminal state.
      }
    }
  }

  protected async submit(event: Event): Promise<void> {
    event.preventDefault();
    if (this.active || !this.files().length) return;
    const opts = this.options();
    const controller = new AbortController();
    this.active = controller;
    this.activeJobId = undefined;
    this.busy.set(true);
    this.error.set('');
    this.jobStatus.set(null);
    this.progress.set(initialProgress);
    this.fileProgress.set({});
    this.updateLiveState(applyBatchProgress(createLiveBatchState(this.files()), initialProgress));

    const operationId = opts.operationId ?? generateOperationId();
    const handlers: UploadProgressHandlers = {
      onProgress: (update) => {
        if (update.stage !== 'Completed') {
          this.progress.set(update);
          this.updateLiveState(applyBatchProgress(this.liveState, update));
        }
      },
      onFileProgress: (update) => {
        this.fileProgress.update((current) => ({ ...current, [update.fileNumber]: update }));
        this.updateLiveState(applyFileProgress(this.liveState, update));
      },
      onMimeDetectorProgress: (detectorUpdate) => {
        this.updateLiveState(applyMimeDetectorProgress(this.liveState, detectorUpdate));
      },
      onScannerProgress: (scannerUpdate) => {
        this.updateLiveState(applyScannerProgress(this.liveState, scannerUpdate));
      },
      onStorageTargetProgress: (targetUpdate) => {
        this.updateLiveState(applyStorageTargetProgress(this.liveState, targetUpdate));
      },
    };
    let disconnectProgress: (() => Promise<void>) | undefined;

    try {
      if (opts.progress) {
        disconnectProgress = await opts.progress.connect(
          operationId,
          this.files().length,
          handlers,
          controller.signal,
        );
      }

      const response = await uploadAsync(
        { ...opts, progress: undefined, operationId },
        opts.mode ?? 'multipart',
        this.files(),
        handlers.onProgress,
        controller.signal,
        handlers.onFileProgress,
        handlers.onStorageTargetProgress,
        handlers.onMimeDetectorProgress,
        handlers.onScannerProgress,
      );
      controller.signal.throwIfAborted();

      if (!isAsyncUploadAccepted(response)) {
        this.progress.set({ ...initialProgress, stage: 'Completed' });
        this.updateLiveState(applySyncResult(this.liveState, response));
        this.completed.emit(response);
        return;
      }

      this.activeJobId = response.jobId;
      const acceptedProgress: UploadProgress = {
        ...initialProgress,
        stage: uploadStageFromJobStatus(response.status),
      };
      this.progress.set(acceptedProgress);
      this.updateLiveState(applyBatchProgress(this.liveState, acceptedProgress));
      this.accepted.emit(response);

      const terminal = await pollUploadStatus(response.statusUrl, {
        accessToken: opts.accessToken,
        intervalMs: opts.pollIntervalMs,
        signal: controller.signal,
        onStatus: (status) => {
          this.jobStatus.set(status);
          this.progress.set({
            ...initialProgress,
            stage: uploadStageFromJobStatus(status.status),
          });
          this.updateLiveState(applyJobStatus(this.liveState, status));
          this.statusChanged.emit(status);
        },
      });

      this.activeJobId = undefined;
      if (
        terminal.status === 'Rejected' ||
        terminal.status === 'Failed' ||
        terminal.status === 'Expired'
      ) {
        this.error.set(terminal.errorMessage || `Upload ${terminal.status.toLowerCase()}.`);
      }
      this.completed.emit(terminal);
    } catch (failure) {
      if (controller.signal.aborted) {
        this.progress.set({ ...initialProgress, stage: 'Canceled' });
        this.updateLiveState(applyUploadFailure(this.liveState, 'Canceled by user', true));
      } else {
        const message = failure instanceof Error ? failure.message : 'Upload failed.';
        this.progress.update((current) =>
          current?.stage === 'Rejected' ? current : { ...initialProgress, stage: 'Failed' },
        );
        this.error.set(message);
        this.updateLiveState(applyUploadFailure(this.liveState, message, false));
      }
    } finally {
      await disconnectProgress?.().catch(() => undefined);
      this.active = undefined;
      this.activeJobId = undefined;
      this.busy.set(false);
    }
  }
}

@Component({
  selector: 'adasko-async-upload',
  standalone: true,
  imports: [AsyncUploadControl],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <adasko-async-upload-control
      [options]="options()"
      [showInlineList]="showInlineList()"
      (accepted)="accepted.emit($event)"
      (statusChanged)="statusChanged.emit($event)"
      (completed)="completed.emit($event)"
      (liveStateChange)="liveStateChange.emit($event)"
    />
  `,
})
export class AsyncUpload {
  readonly options = input.required<AsyncUploadOptions>();
  readonly showInlineList = input(true);
  readonly accepted = output<AsyncUploadAccepted>();
  readonly statusChanged = output<UploadJobStatusResult>();
  readonly completed = output<UploadJobStatusResult | UploadResult>();
  readonly liveStateChange = output<LiveBatchState>();
}

@Component({
  selector: 'adasko-hybrid-upload',
  standalone: true,
  imports: [AsyncUploadControl],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <adasko-async-upload-control
      [options]="options()"
      [showInlineList]="showInlineList()"
      (accepted)="accepted.emit($event)"
      (statusChanged)="statusChanged.emit($event)"
      (completed)="completed.emit($event)"
      (liveStateChange)="liveStateChange.emit($event)"
    />
  `,
})
export class HybridUpload {
  readonly options = input.required<AsyncUploadOptions>();
  readonly showInlineList = input(true);
  readonly accepted = output<AsyncUploadAccepted>();
  readonly statusChanged = output<UploadJobStatusResult>();
  readonly completed = output<UploadJobStatusResult | UploadResult>();
  readonly liveStateChange = output<LiveBatchState>();
}
