<script setup lang="ts">
import { computed } from 'vue';
import type { FileView } from '../core/model';
import { batchMetrics } from '../core/presentation';

const props = defineProps<{ files: readonly FileView[] }>();
const metrics = computed(() => batchMetrics(props.files));
</script>

<template>
  <dl class="up-metrics" aria-label="Batch summary">
    <div v-for="metric in metrics" :key="metric.label" class="up-metric">
      <dt>{{ metric.label }}</dt>
      <dd>{{ metric.value }}</dd>
    </div>
  </dl>
</template>
