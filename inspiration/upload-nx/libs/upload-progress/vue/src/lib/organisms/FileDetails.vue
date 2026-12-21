<script setup lang="ts">
import type { FileView } from '@upload-progress/core';
import StatusBadge from '../atoms/StatusBadge.vue';
import StageSummary from '../molecules/StageSummary.vue';

defineProps<{ file: FileView }>();
</script>

<template>
  <section class="up-inspector" :aria-label="'Stages for ' + file.name">
    <h2>{{ file.name }} · Stage details</h2>
    <ol class="up-steps">
      <li v-for="stage in file.stages" :key="stage.id" class="up-step">
        <strong>{{ stage.title }}</strong>
        <StageSummary :stage="stage" />
        <ul v-if="stage.checks.length" class="up-checks">
          <li v-for="check in stage.checks" :key="check.id">
            <strong>{{ check.name }}</strong>
            <StatusBadge :status="check" />
            <span v-if="check.detail" class="up-small">{{ check.detail }}</span>
          </li>
        </ul>
      </li>
    </ol>
  </section>
</template>
