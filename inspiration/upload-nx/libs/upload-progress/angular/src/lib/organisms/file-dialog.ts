import { ChangeDetectionStrategy, Component, computed, ElementRef, input, signal, viewChild, afterRenderEffect } from '@angular/core';
import type { FileView } from '@upload-progress/core';
import { FileDetails } from './file-details';

@Component({
  selector: 'up-file-dialog',
  standalone: true,
  imports: [FileDetails],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    @if (selected(); as file) {
      <dialog class="up-sheet" #sheet [attr.aria-label]="file.name" (close)="fileId.set(null)">
        <button class="up-close" type="button" (click)="sheet.close()">Close</button>
        <up-file-details [file]="file" />
      </dialog>
    }
  `,
})
export class FileDialog {
  private readonly sheet = viewChild<ElementRef<HTMLDialogElement>>('sheet');

  constructor() {
    afterRenderEffect(() => {
      const dialog = this.sheet()?.nativeElement;
      if (dialog && !dialog.open) dialog.showModal();
    });
  }

  show(id: string) {
    this.fileId.set(id);
  }

  readonly files = input.required<readonly FileView[]>();
  protected readonly fileId = signal<string | null>(null);
  protected readonly selected = computed(() => this.files().find(file => file.id === this.fileId()));
}
