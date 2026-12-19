<script setup lang="ts">
import { computed, onBeforeUnmount, ref } from 'vue';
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

const props = withDefaults(
  defineProps<{
    options: AsyncUploadOptions;
    showInlineList?: boolean;
  }>(),
  { showInlineList: true },
);

const emit = defineEmits<{
  accepted: [accepted: AsyncUploadAccepted];
  statusChanged: [status: UploadJobStatusResult];
  completed: [result: UploadJobStatusResult | UploadResult];
  liveStateChange: [state: LiveBatchState];
}>();

const files = ref<File[]>([]);
const busy = ref(false);
const progress = ref<UploadProgress | null>(null);
const fileProgress = ref<Partial<Record<number, UploadFileProgress>>>({});
const jobStatus = ref<UploadJobStatusResult | null>(null);
const error = ref('');

const canCancel = computed(
  () => busy.value || (jobStatus.value !== null && !isTerminalJobStatus(jobStatus.value.status)),
);

let active: AbortController | undefined;
let activeJobId: string | undefined;
let liveState: LiveBatchState = { files: [], events: [], nextEventSeq: 1 };

function updateLiveState(next: LiveBatchState) {
  liveState = next;
  emit('liveStateChange', next);
}

function select(event: Event) {
  const selected = Array.from((event.target as HTMLInputElement).files ?? []);
  files.value = selected;
  progress.value = null;
  fileProgress.value = {};
  jobStatus.value = null;
  error.value = '';
  updateLiveState(createLiveBatchState(selected));
}

async function cancel() {
  const jobId = activeJobId;
  active?.abort();
  if (jobId) {
    try {
      const canceled = await cancelUpload(
        formatCancelUrl(jobId, props.options.cancelUrlTemplate),
        props.options.accessToken,
      );
      jobStatus.value = canceled;
      progress.value = { ...initialProgress, stage: 'Canceled' };
      updateLiveState(applyJobStatus(liveState, canceled));
      emit('statusChanged', canceled);
    } catch {
      // Ignore cancel race if the job already reached a terminal state.
    }
  }
}

async function submit(event: Event) {
  event.preventDefault();
  if (active || !files.value.length) return;
  const controller = new AbortController();
  active = controller;
  activeJobId = undefined;
  busy.value = true;
  error.value = '';
  jobStatus.value = null;
  progress.value = initialProgress;
  fileProgress.value = {};
  updateLiveState(applyBatchProgress(createLiveBatchState(files.value), initialProgress));

  const operationId = props.options.operationId ?? generateOperationId();
  const handlers: UploadProgressHandlers = {
    onProgress: (update) => {
      if (update.stage !== 'Completed') {
        progress.value = update;
        updateLiveState(applyBatchProgress(liveState, update));
      }
    },
    onFileProgress: (update) => {
      fileProgress.value = { ...fileProgress.value, [update.fileNumber]: update };
      updateLiveState(applyFileProgress(liveState, update));
    },
    onMimeDetectorProgress: (detectorUpdate) => {
      updateLiveState(applyMimeDetectorProgress(liveState, detectorUpdate));
    },
    onScannerProgress: (scannerUpdate) => {
      updateLiveState(applyScannerProgress(liveState, scannerUpdate));
    },
    onStorageTargetProgress: (targetUpdate) => {
      updateLiveState(applyStorageTargetProgress(liveState, targetUpdate));
    },
  };
  let disconnectProgress: (() => Promise<void>) | undefined;

  try {
    if (props.options.progress) {
      disconnectProgress = await props.options.progress.connect(
        operationId,
        files.value.length,
        handlers,
        controller.signal,
      );
    }

    const response = await uploadAsync(
      { ...props.options, progress: undefined, operationId },
      props.options.mode ?? 'multipart',
      files.value,
      handlers.onProgress,
      controller.signal,
      handlers.onFileProgress,
      handlers.onStorageTargetProgress,
      handlers.onMimeDetectorProgress,
      handlers.onScannerProgress,
    );
    controller.signal.throwIfAborted();

    if (!isAsyncUploadAccepted(response)) {
      progress.value = { ...initialProgress, stage: 'Completed' };
      updateLiveState(applySyncResult(liveState, response));
      emit('completed', response);
      return;
    }

    activeJobId = response.jobId;
    const acceptedProgress: UploadProgress = {
      ...initialProgress,
      stage: uploadStageFromJobStatus(response.status),
    };
    progress.value = acceptedProgress;
    updateLiveState(applyBatchProgress(liveState, acceptedProgress));
    emit('accepted', response);

    const terminal = await pollUploadStatus(response.statusUrl, {
      accessToken: props.options.accessToken,
      intervalMs: props.options.pollIntervalMs,
      signal: controller.signal,
      onStatus: (status) => {
        jobStatus.value = status;
        progress.value = { ...initialProgress, stage: uploadStageFromJobStatus(status.status) };
        updateLiveState(applyJobStatus(liveState, status));
        emit('statusChanged', status);
      },
    });

    activeJobId = undefined;
    if (
      terminal.status === 'Rejected' ||
      terminal.status === 'Failed' ||
      terminal.status === 'Expired'
    ) {
      error.value = terminal.errorMessage || `Upload ${terminal.status.toLowerCase()}.`;
    }
    emit('completed', terminal);
  } catch (failure) {
    if (controller.signal.aborted) {
      progress.value = { ...initialProgress, stage: 'Canceled' };
      updateLiveState(applyUploadFailure(liveState, 'Canceled by user', true));
    } else {
      const message = failure instanceof Error ? failure.message : 'Upload failed.';
      progress.value =
        progress.value?.stage === 'Rejected'
          ? progress.value
          : { ...initialProgress, stage: 'Failed' };
      error.value = message;
      updateLiveState(applyUploadFailure(liveState, message, false));
    }
  } finally {
    await disconnectProgress?.().catch(() => undefined);
    active = undefined;
    activeJobId = undefined;
    busy.value = false;
  }
}

