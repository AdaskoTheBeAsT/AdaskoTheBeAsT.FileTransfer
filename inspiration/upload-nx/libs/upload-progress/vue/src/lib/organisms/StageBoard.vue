<script setup lang="ts">
import { computed, ref } from 'vue';
import { groupFiles } from '@upload-progress/core';
import type { FileView } from '@upload-progress/core';
import FileDialog from './FileDialog.vue';
import FileTile from './FileTile.vue';

const props = defineProps<{ files: readonly FileView[] }>();
const lanes = computed(() => groupFiles(props.files));
const sheet = ref<InstanceType<typeof FileDialog>>();
</script>

<template>
  <div class="up-board">
    <section v-for="lane in lanes" :key="lane.id" class="up-lane" :data-lane="lane.id">
      <h2>{{ lane.label }} <small>{{ lane.files.length }}</small></h2>
      <FileTile @open-file="sheet?.show($event)" v-for="file in lane.files" :key="file.id" :file="file" />
    </section>
  </div>
  <FileDialog ref="sheet" :files="files" />
</template>
