import { shortLabels } from '@upload-progress/core';
import type { FileView } from '@upload-progress/core';

export function StageRail({ file }: { file: FileView }) {
  return <ol className="up-rail">
    {file.stages.map(stage => <li key={stage.id} data-tone={stage.tone} aria-label={stage.title + ' · ' + stage.label}>
      {shortLabels[stage.id]}
    </li>)}
  </ol>;
}
