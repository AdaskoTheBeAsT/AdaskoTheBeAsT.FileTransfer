import {
  ChangeDetectionStrategy,
  Component,
  computed,
  DestroyRef,
  inject,
  input,
  signal,
} from '@angular/core';
import { demoActivityEvents, demoDuration, demoFiles } from '../core/demo';
import type { Layout } from '../core/model';
import { UploadProgressPage } from './upload-progress-page';

@Component({
  selector: 'up-upload-progress-demo',
  standalone: true,
  imports: [UploadProgressPage],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <div class="upload-progress">
      <div class="up-demo-controls" role="group" aria-label="Demo controls">
        <button type="button" [disabled]="finished()" (click)="toggle()">
          {{ finished() ? 'Simulation complete' : playing() ? 'Pause simulation' : 'Play simulation' }}
        </button>
        <button type="button" (click)="reset()">Reset</button>
      </div>
      <up-upload-progress-page
        [files]="files()"
        [events]="events()"
        [initialLayout]="initialLayout()"
        [showToolbar]="showToolbar()"
      />
    </div>
  `,
})
export class UploadProgressDemo {
  readonly initialLayout = input<Layout>('list');
  readonly showToolbar = input(true);

  private timer: ReturnType<typeof setInterval> | undefined;
  private readonly elapsed = signal(0);
  protected readonly playing = signal(false);
  protected readonly finished = computed(() => this.elapsed() >= demoDuration);
  protected readonly files = computed(() => demoFiles(this.elapsed()));
  protected readonly events = computed(() => demoActivityEvents(this.elapsed()));

  constructor() {
    inject(DestroyRef).onDestroy(() => clearInterval(this.timer));
  }

  protected toggle(): void {
    if (this.playing()) {
      this.stop();
      return;
    }
    this.playing.set(true);
    this.timer = setInterval(() => {
      this.elapsed.update((time) => Math.min(time + 250, demoDuration));
      if (this.finished()) this.stop();
    }, 250);
  }

  protected reset(): void {
    this.stop();
    this.elapsed.set(0);
  }

  private stop(): void {
    clearInterval(this.timer);
    this.timer = undefined;
    this.playing.set(false);
  }
}
