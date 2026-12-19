import type { StageView } from '@upload-progress/core';
import { StatusBadge } from '../atoms/status-badge';
import { TransferMeter } from '../atoms/transfer-meter';

export function StageSummary({ stage }: { stage: StageView }) {
  return <>
    <StatusBadge status={stage} />
    {stage.detail && <span className="up-small">{stage.detail}</span>}
    {stage.transfer && <TransferMeter transfer={stage.transfer} />}
  </>;
}
