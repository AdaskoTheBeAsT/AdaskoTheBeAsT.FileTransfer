<script setup lang="ts">
import { computed, ref, watch } from 'vue';
import type { FileView } from '../core/model';
import FileDetails from './FileDetails.vue';

const props = defineProps<{ files: readonly FileView[] }>();
const dialog = ref<HTMLDialogElement>();
const fileId = ref<string | null>(null);
const file = computed(() => props.files.find((item) => item.id === fileId.value));

watch(
  () => Boolean(file.value),
  (visible) => {
    const el = dialog.value;
    if (!el) return;
    if (visible) {
      if (!el.open && typeof el.showModal === 'function') {
        el.showModal();
      }
    } else if (el.open && typeof el.close === 'function') {
      el.close();
    }
  },
  { flush: 'post' },
);

function show(id: string) {
  fileId.value = id;
}

function close() {
  if (dialog.value && typeof dialog.value.close === 'function') {
    dialog.value.close();
  }
  fileId.value = null;
}

defineExpose({ show });
</script>

<template>
  <dialog ref="dialog" class="up-sheet" :aria-label="file?.name" @close="fileId = null">
    <button class="up-close" type="button" @click="close">Close</button>
    <FileDetails v-if="file" :file="file" />
  </dialog>
</template>
