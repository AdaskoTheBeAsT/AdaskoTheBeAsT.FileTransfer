<script setup lang="ts">
import { shortLabels } from '@upload-progress/core';
import type { FileView } from '@upload-progress/core';

defineProps<{ file: FileView }>();
</script>

<template>
  <ol class="up-rail">
    <li v-for="stage in file.stages" :key="stage.id" :data-tone="stage.tone" :aria-label="stage.title + ' · ' + stage.label">
      {{ shortLabels[stage.id] }}
    </li>
  </ol>
</template>
