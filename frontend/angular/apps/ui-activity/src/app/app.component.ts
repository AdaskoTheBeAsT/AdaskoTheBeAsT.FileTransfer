import { ChangeDetectionStrategy, Component } from '@angular/core';
import { FileTransferWorkbench } from '@adaskothebeast/file-transfer-angular';

@Component({
  standalone: true,
  imports: [FileTransferWorkbench],
  selector: 'app-root',
  templateUrl: './app.component.html',
  styleUrl: './app.component.scss',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class AppComponent {
  readonly title = 'ui-activity';
  readonly layout = 'activity' as const;
}
