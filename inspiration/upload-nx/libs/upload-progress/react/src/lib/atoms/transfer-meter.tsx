import type { TransferView } from '@upload-progress/core';

export function TransferMeter({ transfer }: { transfer: TransferView }) {
  return <span className="up-transfer">
    {transfer.percent !== undefined && <strong>{transfer.percent}%</strong>}
    <progress max={100} value={transfer.percent} aria-label={transfer.label} />
    {transfer.bytesLabel && <span className="up-small">{transfer.bytesLabel}</span>}
  </span>;
}
