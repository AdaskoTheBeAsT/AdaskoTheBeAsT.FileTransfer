<script setup lang="ts">
import { computed, ref } from 'vue';
import type { ActivityEvent } from '../core/layouts';
import type { FileView } from '../core/model';
import FileDialog from './FileDialog.vue';
import FileTile from './FileTile.vue';

const props = defineProps<{ files: readonly FileView[]; events: readonly ActivityEvent[] }>();
const transfers = computed(() => props.files.filter((file) => Boolean(file.current?.transfer)));
const sheet = ref<InstanceType<typeof FileDialog>>();
</script>

<template>
  <section class="up-feed">
    <h2>Live transfers</h2>
    <FileTile
      v-for="file in transfers"
      :key="file.id"
      :file="file"
      @open-file="sheet?.show($event)"
    />
    <p v-if="!transfers.length" class="up-empty">No active byte transfers right now.</p>
    <h2>Activity</h2>
    <ol v-if="events.length">
      <li v-for="event in events" :key="event.id">
        <time>{{ event.time }}</time>
        <strong>{{ event.fileName }}</strong> · {{ event.message }}
      </li>
    </ol>
    <p v-else class="up-empty">No activity events recorded yet.</p>
  </section>
  <FileDialog ref="sheet" :files="files" />
</template>
