<script setup lang="ts">
import { ref } from 'vue';
import type { FileView } from '@upload-progress/core';
import FileDialog from './FileDialog.vue';
import FileTile from './FileTile.vue';

defineProps<{ files: readonly FileView[] }>();
const sheet = ref<InstanceType<typeof FileDialog>>();
</script>

<template>
  <div class="up-cards">
    <FileTile @open-file="sheet?.show($event)" v-for="file in files" :key="file.id" :file="file" rail />
  </div>
  <FileDialog ref="sheet" :files="files" />
</template>
