import { ChangeDetectionStrategy, Component, computed, input, output } from '@angular/core';
import { selectedIndex } from '../core/layouts';
import type { FileView } from '../core/model';
import { FileSummary } from '../molecules/file-summary';
import { FileDetails } from './file-details';

@Component({
  selector: 'up-split-view',
  standalone: true,
  imports: [FileSummary, FileDetails],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    @if (selected(); as current) {
      <div class="up-split">
        <div class="up-choices">
          @for (file of files(); track file.id) {
            <button
              type="button"
              [attr.aria-pressed]="current.id === file.id"
              (click)="selectFile(file.id, current.id)"
            >
              <up-file-summary [file]="file" />
            </button>
          }
        </div>
        <up-file-details [file]="current" />
      </div>
    }
  `,
})
export class SplitView {
  readonly files = input.required<readonly FileView[]>();
  readonly expandedId = input.required<string | null>();
  readonly toggleFile = output<string>();
  protected readonly index = computed(() => selectedIndex(this.files(), this.expandedId()));
  protected readonly selected = computed(() => this.files()[this.index()]);

  protected selectFile(fileId: string, currentId: string): void {
    if (fileId !== currentId) {
      this.toggleFile.emit(fileId);
    }
  }
}
