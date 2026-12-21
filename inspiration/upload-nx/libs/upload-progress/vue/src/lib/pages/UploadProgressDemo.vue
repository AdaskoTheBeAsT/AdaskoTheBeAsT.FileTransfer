<script setup lang="ts">
import { computed, onBeforeUnmount, ref } from 'vue';
import { demoDuration, demoFiles } from '@upload-progress/core';
import UploadProgressPage from './UploadProgressPage.vue';

const elapsed = ref(0);
const playing = ref(false);
const finished = computed(() => elapsed.value >= demoDuration);
const files = computed(() => demoFiles(elapsed.value));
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
    <UploadProgressPage :files="files" />
  </div>
</template>
