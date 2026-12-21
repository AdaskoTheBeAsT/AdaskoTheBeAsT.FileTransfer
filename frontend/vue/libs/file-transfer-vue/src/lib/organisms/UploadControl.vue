<script setup lang="ts">
import { onBeforeUnmount, ref } from 'vue';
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

const props = withDefaults(
  defineProps<{
    mode: UploadMode;
    options: UploadOptions;
    showInlineList?: boolean;
  }>(),
  { showInlineList: true },
);

const emit = defineEmits<{
  uploaded: [result: UploadResult];
  liveStateChange: [state: LiveBatchState];
}>();

const files = ref<File[]>([]);
const busy = ref(false);
const progress = ref<UploadProgress | null>(null);
const fileProgress = ref<Partial<Record<number, UploadFileProgress>>>({});
const error = ref('');

let active: AbortController | undefined;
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
  error.value = '';
  updateLiveState(createLiveBatchState(selected));
}

function cancel() {
  active?.abort();
}

async function submit(event: Event) {
  event.preventDefault();
  if (active || !files.value.length) return;

  const controller = new AbortController();
  active = controller;
  busy.value = true;
  error.value = '';
  progress.value = initialProgress;
  fileProgress.value = {};
  updateLiveState(applyBatchProgress(createLiveBatchState(files.value), initialProgress));

  try {
    const result = await upload(
      props.options,
      props.mode,
      files.value,
      (update) => {
        if (update.stage !== 'Completed') {
          progress.value = update;
          updateLiveState(applyBatchProgress(liveState, update));
        }
      },
      controller.signal,
      (update) => {
        fileProgress.value = { ...fileProgress.value, [update.fileNumber]: update };
        updateLiveState(applyFileProgress(liveState, update));
      },
      (targetUpdate) => {
        updateLiveState(applyStorageTargetProgress(liveState, targetUpdate));
      },
      (detectorUpdate) => {
        updateLiveState(applyMimeDetectorProgress(liveState, detectorUpdate));
      },
      (scannerUpdate) => {
        updateLiveState(applyScannerProgress(liveState, scannerUpdate));
      },
    );
    controller.signal.throwIfAborted();
    progress.value = { ...initialProgress, stage: 'Completed' };
    updateLiveState(applySyncResult(liveState, result));
    emit('uploaded', result);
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
    active = undefined;
    busy.value = false;
  }
}

onBeforeUnmount(cancel);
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
      <button type="button" :disabled="!busy" @click="cancel">Cancel</button>
    </div>
    <p v-if="progress" role="status">
      {{ progressLabel(progress) }}
      <template v-if="progress.percentage !== null"> · {{ progress.percentage }}%</template>
      <template v-else-if="progress.stage === 'Receiving' && progress.bytes !== null">
        · {{ progress.bytes.toLocaleString() }} bytes
      </template>
    </p>
    <progress
      v-if="progress && (progress.stage === 'Receiving' || progress.stage === 'Storing')"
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
        </span>
        <progress
          v-if="fileProgressView(fileProgress[index + 1], progress?.stage).showProgress"
          :aria-label="fileProgressView(fileProgress[index + 1], progress?.stage).label + ' file ' + (index + 1) + ': ' + file.name"
          max="100"
          :value.attr="fileProgressView(fileProgress[index + 1], progress?.stage).percentage ?? undefined"
        />
      </li>
    </ul>
    <p v-if="error" role="alert">{{ error }}</p>
  </form>
</template>
