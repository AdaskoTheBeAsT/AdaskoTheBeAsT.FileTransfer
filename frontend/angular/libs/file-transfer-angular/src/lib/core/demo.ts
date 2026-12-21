import type { ActivityEvent } from './layouts';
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

function checkStates(
  id: 'type' | 'scan',
  elapsed: number,
  stop?: 'type' | 'scan',
): CheckResult[] {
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
    return {
      status,
      totalBytes,
      transferredBytes: Math.floor((totalBytes * time) / ms[index]),
    };
  }
  const checks = checkStates(id, time, index === position ? stop : undefined);
  if (index === position && stop === 'type') {
    return {
      status: 'rejected',
      label: 'Type mismatch',
      detail: '.pdf extension, ZIP content',
      checks,
    };
  }
  if (index === position && stop === 'scan') {
    return { status: 'failed', label: 'Scan incomplete', detail: 'YARA-X timed out', checks };
  }
  return { status, checks };
}

export const demoDuration = 24_000;

export function demoFiles(time = 0): UploadFile[] {
  return samples.map((sample) => {
    const stop = 'stop' in sample ? sample.stop : undefined;
    let position: number = sample.position;
    let elapsed = sample.elapsed + (stop ? 0 : time);

    while (position < stages.length && elapsed >= ms[position] && !stop) {
      elapsed -= ms[position];
      position++;
    }

    const sizeBytes = sample.mb * 1_000_000;
    return {
      id: sample.id,
      name: sample.name,
      sizeBytes,
      stages: {
        upload: demoStage('upload', 0, position, elapsed, sizeBytes, stop),
        type: demoStage('type', 1, position, elapsed, sizeBytes, stop),
        scan: demoStage('scan', 2, position, elapsed, sizeBytes, stop),
        save: demoStage('save', 3, position, elapsed, sizeBytes, stop),
      },
    };
  });
}

interface DemoTimelineMilestone {
  readonly atMs: number;
  readonly id: string;
  readonly fileName: string;
  readonly message: string;
}

const demoMilestones: readonly DemoTimelineMilestone[] = [
  { atMs: 0, id: 'init-notes', fileName: 'notes.txt', message: 'Saved to final storage' },
  { atMs: 0, id: 'init-video', fileName: 'video.mp4', message: 'Saving to final storage (80%)' },
  { atMs: 0, id: 'init-assets', fileName: 'assets.zip', message: 'YARA-X scan timed out' },
  { atMs: 0, id: 'init-archive', fileName: 'archive.zip', message: 'ClamAV passed; YARA-X scanning' },
  {
    atMs: 0,
    id: 'init-attachment',
    fileName: 'attachment.pdf',
    message: 'Rejected by libmagic (.pdf extension, ZIP content)',
  },
  {
    atMs: 0,
    id: 'init-invoice',
    fileName: 'invoice.xlsx',
    message: 'Extension & signature checks passed; libmagic running',
  },
  { atMs: 0, id: 'init-report', fileName: 'report.pdf', message: 'Receiving upload from device' },
  { atMs: 1_600, id: 't1600-invoice', fileName: 'invoice.xlsx', message: 'MIME type verified; starting threat scan' },
  { atMs: 2_000, id: 't2000-video', fileName: 'video.mp4', message: 'Saved to final storage and ready' },
  { atMs: 2_600, id: 't2600-archive', fileName: 'archive.zip', message: 'All threat scans passed; saving to final storage' },
  { atMs: 3_800, id: 't3800-report', fileName: 'report.pdf', message: 'Upload finished; verifying MIME type' },
  { atMs: 7_600, id: 't7600-invoice', fileName: 'invoice.xlsx', message: 'ClamAV and YARA-X passed; saving to final storage' },
  { atMs: 7_800, id: 't7800-report', fileName: 'report.pdf', message: 'MIME type verified; starting threat scan' },
  { atMs: 12_600, id: 't12600-archive', fileName: 'archive.zip', message: 'Saved to final storage and ready' },
  { atMs: 13_800, id: 't13800-report', fileName: 'report.pdf', message: 'Threat scans passed; saving to final storage' },
  { atMs: 17_600, id: 't17600-invoice', fileName: 'invoice.xlsx', message: 'Saved to final storage and ready' },
  { atMs: 23_800, id: 't23800-report', fileName: 'report.pdf', message: 'Saved to final storage and ready' },
];

function formatSimTime(atMs: number): string {
  const totalSeconds = Math.floor(atMs / 1000);
  const mins = String(Math.floor(totalSeconds / 60)).padStart(2, '0');
  const secs = String(totalSeconds % 60).padStart(2, '0');
  return `+${mins}:${secs}`;
}

export function demoActivityEvents(time = 0): ActivityEvent[] {
  return demoMilestones
    .filter((entry) => entry.atMs <= time)
    .reverse()
    .map((entry) => ({
      id: entry.id,
      time: formatSimTime(entry.atMs),
      fileName: entry.fileName,
      message: entry.message,
    }));
}
