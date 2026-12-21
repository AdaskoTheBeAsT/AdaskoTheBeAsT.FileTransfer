<script setup lang="ts">
import StatusBadge from '../atoms/StatusBadge.vue';
import TransferMeter from '../atoms/TransferMeter.vue';
import type { FileView } from '../core/model';

defineProps<{ file: FileView }>();
</script>

<template>
  <span class="up-file-summary">
    <span class="up-identity">
      <strong>{{ file.name }}</strong>
      <small>{{ file.size }}</small>
    </span>
    <StatusBadge :status="file.status" />
    <span v-if="file.current?.detail" class="up-small">{{ file.current.detail }}</span>
    <TransferMeter v-if="file.current?.transfer" :transfer="file.current.transfer" />
  </span>
</template>
