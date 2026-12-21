import { ChangeDetectionStrategy, Component, computed, input, linkedSignal, signal } from '@angular/core';
import { toFileViews } from '@upload-progress/core';
import type { Layout, UploadFile } from '@upload-progress/core';
import { UploadProgressTemplate } from '../templates/upload-progress-template';

@Component({
  selector: 'up-upload-progress-page',
  standalone: true,
  imports: [UploadProgressTemplate],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <up-upload-progress-template
      [files]="views()"
      [layout]="layout()"
      [expandedId]="expandedId()"
      (layoutChange)="layout.set($event)"
      (toggleFile)="toggleFile($event)"
    />
  `,
})
export class UploadProgressPage {
  readonly files = input.required<readonly UploadFile[]>();
  readonly initialLayout = input<Layout>('list');
  protected readonly layout = linkedSignal(() => this.initialLayout());
  protected readonly expandedId = signal<string | null>(null);
  protected readonly views = computed(() => toFileViews(this.files()));

  protected toggleFile(id: string): void {
    this.expandedId.update(current => current === id ? null : id);
  }
}
