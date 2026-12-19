<script setup lang="ts">
import { ref } from 'vue';
import type { FileView } from '../core/model';
import FileDialog from './FileDialog.vue';
import FileTile from './FileTile.vue';

defineProps<{ files: readonly FileView[] }>();
const sheet = ref<InstanceType<typeof FileDialog>>();
</script>

<template>
  <div class="up-cards">
    <FileTile
      v-for="file in files"
      :key="file.id"
      :file="file"
      rail
      @open-file="sheet?.show($event)"
    />
  </div>
  <FileDialog ref="sheet" :files="files" />
</template>
