<script setup lang="ts">
import { computed, ref } from 'vue';
import { filterFiles, filters } from '@upload-progress/core';
import type { FileView, InboxFilter } from '@upload-progress/core';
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
      <button v-for="item in filters" :key="item" type="button" :aria-pressed="filter === item" @click="filter = item">
        {{ item }} {{ filterFiles(files, item).length }}
      </button>
    </div>
    <FileTile @open-file="sheet?.show($event)" v-for="file in visible" :key="file.id" :file="file" />
    <p v-if="!visible.length" class="up-empty">No files in this group.</p>
  </div>
  <FileDialog ref="sheet" :files="files" />
</template>
