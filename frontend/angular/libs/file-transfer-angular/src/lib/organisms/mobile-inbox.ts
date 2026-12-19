import { ChangeDetectionStrategy, Component, computed, input, signal } from '@angular/core';
import { filterFiles, filters } from '../core/layouts';
import type { InboxFilter } from '../core/layouts';
import type { FileView } from '../core/model';
import { FileDialog } from './file-dialog';
import { FileTile } from './file-tile';

@Component({
  selector: 'up-mobile-inbox',
  standalone: true,
  imports: [FileTile, FileDialog],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <div class="up-inbox">
      <div class="up-filters" role="group" aria-label="Filter files">
        @for (item of options(); track item.label) {
          <button
            type="button"
            [attr.aria-pressed]="filter() === item.label"
            (click)="filter.set(item.label)"
          >
            {{ item.label }} {{ item.count }}
          </button>
        }
      </div>
      @for (file of visible(); track file.id) {
        <up-file-tile (openFile)="sheet.show($event)" [file]="file" />
      } @empty {
        <p class="up-empty">No files in this group.</p>
      }
    </div>
    <up-file-dialog #sheet [files]="files()" />
  `,
})
export class MobileInbox {
  readonly files = input.required<readonly FileView[]>();
  protected readonly filter = signal<InboxFilter>('All');
  protected readonly options = computed(() =>
    filters.map((label) => ({
      label,
      count: filterFiles(this.files(), label).length,
    })),
  );
  protected readonly visible = computed(() => filterFiles(this.files(), this.filter()));
}
