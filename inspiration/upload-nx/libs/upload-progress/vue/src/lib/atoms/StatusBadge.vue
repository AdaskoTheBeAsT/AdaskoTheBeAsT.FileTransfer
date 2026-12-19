<script setup lang="ts">
import type { StatusLabel } from '@upload-progress/core';

defineProps<{ status: StatusLabel }>();
const icons = { neutral: '○', active: '◌', success: '✓', danger: '×', warning: '!' };
</script>

<template>
  <span :class="['up-status', 'up-' + status.tone]">
    <span aria-hidden="true">{{ icons[status.tone] }}</span>{{ status.label }}
  </span>
</template>
