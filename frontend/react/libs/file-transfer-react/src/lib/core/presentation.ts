import { stages } from './model';
import type {
  CheckResult,
  CheckView,
  FileView,
  StageProgress,
  StageView,
  TransferView,
  UploadFile,
} from './model';

const units = ['B', 'KB', 'MB', 'GB', 'TB'];
const byteUnit = (bytes: number) =>
  bytes > 0 ? Math.min(units.length - 1, Math.max(0, Math.floor(Math.log10(bytes) / 3))) : 0;
const numberFormatter = new Intl.NumberFormat('en', { maximumFractionDigits: 1 });

export function formatBytes(bytes: number, unit = byteUnit(bytes)): string {
  const amount = Math.floor((bytes / 1000 ** unit) * 10) / 10;
  return `${numberFormatter.format(amount)} ${units[unit]}`;
}

function transferView(
  file: UploadFile,
  title: string,
  progress: StageProgress,
): TransferView | undefined {
  if (progress.status !== 'running' && progress.status !== 'complete') return undefined;
  const label = `${title} for ${file.name}`;
  if (progress.transferredBytes === undefined) {
    return progress.status === 'running' ? { label } : undefined;
  }

  const total = progress.totalBytes;
  const bytes = Math.max(0, Math.min(progress.transferredBytes, total ?? Infinity));
  if (total === undefined) return { label, bytesLabel: `${formatBytes(bytes)} transferred` };

  const percent =
    total > 0 ? Math.floor((bytes * 100) / total) : progress.status === 'complete' ? 100 : 0;
  return {
    label,
    percent,
    bytesLabel: `${formatBytes(bytes)} of ${formatBytes(total)}`,
  };
}

function checkView(check: CheckResult, scanning: boolean): CheckView {
  const labels = {
    waiting: { label: 'Waiting', tone: 'neutral' },
    running: { label: scanning ? 'Scanning' : 'Checking', tone: 'active' },
    passed: { label: scanning ? 'No threats detected' : 'Passed', tone: 'success' },
    rejected: { label: scanning ? 'Threat detected' : 'Mismatch', tone: 'danger' },
    failed: { label: 'Incomplete', tone: 'warning' },
    skipped: { label: 'Skipped', tone: 'neutral' },
  } as const;

  return { id: check.id, name: check.label, detail: check.detail, ...labels[check.status] };
}

function stageView(file: UploadFile, definition: (typeof stages)[number]): StageView {
  const { id, label: title, active, complete } = definition;
  const progress = file.stages[id];
  const scanning = id === 'scan';
  const checks = ('checks' in progress ? (progress.checks ?? []) : []).map((check) =>
    checkView(check, scanning),
  );
  const base = { id, title, checks };

  switch (progress.status) {
    case 'waiting':
      return { ...base, label: 'Waiting', tone: 'neutral' };
    case 'skipped':
      return { ...base, label: 'Skipped', tone: 'neutral' };
    case 'rejected':
      return { ...base, label: progress.label, detail: progress.detail, tone: 'danger' };
    case 'failed':
      return { ...base, label: progress.label, detail: progress.detail, tone: 'warning' };
    case 'complete':
      return {
        ...base,
        label: complete,
        tone: 'success',
        detail:
          id === 'upload' || id === 'save'
            ? transferView(file, title, progress)?.bytesLabel
            : undefined,
      };
    case 'running': {
      if (id === 'upload' || id === 'save') {
        return {
          ...base,
          label: active,
          tone: 'active',
          transfer: transferView(file, title, progress),
        };
      }
      const passed = checks.filter((check) => check.tone === 'success').length;
      const count = scanning ? 'scans complete' : 'checks passed';
      return {
        ...base,
        label: active,
        tone: 'active',
        detail: checks.length ? `${passed} of ${checks.length} ${count}` : undefined,
      };
    }
  }
}

export function toFileViews(files: readonly UploadFile[]): FileView[] {
  return files.map((file) => {
    const fileStages = stages.map((stage) => stageView(file, stage));
    const failed = fileStages.find((stage) => stage.tone === 'danger' || stage.tone === 'warning');
    const current = failed ?? fileStages.find((stage) => stage.tone === 'active');
    const outcome = failed
      ? ({ tone: failed.tone, label: failed.tone === 'danger' ? 'Blocked' : 'Needs attention' } as const)
      : file.stages.save.status === 'complete'
        ? ({ tone: 'success', label: 'Ready' } as const)
        : ({ tone: current ? 'active' : 'neutral', label: current ? 'Processing' : 'Waiting' } as const);
    const status =
      failed?.tone === 'danger'
        ? ({ tone: 'danger', label: `Blocked · ${failed.label}` } as const)
        : (current ?? outcome);

    return {
      id: file.id,
      name: file.name,
      size: formatBytes(file.sizeBytes),
      current,
      status,
      outcome,
      stages: fileStages,
    };
  });
}

export function batchMetrics(files: readonly FileView[]) {
  const totals = { active: 0, success: 0, danger: 0, warning: 0, neutral: 0 };
  for (const file of files) totals[file.outcome.tone]++;

  return [
    { label: 'Files', value: files.length },
    { label: 'Processing', value: totals.active },
    { label: 'Waiting', value: totals.neutral },
    { label: 'Ready', value: totals.success },
    { label: 'Need attention', value: totals.danger + totals.warning },
  ].filter((metric) => metric.label !== 'Waiting' || metric.value > 0);
}
