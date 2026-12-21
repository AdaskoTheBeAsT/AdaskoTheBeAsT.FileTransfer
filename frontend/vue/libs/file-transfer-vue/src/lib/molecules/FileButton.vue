<script setup lang="ts">
import type { FileView } from '../core/model';

defineProps<{ file: FileView; expanded: boolean }>();
const emit = defineEmits<{ toggleFile: [] }>();
</script>

<template>
  <button
    type="button"
    class="up-file-button"
    :aria-expanded="expanded"
    @click="emit('toggleFile')"
  >
    <span aria-hidden="true">{{ expanded ? '⌄' : '›' }}</span>
    <span>{{ file.name }}<span class="up-small">{{ file.size }}</span></span>
  </button>
</template>
