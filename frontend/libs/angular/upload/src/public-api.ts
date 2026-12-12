import { Component, DestroyRef, computed, inject, input, output, signal } from '@angular/core';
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

export interface AsyncUploadOptions extends UploadOptions {
  mode?: UploadMode;
  cancelUrlTemplate?: string;
  pollIntervalMs?: number;
}

@Component({
  selector: 'adasko-upload-control',
  template: `
    <form class="upload-control" (submit)="submit($event)">
      <label>Files <input type="file" [attr.accept]="options().accept" [multiple]="options().multiple ?? true"
        [disabled]="busy()" (change)="select($event)"></label>
      <div class="upload-actions">
        <button type="submit" [disabled]="busy() || !files().length">Upload</button>
        <button type="button" [disabled]="!busy()" (click)="cancel()">Cancel</button>
      </div>
      <p role="status">@if (progress(); as update) {
        {{ label(update) }}
        @if (update.percentage !== null) { · {{ update.percentage }}% }
        @else if (update.stage === 'Receiving' && update.bytes !== null) { · {{ update.bytes.toLocaleString() }} bytes }
      }</p>
      @if (progress(); as update) {
        @if (update.stage === 'Receiving' || update.stage === 'Storing') {
          <progress [attr.aria-label]="label(update)" max="100" [attr.value]="update.percentage"></progress>
        }
      }
      @if (files().length) {
        <ul class="upload-file-list" aria-label="Selected files">
          @for (file of files(); track $index) {
            @let row = fileView(fileProgress()[$index + 1], progress()?.stage);
            <li>
              <span class="upload-file-name">{{ file.name }}</span>
              <span>{{ row.label }}@if (row.percentage !== null) { · {{ row.percentage }}% }</span>
              @if (row.showProgress) {
                <progress [attr.aria-label]="row.label + ' file ' + ($index + 1) + ': ' + file.name"
                  max="100" [attr.value]="row.percentage"></progress>
              }
            </li>
          }
        </ul>
      }
      @if (error()) { <p role="alert">{{ error() }}</p> }
    </form>
  `,
})
class UploadControl {
  readonly mode = input.required<UploadMode>();
  readonly options = input.required<UploadOptions>();
  readonly uploaded = output<UploadResult>();
  protected readonly files = signal<File[]>([]);
  protected readonly busy = signal(false);
  protected readonly progress = signal<UploadProgress | null>(null);
  protected readonly fileProgress = signal<Partial<Record<number, UploadFileProgress>>>({});
  protected readonly error = signal('');
  protected readonly label = progressLabel;
  protected readonly fileView = fileProgressView;
  private active?: AbortController;

  constructor() {
    inject(DestroyRef).onDestroy(() => this.cancel());
  }

  protected select(event: Event) {
    this.files.set(Array.from((event.target as HTMLInputElement).files ?? []));
    this.progress.set(null);
    this.fileProgress.set({});
    this.error.set('');
  }

  protected cancel() { this.active?.abort(); }

  protected async submit(event: Event) {
    event.preventDefault();
    if (this.active || !this.files().length) return;
    const controller = new AbortController();
    this.active = controller;
    this.busy.set(true);
    this.error.set('');
    this.progress.set(initialProgress);
    this.fileProgress.set({});
    try {
      const result = await upload(this.options(), this.mode(), this.files(), update => {
        if (update.stage !== 'Completed') this.progress.set(update);
      }, controller.signal, update => {
        this.fileProgress.update(current => ({ ...current, [update.fileNumber]: update }));
      });
      controller.signal.throwIfAborted();
      this.progress.set({ ...initialProgress, stage: 'Completed' });
      this.uploaded.emit(result);
    } catch (failure) {
      if (controller.signal.aborted) {
        this.progress.set({ ...initialProgress, stage: 'Canceled' });
      } else {
        this.progress.update(current => current?.stage === 'Rejected' ? current : { ...initialProgress, stage: 'Failed' });
        this.error.set(failure instanceof Error ? failure.message : 'Upload failed.');
      }
    } finally {
      this.active = undefined;
      this.busy.set(false);
    }
  }
}

@Component({
  selector: 'adasko-async-upload-control',
  template: `
    <form class="upload-control" (submit)="submit($event)">
      <label>Files <input type="file" [attr.accept]="options().accept" [multiple]="options().multiple ?? true"
        [disabled]="busy()" (change)="select($event)"></label>
      <div class="upload-actions">
        <button type="submit" [disabled]="busy() || !files().length">Upload</button>
        <button type="button" [disabled]="!canCancel()" (click)="cancel()">Cancel</button>
      </div>
      <p role="status">@if (progress(); as update) {
        {{ label(update) }}
        @if (jobStatus(); as status) { · Job {{ status.jobId.slice(0, 8) }} ({{ status.status }}) }
        @if (update.percentage !== null) { · {{ update.percentage }}% }
        @else if (update.stage === 'Receiving' && update.bytes !== null) { · {{ update.bytes.toLocaleString() }} bytes }
      }</p>
      @if (progress(); as update) {
        @if (update.stage === 'Receiving' || update.stage === 'Storing' || update.stage === 'Promoting') {
          <progress [attr.aria-label]="label(update)" max="100" [attr.value]="update.percentage"></progress>
        }
      }
      @if (files().length) {
        <ul class="upload-file-list" aria-label="Selected files">
          @for (file of files(); track $index) {
            @let row = fileView(fileProgress()[$index + 1], progress()?.stage);
            @let serverFile = jobStatus()?.files?.[$index];
            <li>
              <span class="upload-file-name">{{ file.name }}</span>
              <span>
                {{ row.label }}@if (row.percentage !== null) { · {{ row.percentage }}% }
                @if (serverFile?.verdict; as verdict) {
                  · {{ verdict }}@if (serverFile?.scannerDetail; as detail) { ({{ detail }}) }
                }
              </span>
              @if (row.showProgress) {
                <progress [attr.aria-label]="row.label + ' file ' + ($index + 1) + ': ' + file.name"
                  max="100" [attr.value]="row.percentage"></progress>
              }
            </li>
          }
        </ul>
      }
      @if (error()) { <p role="alert">{{ error() }}</p> }
    </form>
  `,
})
class AsyncUploadControl {
  readonly options = input.required<AsyncUploadOptions>();
  readonly accepted = output<AsyncUploadAccepted>();
  readonly statusChanged = output<UploadJobStatusResult>();
  readonly completed = output<UploadJobStatusResult | UploadResult>();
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