onBeforeUnmount(() => active?.abort());
</script>

<template>
  <form class="upload-control" @submit="submit">
    <label>
      Select files
      <input
        type="file"
        :accept="options.accept"
        :multiple="options.multiple ?? true"
        :disabled="busy"
        @change="select"
      />
    </label>
    <div class="upload-actions">
      <button type="submit" :disabled="busy || !files.length">Upload</button>
      <button type="button" :disabled="!canCancel" @click="cancel">Cancel</button>
    </div>
    <p v-if="progress" role="status">
      {{ progressLabel(progress) }}
      <template v-if="jobStatus">
        · Job {{ jobStatus.jobId.slice(0, 8) }} ({{ jobStatus.status }})
      </template>
      <template v-if="progress.percentage !== null"> · {{ progress.percentage }}%</template>
      <template v-else-if="progress.stage === 'Receiving' && progress.bytes !== null">
        · {{ progress.bytes.toLocaleString() }} bytes
      </template>
    </p>
    <progress
      v-if="
        progress &&
        (progress.stage === 'Receiving' ||
          progress.stage === 'Storing' ||
          progress.stage === 'Promoting')
      "
      :aria-label="progressLabel(progress)"
      max="100"
      :value.attr="progress.percentage ?? undefined"
    />
    <ul v-if="showInlineList && files.length" class="upload-file-list" aria-label="Selected files">
      <li v-for="(file, index) in files" :key="index">
        <span class="upload-file-name">{{ file.name }}</span>
        <span>
          {{ fileProgressView(fileProgress[index + 1], progress?.stage).label }}
          <template v-if="fileProgressView(fileProgress[index + 1], progress?.stage).percentage !== null">
            · {{ fileProgressView(fileProgress[index + 1], progress?.stage).percentage }}%
          </template>
          <template v-if="jobStatus?.files[index]?.verdict">
            · {{ jobStatus.files[index].verdict }}
            <template v-if="jobStatus.files[index].scannerDetail">
              ({{ jobStatus.files[index].scannerDetail }})
            </template>
          </template>
        </span>
      </li>
    </ul>
    <p v-if="error" role="alert">{{ error }}</p>
  </form>
</template>
