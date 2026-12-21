<script setup lang="ts">
import type { LiveBatchState } from '../client/live-snapshot-adapter';
import type { UploadOptions, UploadResult } from '../client/upload-client';
import UploadControl from './UploadControl.vue';

withDefaults(defineProps<{ options: UploadOptions; showInlineList?: boolean }>(), {
  showInlineList: true,
});
const emit = defineEmits<{
  uploaded: [result: UploadResult];
  liveStateChange: [state: LiveBatchState];
}>();
</script>

<template>
  <UploadControl
    mode="multipart"
    :options="options"
    :show-inline-list="showInlineList"
    @uploaded="emit('uploaded', $event)"
    @live-state-change="emit('liveStateChange', $event)"
  />
</template>
