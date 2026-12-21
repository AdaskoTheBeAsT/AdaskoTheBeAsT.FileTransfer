import { ChangeDetectionStrategy, Component, computed, input, linkedSignal, signal } from '@angular/core';
import type { ActivityEvent } from '../core/layouts';
import type { Layout, UploadFile } from '../core/model';
import { toFileViews } from '../core/presentation';
import { UploadProgressTemplate } from '../templates/upload-progress-template';

@Component({
  selector: 'up-upload-progress-page',
  standalone: true,
  imports: [UploadProgressTemplate],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <up-upload-progress-template
      [files]="views()"
      [events]="events()"
      [layout]="layout()"
      [expandedId]="expandedId()"
      [showToolbar]="showToolbar()"
      [heading]="heading()"
      (layoutChange)="layout.set($event)"
      (toggleFile)="toggleFile($event)"
    />
  `,
})
export class UploadProgressPage {
  readonly files = input.required<readonly UploadFile[]>();
  readonly events = input<readonly ActivityEvent[]>([]);
  readonly initialLayout = input<Layout>('list');
  readonly showToolbar = input(true);
  readonly heading = input('');

  protected readonly layout = linkedSignal(() => this.initialLayout());
  protected readonly expandedId = signal<string | null>(null);
  protected readonly views = computed(() => toFileViews(this.files()));

  protected toggleFile(id: string): void {
    this.expandedId.update((current) => (current === id ? null : id));
  }
}
