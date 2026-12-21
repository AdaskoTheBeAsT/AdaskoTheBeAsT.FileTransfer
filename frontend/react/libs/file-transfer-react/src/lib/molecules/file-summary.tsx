import { StatusBadge } from '../atoms/status-badge';
import { TransferMeter } from '../atoms/transfer-meter';
import type { FileView } from '../core/model';

export function FileSummary({ file }: { file: FileView }) {
  return (
    <span className="up-file-summary">
      <span className="up-identity">
        <strong>{file.name}</strong>
        <small>{file.size}</small>
      </span>
      <StatusBadge status={file.status} />
      {file.current?.detail && <span className="up-small">{file.current.detail}</span>}
      {file.current?.transfer && <TransferMeter transfer={file.current.transfer} />}
    </span>
  );
}
