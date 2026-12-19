import { ChangeDetectionStrategy, Component, computed, input } from '@angular/core';
import { groupFiles } from '../core/layouts';
import type { FileView } from '../core/model';
import { FileDialog } from './file-dialog';
import { FileTile } from './file-tile';

@Component({
  selector: 'up-stage-board',
  standalone: true,
  imports: [FileTile, FileDialog],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <div class="up-board">
      @for (lane of lanes(); track lane.id) {
        <section class="up-lane" [attr.data-lane]="lane.id">
          <h2>{{ lane.label }} <small>{{ lane.files.length }}</small></h2>
          @for (file of lane.files; track file.id) {
            <up-file-tile (openFile)="sheet.show($event)" [file]="file" />
          }
        </section>
      }
    </div>
    <up-file-dialog #sheet [files]="files()" />
  `,
})
export class StageBoard {
  readonly files = input.required<readonly FileView[]>();
  protected readonly lanes = computed(() => groupFiles(this.files()));
}
