<script setup lang="ts">
import { computed, onBeforeUnmount, ref } from 'vue';
import { demoActivityEvents, demoDuration, demoFiles } from '../core/demo';
import type { Layout } from '../core/model';
import UploadProgressPage from './UploadProgressPage.vue';

withDefaults(defineProps<{ initialLayout?: Layout; showToolbar?: boolean }>(), {
  initialLayout: 'list',
  showToolbar: true,
});

const elapsed = ref(0);
const playing = ref(false);
const finished = computed(() => elapsed.value >= demoDuration);
const files = computed(() => demoFiles(elapsed.value));
const events = computed(() => demoActivityEvents(elapsed.value));
let timer: ReturnType<typeof setInterval> | undefined;

function stop() {
  clearInterval(timer);
  timer = undefined;
  playing.value = false;
}

function toggle() {
  if (playing.value) {
    stop();
    return;
  }
  playing.value = true;
  timer = setInterval(() => {
    elapsed.value = Math.min(elapsed.value + 250, demoDuration);
    if (finished.value) stop();
  }, 250);
}

function reset() {
  stop();
  elapsed.value = 0;
}

onBeforeUnmount(stop);
</script>

<template>
  <div class="upload-progress">
    <div class="up-demo-controls" role="group" aria-label="Demo controls">
      <button type="button" :disabled="finished" @click="toggle">
        {{ finished ? 'Simulation complete' : playing ? 'Pause simulation' : 'Play simulation' }}
      </button>
      <button type="button" @click="reset">Reset</button>
    </div>
    <UploadProgressPage
      :files="files"
      :events="events"
      :initial-layout="initialLayout"
      :show-toolbar="showToolbar"
    />
  </div>
</template>
