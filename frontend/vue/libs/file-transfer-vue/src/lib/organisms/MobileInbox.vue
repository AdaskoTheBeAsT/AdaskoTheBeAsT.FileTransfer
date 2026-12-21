<script setup lang="ts">
import { computed, ref } from 'vue';
import { filterFiles, filters } from '../core/layouts';
import type { InboxFilter } from '../core/layouts';
import type { FileView } from '../core/model';
import FileDialog from './FileDialog.vue';
import FileTile from './FileTile.vue';

const props = defineProps<{ files: readonly FileView[] }>();
const filter = ref<InboxFilter>('All');
const visible = computed(() => filterFiles(props.files, filter.value));
const sheet = ref<InstanceType<typeof FileDialog>>();
</script>

<template>
  <div class="up-inbox">
    <div class="up-filters" role="group" aria-label="Filter files">
      <button
        v-for="item in filters"
        :key="item"
        type="button"
        :aria-pressed="filter === item"
        @click="filter = item"
      >
        {{ item }} {{ filterFiles(files, item).length }}
      </button>
    </div>
    <FileTile
      v-for="file in visible"
      :key="file.id"
      :file="file"
      @open-file="sheet?.show($event)"
    />
    <p v-if="!visible.length" class="up-empty">No files in this group.</p>
  </div>
  <FileDialog ref="sheet" :files="files" />
</template>
