<script setup lang="ts">
import { computed, ref } from 'vue';
import { toFileViews } from '@upload-progress/core';
import type { Layout, UploadFile } from '@upload-progress/core';
import UploadProgressTemplate from '../templates/UploadProgressTemplate.vue';

const props = withDefaults(defineProps<{ files: readonly UploadFile[]; initialLayout?: Layout }>(), { initialLayout: 'list' });
const layout = ref(props.initialLayout);
const expandedId = ref<string | null>(null);
const views = computed(() => toFileViews(props.files));

function toggleFile(id: string) {
  expandedId.value = expandedId.value === id ? null : id;
}
</script>

<template>
  <UploadProgressTemplate
    :files="views"
    :layout="layout"
    :expanded-id="expandedId"
    @layout-change="layout = $event"
    @toggle-file="toggleFile"
  />
</template>
