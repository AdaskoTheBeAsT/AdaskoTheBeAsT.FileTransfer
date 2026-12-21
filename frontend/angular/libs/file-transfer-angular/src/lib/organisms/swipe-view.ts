import { ChangeDetectionStrategy, Component, computed, input, output } from '@angular/core';
import { selectedIndex, swipeDirection } from '../core/layouts';
import type { FileView } from '../core/model';
import { FileSummary } from '../molecules/file-summary';
import { FileDetails } from './file-details';

@Component({
  selector: 'up-swipe-view',
  standalone: true,
  imports: [FileSummary, FileDetails],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    @if (selected(); as file) {
      <div class="up-swipe">
        <nav aria-label="Browse files">
          <button type="button" [disabled]="files().length < 2" (click)="move(-1)">
            ‹ Previous
          </button>
          <span>{{ index() + 1 }} of {{ files().length }}</span>
          <button type="button" [disabled]="files().length < 2" (click)="move(1)">
            Next ›
          </button>
        </nav>
        <div class="up-touch" (touchstart)="startTouch($event)" (touchend)="endTouch($event)">
          <up-file-summary [file]="file" />
          <up-file-details [file]="file" />
        </div>
      </div>
    }
  `,
})
export class SwipeView {
  readonly files = input.required<readonly FileView[]>();
  readonly expandedId = input.required<string | null>();
  readonly toggleFile = output<string>();
  protected readonly index = computed(() => selectedIndex(this.files(), this.expandedId()));
  protected readonly selected = computed(() => this.files()[this.index()]);
  private start?: Touch;

  protected startTouch(event: TouchEvent): void {
    this.start = event.touches.length === 1 ? event.touches[0] : undefined;
  }

  protected endTouch(event: TouchEvent): void {
    this.move(swipeDirection(this.start, event.changedTouches[0]));
    this.start = undefined;
  }

  protected move(direction: number): void {
    const files = this.files();
    if (direction && files.length > 1) {
      this.toggleFile.emit(files[(this.index() + direction + files.length) % files.length].id);
    }
  }
}
