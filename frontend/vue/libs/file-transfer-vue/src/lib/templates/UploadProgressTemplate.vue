<script setup lang="ts">
import { layouts } from '../core/layouts';
import type { ActivityEvent } from '../core/layouts';
import type { FileView, Layout } from '../core/model';
import BatchSummary from '../molecules/BatchSummary.vue';
import ActivityFeed from '../organisms/ActivityFeed.vue';
import FileProgressList from '../organisms/FileProgressList.vue';
import FileStageMatrix from '../organisms/FileStageMatrix.vue';
import MobileInbox from '../organisms/MobileInbox.vue';
import ProgressCards from '../organisms/ProgressCards.vue';
import SplitView from '../organisms/SplitView.vue';
import StageBoard from '../organisms/StageBoard.vue';
import SwipeView from '../organisms/SwipeView.vue';

withDefaults(
  defineProps<{
    files: readonly FileView[];
    events?: readonly ActivityEvent[];
    layout: Layout;
    expandedId: string | null;
    showToolbar?: boolean;
    heading?: string;
  }>(),
  {
    events: () => [],
    showToolbar: true,
    heading: '',
  },
);

const emit = defineEmits<{ layoutChange: [layout: Layout]; toggleFile: [id: string] }>();

function choose(event: Event) {
  const picker = event.target as HTMLSelectElement;
  emit('layoutChange', picker.value as Layout);
}
</script>

<template>
  <section class="upload-progress">
    <h2 v-if="heading">{{ heading }}</h2>
    <BatchSummary :files="files" />
    <div class="up-panel">
      <div v-if="showToolbar" class="up-toolbar" role="group" aria-label="Progress layout">
        <button
          v-for="item in layouts"
          :key="item.id"
          type="button"
          :aria-pressed="layout === item.id"
          @click="emit('layoutChange', item.id)"
        >
          {{ item.label }}
        </button>
        <select aria-label="Layout" :value="layout" @change="choose">
          <option v-for="item in layouts" :key="item.id" :value="item.id">
            {{ item.label }}
          </option>
        </select>
      </div>
      <p v-if="!files.length && layout !== 'activity'" class="up-empty">
        No files in this batch yet. Select files above or switch to Simulated Batch.
      </p>
      <FileProgressList
        v-else-if="layout === 'list'"
        :files="files"
        :expanded-id="expandedId"
        @toggle-file="emit('toggleFile', $event)"
      />
      <FileStageMatrix
        v-else-if="layout === 'matrix'"
        :files="files"
        :expanded-id="expandedId"
        @toggle-file="emit('toggleFile', $event)"
      />
      <ProgressCards v-else-if="layout === 'cards'" :files="files" />
      <StageBoard v-else-if="layout === 'board'" :files="files" />
      <SplitView
        v-else-if="layout === 'split'"
        :files="files"
        :expanded-id="expandedId"
        @toggle-file="emit('toggleFile', $event)"
      />
      <MobileInbox v-else-if="layout === 'inbox'" :files="files" />
      <SwipeView
        v-else-if="layout === 'swipe'"
        :files="files"
        :expanded-id="expandedId"
        @toggle-file="emit('toggleFile', $event)"
      />
      <ActivityFeed v-else :files="files" :events="events" />
    </div>
  </section>
</template>
