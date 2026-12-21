import { ChangeDetectionStrategy, Component, input, output } from '@angular/core';
import type { FileView } from '../core/model';

@Component({
  selector: 'up-file-button',
  standalone: true,
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <button
      type="button"
      class="up-file-button"
      [attr.aria-expanded]="expanded()"
      (click)="toggleFile.emit()"
    >
      <span aria-hidden="true">{{ expanded() ? '⌄' : '›' }}</span>
      <span>{{ file().name }}<span class="up-small">{{ file().size }}</span></span>
    </button>
  `,
})
export class FileButton {
  readonly file = input.required<FileView>();
  readonly expanded = input.required<boolean>();
  readonly toggleFile = output<void>();
}