  constructor() {
    inject(DestroyRef).onDestroy(() => this.active?.abort());
  }

  protected select(event: Event) {
    this.files.set(Array.from((event.target as HTMLInputElement).files ?? []));
    this.progress.set(null);
    this.fileProgress.set({});
    this.jobStatus.set(null);
    this.error.set('');
  }

  protected async cancel() {
    const jobId = this.activeJobId;
    this.active?.abort();
    if (jobId) {
      try {
        const opts = this.options();
        const canceled = await cancelUpload(formatCancelUrl(jobId, opts.cancelUrlTemplate), opts.accessToken);
        this.jobStatus.set(canceled);
        this.progress.set({ ...initialProgress, stage: 'Canceled' });
        this.statusChanged.emit(canceled);
      } catch {
        // Ignore cancel race if the job already reached a terminal state.
      }
    }
  }

  protected async submit(event: Event) {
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
    try {
      const response = await uploadAsync(opts, opts.mode ?? 'multipart', this.files(), update => {
        if (update.stage !== 'Completed') this.progress.set(update);
      }, controller.signal, update => {
        this.fileProgress.update(current => ({ ...current, [update.fileNumber]: update }));
      });
      controller.signal.throwIfAborted();

      if (!isAsyncUploadAccepted(response)) {
        this.progress.set({ ...initialProgress, stage: 'Completed' });
        this.completed.emit(response);
        return;
      }

      this.activeJobId = response.jobId;
      this.progress.set({ ...initialProgress, stage: uploadStageFromJobStatus(response.status) });
      this.accepted.emit(response);

      const terminal = await pollUploadStatus(response.statusUrl, {
        accessToken: opts.accessToken,
        intervalMs: opts.pollIntervalMs,
        signal: controller.signal,
        onStatus: status => {
          this.jobStatus.set(status);
          this.progress.set({ ...initialProgress, stage: uploadStageFromJobStatus(status.status) });
          this.statusChanged.emit(status);
        },
      });

      this.activeJobId = undefined;
      if (terminal.status === 'Rejected' || terminal.status === 'Failed' || terminal.status === 'Expired') {
        this.error.set(terminal.errorMessage || `Upload ${terminal.status.toLowerCase()}.`);
      }
      this.completed.emit(terminal);
    } catch (failure) {
      if (controller.signal.aborted) {
        this.progress.set({ ...initialProgress, stage: 'Canceled' });
      } else {
        this.progress.update(current => current?.stage === 'Rejected' ? current : { ...initialProgress, stage: 'Failed' });
        this.error.set(failure instanceof Error ? failure.message : 'Upload failed.');
      }
    } finally {
      this.active = undefined;
      this.activeJobId = undefined;
      this.busy.set(false);
    }
  }
}

@Component({
  selector: 'adasko-buffered-upload',
  imports: [UploadControl],
  template: `<adasko-upload-control mode="buffered" [options]="options()" (uploaded)="uploaded.emit($event)" />`,
})
export class BufferedUpload {
  readonly options = input.required<UploadOptions>();
  readonly uploaded = output<UploadResult>();
}

@Component({
  selector: 'adasko-multipart-upload',
  imports: [UploadControl],
  template: `<adasko-upload-control mode="multipart" [options]="options()" (uploaded)="uploaded.emit($event)" />`,
})
export class MultipartUpload {
  readonly options = input.required<UploadOptions>();
  readonly uploaded = output<UploadResult>();
}

@Component({
  selector: 'adasko-async-upload',
  imports: [AsyncUploadControl],
  template: `<adasko-async-upload-control [options]="options()"
    (accepted)="accepted.emit($event)"
    (statusChanged)="statusChanged.emit($event)"
    (completed)="completed.emit($event)" />`,
})
export class AsyncUpload {
  readonly options = input.required<AsyncUploadOptions>();
  readonly accepted = output<AsyncUploadAccepted>();
  readonly statusChanged = output<UploadJobStatusResult>();
  readonly completed = output<UploadJobStatusResult | UploadResult>();
}

@Component({
  selector: 'adasko-hybrid-upload',
  imports: [AsyncUploadControl],
  template: `<adasko-async-upload-control [options]="options()"
    (accepted)="accepted.emit($event)"
    (statusChanged)="statusChanged.emit($event)"
    (completed)="completed.emit($event)" />`,
})
export class HybridUpload {
  readonly options = input.required<AsyncUploadOptions>();
  readonly accepted = output<AsyncUploadAccepted>();
  readonly statusChanged = output<UploadJobStatusResult>();
  readonly completed = output<UploadJobStatusResult | UploadResult>();
}
