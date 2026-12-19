<script setup lang="ts">
import { computed } from 'vue';
import StatusBadge from '../atoms/StatusBadge.vue';
import { stages } from '../core/model';
import type { FileView } from '../core/model';
import FileButton from '../molecules/FileButton.vue';
import StageSummary from '../molecules/StageSummary.vue';
import FileDetails from './FileDetails.vue';

const props = defineProps<{ files: readonly FileView[]; expandedId: string | null }>();
const emit = defineEmits<{ toggleFile: [id: string] }>();
const expandedFile = computed(() => props.files.find((file) => file.id === props.expandedId));
</script>

<template>
  <div class="up-scroll" tabindex="0" role="region" aria-label="File stage matrix">
    <table class="up-matrix">
      <thead>
        <tr>
          <th scope="col">File</th>
          <th v-for="stage in stages" :key="stage.id" scope="col">{{ stage.label }}</th>
          <th scope="col">Outcome</th>
        </tr>
      </thead>
      <tbody>
        <tr v-for="file in files" :key="file.id" :class="{ 'up-selected': file.id === expandedId }">
          <th scope="row">
            <FileButton
              :file="file"
              :expanded="file.id === expandedId"
              @toggle-file="emit('toggleFile', file.id)"
            />
          </th>
          <td v-for="stage in file.stages" :key="stage.id">
            <StageSummary :stage="stage" />
          </td>
          <td><StatusBadge :status="file.outcome" /></td>
        </tr>
      </tbody>
    </table>
  </div>
  <FileDetails v-if="expandedFile" :file="expandedFile" />
</template>
