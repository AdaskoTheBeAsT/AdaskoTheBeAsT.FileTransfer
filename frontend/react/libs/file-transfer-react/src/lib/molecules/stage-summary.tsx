import { StatusBadge } from '../atoms/status-badge';
import { TransferMeter } from '../atoms/transfer-meter';
import type { StageView } from '../core/model';

export function StageSummary({ stage }: { stage: StageView }) {
  return (
    <>
      <StatusBadge status={stage} />
      {stage.detail && <span className="up-small">{stage.detail}</span>}
      {stage.transfer && <TransferMeter transfer={stage.transfer} />}
    </>
  );
}
