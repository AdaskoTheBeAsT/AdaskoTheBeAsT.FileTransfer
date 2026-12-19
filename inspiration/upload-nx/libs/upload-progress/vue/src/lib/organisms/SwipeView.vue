<script setup lang="ts">
import { computed } from 'vue';
import { selectedIndex, swipeDirection } from '@upload-progress/core';
import type { FileView } from '@upload-progress/core';
import FileSummary from '../molecules/FileSummary.vue';
import FileDetails from './FileDetails.vue';

const props = defineProps<{ files: readonly FileView[]; expandedId: string | null }>();
const emit = defineEmits<{ toggleFile: [id: string] }>();
const index = computed(() => selectedIndex(props.files, props.expandedId));
const file = computed(() => props.files[index.value]);
let start: Touch | undefined;

function move(direction: number) {
  const count = props.files.length;
  if (direction && count > 1) emit('toggleFile', props.files[(index.value + direction + count) % count].id);
}

function startTouch(event: TouchEvent) {
  start = event.touches.length === 1 ? event.touches[0] : undefined;
}

function endTouch(event: TouchEvent) {
  move(swipeDirection(start, event.changedTouches[0]));
  start = undefined;
}
</script>

<template>
  <div v-if="file" class="up-swipe">
    <nav aria-label="Browse files">
      <button type="button" :disabled="files.length < 2" @click="move(-1)">‹ Previous</button>
      <span>{{ index + 1 }} of {{ files.length }}</span>
      <button type="button" :disabled="files.length < 2" @click="move(1)">Next ›</button>
    </nav>
    <div class="up-touch" @touchstart="startTouch" @touchend="endTouch">
      <FileSummary :file="file" />
      <FileDetails :file="file" />
    </div>
  </div>
</template>
