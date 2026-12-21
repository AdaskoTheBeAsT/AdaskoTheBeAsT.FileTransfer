<script setup lang="ts">
import type { FileView } from '../core/model';
import FileSummary from '../molecules/FileSummary.vue';
import StageRail from '../molecules/StageRail.vue';

defineProps<{ file: FileView; rail?: boolean }>();
const emit = defineEmits<{ openFile: [id: string] }>();
</script>

<template>
  <div class="up-tile">
    <StageRail v-if="rail" :file="file" />
    <button
      class="up-open"
      type="button"
      aria-haspopup="dialog"
      @click="emit('openFile', file.id)"
    >
      <FileSummary :file="file" />
      <span aria-hidden="true">›</span>
    </button>
  </div>
</template>
