<script setup lang="ts">
import { computed, ref, watch } from 'vue';
import type { FileView } from '@upload-progress/core';
import FileDetails from './FileDetails.vue';

const props = defineProps<{ files: readonly FileView[] }>();
const dialog = ref<HTMLDialogElement>();
const fileId = ref<string | null>(null);
const file = computed(() => props.files.find(item => item.id === fileId.value));

watch(() => Boolean(file.value), visible => {
  if (visible) dialog.value?.showModal();
  else dialog.value?.close();
}, { flush: 'post' });

function show(id: string) {
  fileId.value = id;
}

defineExpose({ show });
</script>

<template>
  <dialog ref="dialog" class="up-sheet" :aria-label="file?.name" @close="fileId = null">
    <button class="up-close" type="button" @click="dialog?.close()">Close</button>
    <FileDetails v-if="file" :file="file" />
  </dialog>
</template>
