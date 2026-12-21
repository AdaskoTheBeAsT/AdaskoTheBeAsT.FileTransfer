import { stages } from './model';
import type { CheckResult, StageId, StageProgress, UploadFile } from './model';

const ms = [10_000, 4_000, 6_000, 10_000];
const samples = [
  { id: 'report', name: 'report.pdf', mb: 50, position: 0, elapsed: 6200 },
  { id: 'invoice', name: 'invoice.xlsx', mb: 12, position: 1, elapsed: 2400 },
  { id: 'archive', name: 'archive.zip', mb: 85, position: 2, elapsed: 3400 },
  { id: 'video', name: 'video.mp4', mb: 100, position: 3, elapsed: 8000 },
  { id: 'notes', name: 'notes.txt', mb: 0.2, position: 4, elapsed: 0 },
  { id: 'attachment', name: 'attachment.pdf', mb: 8, position: 1, elapsed: 3000, stop: 'type' },
  { id: 'assets', name: 'assets.zip', mb: 64, position: 2, elapsed: 5000, stop: 'scan' },
] as const;

const typeChecks = [
  { id: 'declared', label: 'Extension and declared MIME', completes: 1000 },
  { id: 'magic', label: 'libmagic', completes: 4000 },
  { id: 'signature', label: 'File signature', completes: 2000 },
];
const scans = [
  { id: 'clamav', label: 'ClamAV', completes: 2000 },
  { id: 'yarax', label: 'YARA-X', completes: 6000 },
];

function checkStates(id: 'type' | 'scan', elapsed: number, stop?: 'type' | 'scan'): CheckResult[] {
  return (id === 'type' ? typeChecks : scans).map(({ id: checkId, label, completes }) => {
    if (stop === 'type' && checkId === 'magic') {
      return { id: checkId, label, status: 'rejected', detail: 'ZIP content detected' };
    }
    if (stop === 'scan' && checkId === 'yarax') {
      return { id: checkId, label, status: 'failed', detail: 'Scanner timed out' };
    }
    const status = elapsed >= completes ? 'passed' : stop ? 'skipped' : 'running';
    return { id: checkId, label, status };
  });
}

function demoStage(
  id: StageId,
  index: number,
  position: number,
  elapsed: number,
  totalBytes: number,
  stop?: 'type' | 'scan',
): StageProgress {
  if (index > position) return { status: stop ? 'skipped' : 'waiting' };
  const time = index < position ? ms[index] : elapsed;
  const status = index < position ? 'complete' : 'running';
  if (id === 'upload' || id === 'save') {
    return { status, totalBytes, transferredBytes: Math.floor(totalBytes * time / ms[index]) };
  }
  const checks = checkStates(id, time, index === position ? stop : undefined);
  if (index === position && stop === 'type') {
    return { status: 'rejected', label: 'Type mismatch', detail: '.pdf extension, ZIP content', checks };
  }
  if (index === position && stop === 'scan') {
    return { status: 'failed', label: 'Scan incomplete', detail: 'YARA-X timed out', checks };
  }
  return { status, checks };
}

export const demoDuration = 24_000;

export function demoFiles(time = 0): UploadFile[] {
  return samples.map(sample => {
    const stop = 'stop' in sample ? sample.stop : undefined;
    let position: number = sample.position;
    let elapsed = sample.elapsed + (stop ? 0 : time);

    while (position < stages.length && elapsed >= ms[position] && !stop) {
      elapsed -= ms[position];
      position++;
    }

    const sizeBytes = sample.mb * 1_000_000;
    return {
      id: sample.id, name: sample.name, sizeBytes,
      stages: {
        upload: demoStage('upload', 0, position, elapsed, sizeBytes, stop),
        type: demoStage('type', 1, position, elapsed, sizeBytes, stop),
        scan: demoStage('scan', 2, position, elapsed, sizeBytes, stop),
        save: demoStage('save', 3, position, elapsed, sizeBytes, stop),
      },
    };
  });
}
