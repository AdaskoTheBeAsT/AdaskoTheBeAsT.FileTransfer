<script setup lang="ts">
import type { TransferView } from '@upload-progress/core';

defineProps<{ transfer: TransferView }>();
</script>

<template>
  <span class="up-transfer">
    <strong v-if="transfer.percent !== undefined">{{ transfer.percent }}%</strong>
    <progress max="100" :value.attr="transfer.percent" :aria-label="transfer.label" />
    <span v-if="transfer.bytesLabel" class="up-small">{{ transfer.bytesLabel }}</span>
  </span>
</template>
