<script setup lang="ts">
import { computed, ref, watch } from 'vue';
import type { ActivityEvent } from '../core/layouts';
import type { Layout, UploadFile } from '../core/model';
import { toFileViews } from '../core/presentation';
import UploadProgressTemplate from '../templates/UploadProgressTemplate.vue';

const props = withDefaults(
  defineProps<{
    files: readonly UploadFile[];
    events?: readonly ActivityEvent[];
    initialLayout?: Layout;
    showToolbar?: boolean;
    heading?: string;
  }>(),
  {
    events: () => [],
    initialLayout: 'list',
    showToolbar: true,
    heading: '',
  },
);

const layout = ref<Layout>(props.initialLayout);
const expandedId = ref<string | null>(null);
const views = computed(() => toFileViews(props.files));

watch(
  () => props.initialLayout,
  (next) => {
    layout.value = next;
  },
);

function toggleFile(id: string) {
  expandedId.value = expandedId.value === id ? null : id;
}
</script>

<template>
  <UploadProgressTemplate
    :files="views"
    :events="events"
    :layout="layout"
    :expanded-id="expandedId"
    :show-toolbar="showToolbar"
    :heading="heading"
    @layout-change="layout = $event"
    @toggle-file="toggleFile"
  />
</template>
