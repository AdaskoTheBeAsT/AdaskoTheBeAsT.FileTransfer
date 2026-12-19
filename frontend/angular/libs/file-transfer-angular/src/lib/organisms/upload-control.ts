import {
  ChangeDetectionStrategy,
  Component,
  DestroyRef,
  inject,
  input,
  output,
  signal,
} from '@angular/core';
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

@Component({
  selector: 'adasko-upload-control',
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
        <button type="button" [disabled]="!busy()" (click)="cancel()">Cancel</button>
      </div>
      @if (progress(); as update) {
        <p role="status">
          {{ label(update) }}
          @if (update.percentage !== null) {
            · {{ update.percentage }}%
          } @else if (update.stage === 'Receiving' && update.bytes !== null) {
            · {{ update.bytes.toLocaleString() }} bytes
          }
        </p>
        @if (update.stage === 'Receiving' || update.stage === 'Storing') {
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
            <li>
              <span class="upload-file-name">{{ file.name }}</span>
              <span>
                {{ row.label }}
                @if (row.percentage !== null) {
                  · {{ row.percentage }}%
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
export class UploadControl {
  readonly mode = input.required<UploadMode>();
  readonly options = input.required<UploadOptions>();
  readonly showInlineList = input(true);
  readonly uploaded = output<UploadResult>();
  readonly liveStateChange = output<LiveBatchState>();

  protected readonly files = signal<File[]>([]);
  protected readonly busy = signal(false);
  protected readonly progress = signal<UploadProgress | null>(null);
  protected readonly fileProgress = signal<Partial<Record<number, UploadFileProgress>>>({});
  protected readonly error = signal('');
  protected readonly label = progressLabel;
  protected readonly fileView = fileProgressView;

  private active?: AbortController;
  private liveState: LiveBatchState = { files: [], events: [], nextEventSeq: 1 };

  constructor() {
    inject(DestroyRef).onDestroy(() => this.cancel());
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
    this.error.set('');
    this.updateLiveState(createLiveBatchState(selected));
  }

  protected cancel(): void {
    this.active?.abort();
  }

  protected async submit(event: Event): Promise<void> {
    event.preventDefault();
    if (this.active || !this.files().length) return;

    const controller = new AbortController();
    this.active = controller;
    this.busy.set(true);
    this.error.set('');
    this.progress.set(initialProgress);
    this.fileProgress.set({});
    this.updateLiveState(applyBatchProgress(createLiveBatchState(this.files()), initialProgress));

    try {
      const result = await upload(
        this.options(),
        this.mode(),
        this.files(),
        (update) => {
          if (update.stage !== 'Completed') {
            this.progress.set(update);
            this.updateLiveState(applyBatchProgress(this.liveState, update));
          }
        },
        controller.signal,
        (update) => {
          this.fileProgress.update((current) => ({ ...current, [update.fileNumber]: update }));
          this.updateLiveState(applyFileProgress(this.liveState, update));
        },
        (targetUpdate) => {
          this.updateLiveState(applyStorageTargetProgress(this.liveState, targetUpdate));
        },
        (detectorUpdate) => {
          this.updateLiveState(applyMimeDetectorProgress(this.liveState, detectorUpdate));
        },
        (scannerUpdate) => {
          this.updateLiveState(applyScannerProgress(this.liveState, scannerUpdate));
        },
      );
      controller.signal.throwIfAborted();
      this.progress.set({ ...initialProgress, stage: 'Completed' });
      this.updateLiveState(applySyncResult(this.liveState, result));
      this.uploaded.emit(result);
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
      this.active = undefined;
      this.busy.set(false);
    }
  }
}

@Component({
  selector: 'adasko-buffered-upload',
  standalone: true,
  imports: [UploadControl],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <adasko-upload-control
      mode="buffered"
      [options]="options()"
      [showInlineList]="showInlineList()"
      (uploaded)="uploaded.emit($event)"
      (liveStateChange)="liveStateChange.emit($event)"
    />
  `,
})
export class BufferedUpload {
  readonly options = input.required<UploadOptions>();
  readonly showInlineList = input(true);
  readonly uploaded = output<UploadResult>();
  readonly liveStateChange = output<LiveBatchState>();
}

@Component({
  selector: 'adasko-multipart-upload',
  standalone: true,
  imports: [UploadControl],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <adasko-upload-control
      mode="multipart"
      [options]="options()"
      [showInlineList]="showInlineList()"
      (uploaded)="uploaded.emit($event)"
      (liveStateChange)="liveStateChange.emit($event)"
    />
  `,
})
export class MultipartUpload {
  readonly options = input.required<UploadOptions>();
  readonly showInlineList = input(true);
  readonly uploaded = output<UploadResult>();
  readonly liveStateChange = output<LiveBatchState>();
}
