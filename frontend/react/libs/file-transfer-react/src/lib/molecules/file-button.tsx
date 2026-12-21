import type { FileView } from '../core/model';

export function FileButton({
  file,
  expanded,
  onToggle,
}: {
  file: FileView;
  expanded: boolean;
  onToggle: () => void;
}) {
  return (
    <button type="button" className="up-file-button" aria-expanded={expanded} onClick={onToggle}>
      <span aria-hidden="true">{expanded ? '⌄' : '›'}</span>
      <span>
        {file.name}
        <span className="up-small">{file.size}</span>
      </span>
    </button>
  );
}
