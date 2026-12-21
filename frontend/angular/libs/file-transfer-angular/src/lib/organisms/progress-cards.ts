import { ChangeDetectionStrategy, Component, input } from '@angular/core';
import type { FileView } from '../core/model';
import { FileDialog } from './file-dialog';
import { FileTile } from './file-tile';

@Component({
  selector: 'up-progress-cards',
  standalone: true,
  imports: [FileTile, FileDialog],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <div class="up-cards">
      @for (file of files(); track file.id) {
        <up-file-tile (openFile)="sheet.show($event)" [file]="file" [rail]="true" />
      }
    </div>
    <up-file-dialog #sheet [files]="files()" />
  `,
})
export class ProgressCards {
  readonly files = input.required<readonly FileView[]>();
}
