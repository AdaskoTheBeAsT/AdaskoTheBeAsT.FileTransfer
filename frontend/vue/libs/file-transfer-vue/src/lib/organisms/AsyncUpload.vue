<script setup lang="ts">
import type { LiveBatchState } from '../client/live-snapshot-adapter';
import type {
  AsyncUploadAccepted,
  AsyncUploadOptions,
  UploadJobStatusResult,
  UploadResult,
} from '../client/upload-client';
import AsyncUploadControl from './AsyncUploadControl.vue';

withDefaults(defineProps<{ options: AsyncUploadOptions; showInlineList?: boolean }>(), {
  showInlineList: true,
});
const emit = defineEmits<{
  accepted: [accepted: AsyncUploadAccepted];
  statusChanged: [status: UploadJobStatusResult];
  completed: [result: UploadJobStatusResult | UploadResult];
  liveStateChange: [state: LiveBatchState];
}>();
</script>

<template>
  <AsyncUploadControl
    :options="options"
    :show-inline-list="showInlineList"
    @accepted="emit('accepted', $event)"
    @status-changed="emit('statusChanged', $event)"
    @completed="emit('completed', $event)"
    @live-state-change="emit('liveStateChange', $event)"
  />
</template>
