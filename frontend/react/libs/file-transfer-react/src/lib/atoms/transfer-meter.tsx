import type { TransferView } from '../core/model';

export function TransferMeter({ transfer }: { transfer: TransferView }) {
  return (
    <span className="up-transfer">
      {transfer.percent !== undefined && <strong>{transfer.percent}%</strong>}
      <progress max={100} value={transfer.percent} aria-label={transfer.label} />
      {transfer.bytesLabel && <span className="up-small">{transfer.bytesLabel}</span>}
    </span>
  );
}
