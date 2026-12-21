<script setup lang="ts">
import { computed } from 'vue';
import { selectedIndex } from '../core/layouts';
import type { FileView } from '../core/model';
import FileSummary from '../molecules/FileSummary.vue';
import FileDetails from './FileDetails.vue';

const props = defineProps<{ files: readonly FileView[]; expandedId: string | null }>();
const emit = defineEmits<{ toggleFile: [id: string] }>();
const selected = computed(() => props.files[selectedIndex(props.files, props.expandedId)]);
</script>

<template>
  <div v-if="selected" class="up-split">
    <div class="up-choices">
      <button
        v-for="file in files"
        :key="file.id"
        type="button"
        :aria-pressed="file.id === selected.id"
        @click="file.id !== selected.id && emit('toggleFile', file.id)"
      >
        <FileSummary :file="file" />
      </button>
    </div>
    <FileDetails :file="selected" />
  </div>
</template>
