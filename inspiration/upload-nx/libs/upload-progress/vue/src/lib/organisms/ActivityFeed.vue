<script setup lang="ts">
import { computed, ref } from 'vue';
import type { ActivityEvent, FileView } from '@upload-progress/core';
import FileDialog from './FileDialog.vue';
import FileTile from './FileTile.vue';

const props = defineProps<{ files: readonly FileView[]; events: readonly ActivityEvent[] }>();
const transfers = computed(() => props.files.filter(file => file.current?.transfer));
const sheet = ref<InstanceType<typeof FileDialog>>();
</script>

<template>
  <section class="up-feed">
    <h2>Live transfers</h2>
    <FileTile @open-file="sheet?.show($event)" v-for="file in transfers" :key="file.id" :file="file" />
    <h2>Activity</h2>
    <ol>
      <li v-for="event in events" :key="event.id">
        <time>{{ event.time }}</time> <strong>{{ event.fileName }}</strong> · {{ event.message }}
      </li>
    </ol>
  </section>
  <FileDialog ref="sheet" :files="files" />
</template>
