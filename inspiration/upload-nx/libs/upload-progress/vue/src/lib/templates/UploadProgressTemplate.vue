<script setup lang="ts">
import { layouts } from '@upload-progress/core';
import type { FileView, Layout } from '@upload-progress/core';
import BatchSummary from '../molecules/BatchSummary.vue';
import FileProgressList from '../organisms/FileProgressList.vue';
import FileStageMatrix from '../organisms/FileStageMatrix.vue';
import ProgressCards from '../organisms/ProgressCards.vue';
import StageBoard from '../organisms/StageBoard.vue';
import SplitView from '../organisms/SplitView.vue';
import MobileInbox from '../organisms/MobileInbox.vue';
import SwipeView from '../organisms/SwipeView.vue';

defineProps<{ files: readonly FileView[]; layout: Layout; expandedId: string | null }>();
const emit = defineEmits<{ layoutChange: [layout: Layout]; toggleFile: [id: string] }>();

function choose(event: Event) {
  const picker = event.target as HTMLSelectElement;
  emit('layoutChange', picker.value as Layout);
}
</script>

<template>
  <section class="upload-progress">
    <h1>File upload progress</h1>
    <BatchSummary :files="files" />
    <div class="up-panel">
      <div class="up-toolbar" role="group" aria-label="Progress layout">
        <button v-for="item in layouts" :key="item.id" type="button" :aria-pressed="layout === item.id"
          @click="emit('layoutChange', item.id)">{{ item.label }}</button>
        <select aria-label="Layout" :value="layout" @change="choose">
          <option v-for="item in layouts" :key="item.id" :value="item.id">{{ item.label }}</option>
        </select>
      </div>
      <p v-if="!files.length" class="up-empty">No files in this batch.</p>
      <FileProgressList v-else-if="layout === 'list'" :files="files" :expanded-id="expandedId" @toggle-file="emit('toggleFile', $event)" />
      <FileStageMatrix v-else-if="layout === 'matrix'" :files="files" :expanded-id="expandedId" @toggle-file="emit('toggleFile', $event)" />
      <ProgressCards v-else-if="layout === 'cards'" :files="files" />
      <StageBoard v-else-if="layout === 'board'" :files="files" />
      <SplitView v-else-if="layout === 'split'" :files="files" :expanded-id="expandedId" @toggle-file="emit('toggleFile', $event)" />
      <MobileInbox v-else-if="layout === 'inbox'" :files="files" />
      <SwipeView v-else :files="files" :expanded-id="expandedId" @toggle-file="emit('toggleFile', $event)" />
    </div>
  </section>
</template>
