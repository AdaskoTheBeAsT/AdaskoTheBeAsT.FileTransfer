import { ChangeDetectionStrategy, Component, computed, input } from '@angular/core';
import type { ActivityEvent } from '../core/layouts';
import type { FileView } from '../core/model';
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
      @for (file of transfers(); track file.id) {
        <up-file-tile (openFile)="sheet.show($event)" [file]="file" />
      } @empty {
        <p class="up-empty">No active byte transfers right now.</p>
      }
      <h2>Activity</h2>
      @if (events().length) {
        <ol>
          @for (event of events(); track event.id) {
            <li>
              <time>{{ event.time }}</time>
              <strong>{{ event.fileName }}</strong> · {{ event.message }}
            </li>
          }
        </ol>
      } @else {
        <p class="up-empty">No activity events recorded yet.</p>
      }
    </section>
    <up-file-dialog #sheet [files]="files()" />
  `,
})
export class ActivityFeed {
  readonly files = input.required<readonly FileView[]>();
  readonly events = input.required<readonly ActivityEvent[]>();
  protected readonly transfers = computed(() =>
    this.files().filter((file) => Boolean(file.current?.transfer)),
  );
}
