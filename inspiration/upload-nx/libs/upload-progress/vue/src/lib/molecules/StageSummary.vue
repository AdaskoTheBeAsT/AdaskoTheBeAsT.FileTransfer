<script setup lang="ts">
import type { StageView } from '@upload-progress/core';
import StatusBadge from '../atoms/StatusBadge.vue';
import TransferMeter from '../atoms/TransferMeter.vue';

defineProps<{ stage: StageView }>();
</script>

<template>
  <StatusBadge :status="stage" />
  <span v-if="stage.detail" class="up-small">{{ stage.detail }}</span>
  <TransferMeter v-if="stage.transfer" :transfer="stage.transfer" />
</template>
