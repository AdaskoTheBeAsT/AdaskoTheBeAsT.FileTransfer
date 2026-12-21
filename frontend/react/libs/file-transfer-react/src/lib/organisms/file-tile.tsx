import type { FileView } from '../core/model';
import { FileSummary } from '../molecules/file-summary';
import { StageRail } from '../molecules/stage-rail';

export function FileTile({
  file,
  rail = false,
  onOpen,
}: {
  file: FileView;
  rail?: boolean;
  onOpen: (id: string) => void;
}) {
  return (
    <div className="up-tile">
      {rail && <StageRail file={file} />}
      <button
        className="up-open"
        type="button"
        aria-haspopup="dialog"
        onClick={() => onOpen(file.id)}
      >
        <FileSummary file={file} />
        <span aria-hidden="true">›</span>
      </button>
    </div>
  );
}
