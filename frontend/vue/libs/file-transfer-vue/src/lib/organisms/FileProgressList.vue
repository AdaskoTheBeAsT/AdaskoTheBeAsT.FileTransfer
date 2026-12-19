<script setup lang="ts">
import StatusBadge from '../atoms/StatusBadge.vue';
import TransferMeter from '../atoms/TransferMeter.vue';
import type { FileView } from '../core/model';
import FileButton from '../molecules/FileButton.vue';
import FileDetails from './FileDetails.vue';

defineProps<{ files: readonly FileView[]; expandedId: string | null }>();
const emit = defineEmits<{ toggleFile: [id: string] }>();
</script>

<template>
  <div class="up-list-head" aria-hidden="true">
    <span>File</span>
    <span>Current status</span>
    <span>Progress</span>
  </div>
  <ul class="up-list" aria-label="File progress">
    <li v-for="file in files" :key="file.id">
      <div class="up-row" :class="{ 'up-selected': expandedId === file.id }">
        <FileButton
          :file="file"
          :expanded="expandedId === file.id"
          @toggle-file="emit('toggleFile', file.id)"
        />
        <StatusBadge :status="file.status" />
        <div>
          <TransferMeter v-if="file.current?.transfer" :transfer="file.current.transfer" />
          <span v-if="file.current?.detail" class="up-small">{{ file.current.detail }}</span>
        </div>
      </div>
      <FileDetails v-if="expandedId === file.id" :file="file" />
    </li>
  </ul>
</template>
