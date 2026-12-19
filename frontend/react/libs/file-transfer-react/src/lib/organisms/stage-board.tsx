import { groupFiles } from '../core/layouts';
import type { FileView } from '../core/model';
import { useFileDialog } from './file-dialog';
import { FileTile } from './file-tile';

export function StageBoard({ files }: { files: readonly FileView[] }) {
  const { sheet, showFile } = useFileDialog(files);
  return (
    <div className="up-board">
      {groupFiles(files).map((lane) => (
        <section key={lane.id} className="up-lane" data-lane={lane.id}>
          <h2>
            {lane.label} <small>{lane.files.length}</small>
          </h2>
          {lane.files.map((file) => (
            <FileTile onOpen={showFile} key={file.id} file={file} />
          ))}
        </section>
      ))}
      {sheet}
    </div>
  );
}
