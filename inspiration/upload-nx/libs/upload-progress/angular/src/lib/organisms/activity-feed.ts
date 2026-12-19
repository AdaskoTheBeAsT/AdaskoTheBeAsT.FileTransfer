import { ChangeDetectionStrategy, Component, input } from '@angular/core';
import type { FileView, ActivityEvent } from '@upload-progress/core';
import { FileDialog } from './file-dialog';
import { FileTile } from './file-tile';

@Component({
  selector: 'up-activity-feed',
  standalone: true,
  imports: [FileTile, FileDialog],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <section class="up-feed">
      <h2>Live transfers</h2>
      @for (file of files(); track file.id) {
        @if (file.current?.transfer) { <up-file-tile (openFile)="sheet.show($event)" [file]="file" /> }
      }
      <h2>Activity</h2>
      <ol>
        @for (event of events(); track event.id) {
          <li><time>{{ event.time }}</time> <strong>{{ event.fileName }}</strong> · {{ event.message }}</li>
        }
      </ol>
    </section>
    <up-file-dialog #sheet [files]="files()" />
  `,
})
export class ActivityFeed {
  readonly files = input.required<readonly FileView[]>();
  readonly events = input.required<readonly ActivityEvent[]>();
}
