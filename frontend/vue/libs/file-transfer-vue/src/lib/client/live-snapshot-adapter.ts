import type { ActivityEvent } from '../core/layouts';
import type { CheckResult, StageId, StageProgress, UploadFile } from '../core/model';
import type {
  UploadFileProgress,
  UploadJobStatusResult,
  UploadMimeDetectorOutcome,
  UploadMimeDetectorProgress,
  UploadProgress,
  UploadResult,
  UploadScanEngineOutcome,
  UploadScannerProgress,
  UploadStorageTargetProgress,
} from './upload-client';

export interface LiveBatchState {
  readonly files: readonly UploadFile[];
  readonly events: readonly ActivityEvent[];
  readonly nextEventSeq: number;
}

const DETECTOR_CHECK_PREFIX = 'detector-';
const SCANNER_CHECK_PREFIX = 'scanner-';
const TARGET_CHECK_PREFIX = 'target-';

const defaultClock = (): string => {
  const now = new Date();
  return now.toTimeString().slice(0, 8);
};

const MAX_ACTIVITY_EVENTS = 100;

function appendEvent(
  state: LiveBatchState,
  fileName: string,
  message: string,
  clock: () => string,
): { events: readonly ActivityEvent[]; nextEventSeq: number } {
  const event: ActivityEvent = {
    id: `evt-${state.nextEventSeq}`,
    time: clock(),
    fileName,
    message,
  };
  return {
    events: [event, ...state.events].slice(0, MAX_ACTIVITY_EVENTS),
    nextEventSeq: state.nextEventSeq + 1,
  };
}

function waitingStages(): Readonly<Record<StageId, StageProgress>> {
  return {
    upload: { status: 'waiting' },
    type: { status: 'waiting' },
    scan: { status: 'waiting' },
    save: { status: 'waiting' },
  };
}

function completedTransferStage(sizeBytes: number, checks?: readonly CheckResult[]): StageProgress {
  return {
    status: 'complete',
    transferredBytes: sizeBytes,
    totalBytes: sizeBytes,
    ...(checks ? { checks } : {}),
  };
}

function formatDetectorLabel(detectorName: string): string {
  switch (detectorName.toLowerCase()) {
    case 'libmagic':
      return 'libmagic';
    case 'file-signatures':
      return 'FileSignatures';
    case 'managedcode-mimetypes':
      return 'ManagedCode.MimeTypes';
    default:
      return detectorName;
  }
}

function formatScannerLabel(scannerName: string): string {
  switch (scannerName.toLowerCase()) {
    case 'clamav':
      return 'ClamAV';
    case 'yara-x':
    case 'yarax':
      return 'YARA-X';
    default:
      return scannerName;
  }
}

function normalizeVerdict(verdict: string | number | null | undefined): string | null {
  if (verdict === null || verdict === undefined) return null;
  if (typeof verdict === 'number') {
    if (verdict === 0) return 'Clean';
    if (verdict === 1) return 'Infected';
    if (verdict === 2) return 'Error';
    return String(verdict);
  }
  return verdict;
}

function completeTypeChecks(mimeType?: string): CheckResult[] {
  return [
    {
      id: 'declared',
      label: 'Extension and declared MIME',
      status: 'passed',
      ...(mimeType ? { detail: mimeType } : {}),
    },
    { id: 'magic', label: 'libmagic', status: 'passed' },
  ];
}

function runningTypeChecks(): CheckResult[] {
  return [
    { id: 'declared', label: 'Extension and declared MIME', status: 'running' },
    { id: 'magic', label: 'libmagic', status: 'running' },
  ];
}

function scanChecks(status: CheckResult['status'], detail?: string): CheckResult[] {
  return [
    { id: 'clamav', label: 'ClamAV', status, ...(detail ? { detail } : {}) },
    { id: 'yarax', label: 'YARA-X', status },
  ];
}

function existingChecks(stage: StageProgress): readonly CheckResult[] {
  return 'checks' in stage && stage.checks ? stage.checks : [];
}

function hasRealChecks(stage: StageProgress, prefix: string): boolean {
  return existingChecks(stage).some((check) => check.id.startsWith(prefix));
}

function upsertRealCheck(
  prevChecks: readonly CheckResult[],
  prefix: string,
  updatedCheck: CheckResult,
): CheckResult[] {
  const realPrev = prevChecks.some((check) => check.id.startsWith(prefix))
    ? prevChecks.filter((check) => check.id.startsWith(prefix))
    : [];
  const exists = realPrev.some((check) => check.id === updatedCheck.id);
  return exists
    ? realPrev.map((check) => (check.id === updatedCheck.id ? updatedCheck : check))
    : [...realPrev, updatedCheck];
}

function mimeDetectorOutcomeToCheck(outcome: UploadMimeDetectorOutcome): CheckResult {
  const status = String(outcome.status);
  let checkStatus: CheckResult['status'];
  if (status === 'InProgress' || status === '0') {
    checkStatus = 'running';
  } else if (status === 'Skipped' || status === '2') {
    checkStatus = 'skipped';
  } else if (status === 'Failed' || status === '3') {
    checkStatus = 'failed';
  } else if (outcome.extensionMatchesMimeType === false) {
    checkStatus = 'rejected';
  } else if (!outcome.mimeType && !outcome.error) {
    checkStatus = 'skipped';
  } else {
    checkStatus = 'passed';
  }

  let detail: string | undefined;
  if (outcome.error) {
    detail = outcome.error;
  } else if (outcome.mimeType && outcome.extensionMatchesMimeType === false) {
    detail = outcome.extension
      ? `${outcome.mimeType} (extension ${outcome.extension} mismatch)`
      : `${outcome.mimeType} (extension mismatch)`;
  } else if (outcome.mimeType) {
    detail = outcome.mimeType;
  } else if (checkStatus === 'skipped') {
    detail = status === 'Skipped' || status === '2' ? 'Skipped' : 'No signature match';
  }

  return {
    id: `${DETECTOR_CHECK_PREFIX}${outcome.detectorName}`,
    label: formatDetectorLabel(outcome.detectorName),
    status: checkStatus,
    ...(detail ? { detail } : {}),
  };
}

function scannerProgressToCheck(progress: UploadScannerProgress): CheckResult {
  const verdict = normalizeVerdict(progress.verdict);
  let checkStatus: CheckResult['status'];
  if (progress.status === 'InProgress') {
    checkStatus = 'running';
  } else if (progress.status === 'Skipped') {
    checkStatus = 'skipped';
  } else if (progress.status === 'Failed') {
    checkStatus = 'failed';
  } else if (verdict === 'Infected') {
    checkStatus = 'rejected';
  } else if (verdict === 'Error') {
    checkStatus = 'failed';
  } else {
    checkStatus = 'passed';
  }

  const parts: string[] = [];
  if (progress.error) {
    parts.push(progress.error);
  }
  if (progress.detail && progress.detail !== progress.error) {
    parts.push(progress.detail);
  }
  if (progress.durationMilliseconds !== null && progress.durationMilliseconds !== undefined) {
    parts.push(`${Math.round(progress.durationMilliseconds)} ms`);
  }
  if (progress.rulesOrDatabaseVersion) {
    parts.push(progress.rulesOrDatabaseVersion);
  }

  const detail = parts.length ? parts.join(' · ') : undefined;
  return {
    id: `${SCANNER_CHECK_PREFIX}${progress.scannerName}`,
    label: formatScannerLabel(progress.scannerName),
    status: checkStatus,
    ...(detail ? { detail } : {}),
  };
}

function scanEngineOutcomeToCheck(engine: UploadScanEngineOutcome): CheckResult {
  const verdict = normalizeVerdict(engine.verdict);
  const checkStatus: CheckResult['status'] =
    verdict === 'Infected' ? 'rejected' : verdict === 'Error' ? 'failed' : 'passed';
  const parts: string[] = [];
  if (engine.errorMessage) {
    parts.push(engine.errorMessage);
  }
  if (engine.rulesOrDatabaseVersion) {
    parts.push(engine.rulesOrDatabaseVersion);
  }
  const detail = parts.length ? parts.join(' · ') : undefined;
  return {
    id: `${SCANNER_CHECK_PREFIX}${engine.engineName}`,
    label: formatScannerLabel(engine.engineName),
    status: checkStatus,
    ...(detail ? { detail } : {}),
  };
}

function engineVerdictsToChecks(verdicts: Record<string, string>): CheckResult[] {
  return Object.entries(verdicts).map(([engineName, rawVerdict]) => {
    const verdict = normalizeVerdict(rawVerdict);
    const checkStatus: CheckResult['status'] =
      verdict === 'Infected' ? 'rejected' : verdict === 'Error' ? 'failed' : 'passed';
    return {
      id: `${SCANNER_CHECK_PREFIX}${engineName}`,
      label: formatScannerLabel(engineName),
      status: checkStatus,
    };
  });
}

function mergeRealChecks(
  existing: readonly CheckResult[],
  incoming: readonly CheckResult[],
  prefix: string,
): CheckResult[] {
  let merged = existing.filter((check) => check.id.startsWith(prefix));
  for (const check of incoming) {
    const current = merged.find((item) => item.id === check.id);
    const combined: CheckResult =
      current && !check.detail && current.detail ? { ...check, detail: current.detail } : check;
    merged = upsertRealCheck(merged, prefix, combined);
  }
  return merged;
}

function resolveTypeChecks(
  stage: StageProgress,
  mode: 'running' | 'complete',
  mimeType?: string,
  outcomes?: readonly UploadMimeDetectorOutcome[] | null,
): readonly CheckResult[] {
  if (outcomes && outcomes.length > 0) {
    const incoming = outcomes.map(mimeDetectorOutcomeToCheck);
    return hasRealChecks(stage, DETECTOR_CHECK_PREFIX)
      ? mergeRealChecks(existingChecks(stage), incoming, DETECTOR_CHECK_PREFIX)
      : incoming;
  }

  if (hasRealChecks(stage, DETECTOR_CHECK_PREFIX)) {
    const current = existingChecks(stage);
    if (mode === 'complete') {
      return current.map((check) =>
        check.status === 'running' || check.status === 'waiting'
          ? { ...check, status: 'passed' }
          : check,
      );
    }
    return current;
  }

  return mode === 'running' ? runningTypeChecks() : completeTypeChecks(mimeType);
}

function resolveScanChecks(
  stage: StageProgress,
  fallbackStatus: CheckResult['status'],
  detail?: string,
  engines?: readonly UploadScanEngineOutcome[] | null,
  engineVerdicts?: Record<string, string> | null,
): readonly CheckResult[] {
  if (engines && engines.length > 0) {
    const incoming = engines.map(scanEngineOutcomeToCheck);
    return hasRealChecks(stage, SCANNER_CHECK_PREFIX)
      ? mergeRealChecks(existingChecks(stage), incoming, SCANNER_CHECK_PREFIX)
      : incoming;
  }

  if (engineVerdicts && Object.keys(engineVerdicts).length > 0) {
    const incoming = engineVerdictsToChecks(engineVerdicts);
    return hasRealChecks(stage, SCANNER_CHECK_PREFIX)
      ? mergeRealChecks(existingChecks(stage), incoming, SCANNER_CHECK_PREFIX)
      : incoming;
  }

  if (hasRealChecks(stage, SCANNER_CHECK_PREFIX)) {
    const current = existingChecks(stage);
    if (fallbackStatus === 'passed') {
      return current.map((check) =>
        check.status === 'running' || check.status === 'waiting'
          ? { ...check, status: 'passed' }
          : check,
      );
    }
    return current;
  }

  return scanChecks(fallbackStatus, detail);
}

function updateFileAt(
  files: readonly UploadFile[],
  index: number,
  updater: (file: UploadFile) => UploadFile,
): readonly UploadFile[] {
  if (index < 0 || index >= files.length) {
    return files;
  }
  return files.map((file, idx) => (idx === index ? updater(file) : file));
}

function updateAllFiles(
  files: readonly UploadFile[],
  updater: (file: UploadFile, index: number) => UploadFile,
): readonly UploadFile[] {
  return files.map((file, index) => updater(file, index));
}

function markBlocked(
  file: UploadFile,
  stageId: StageId,
  status: 'rejected' | 'failed',
  label: string,
  detail?: string,
  checks?: readonly CheckResult[],
): UploadFile {
  const order: readonly StageId[] = ['upload', 'type', 'scan', 'save'];
  const stopIndex = order.indexOf(stageId);
  const nextStages: Record<StageId, StageProgress> = { ...file.stages };

  order.forEach((id, idx) => {
    if (idx < stopIndex) {
      const current = nextStages[id];
      if (current.status === 'waiting' || current.status === 'running') {
        nextStages[id] =
          id === 'upload' || id === 'save'
            ? completedTransferStage(file.sizeBytes, existingChecks(current))
            : {
                status: 'complete',
                checks:
                  id === 'type'
                    ? resolveTypeChecks(current, 'complete')
                    : resolveScanChecks(current, 'passed'),
              };
      }
    } else if (idx === stopIndex) {
      const current = nextStages[id];
      const preserved = existingChecks(current);
      const finalChecks =
        checks && checks.length > 0 ? checks : preserved.length > 0 ? preserved : undefined;
      nextStages[id] = {
        status,
        label,
        ...(detail ? { detail } : {}),
        ...(finalChecks ? { checks: finalChecks } : {}),
      };
    } else {
      nextStages[id] = { status: 'skipped' };
    }
  });

  return { ...file, stages: nextStages };
}

function activeStageId(file: UploadFile): StageId {
  const order: readonly StageId[] = ['upload', 'type', 'scan', 'save'];
  const running = order.find((id) => file.stages[id].status === 'running');
  if (running) return running;
  const waiting = order.find((id) => file.stages[id].status === 'waiting');
  return waiting ?? 'save';
}

export function createLiveBatchState(
  files: readonly File[],
  clock: () => string = defaultClock,
): LiveBatchState {
  const snapshots: UploadFile[] = files.map((file, index) => ({
    id: `file-${index + 1}-${file.name}`,
    name: file.name,
    sizeBytes: file.size,
    stages: waitingStages(),
  }));

  const events: ActivityEvent[] = files.length
    ? [
        {
          id: 'evt-1',
          time: clock(),
          fileName: files.length === 1 ? files[0].name : `${files.length} files`,
          message: 'Ready to upload',
        },
      ]
    : [];

  return {
    files: snapshots,
    events,
    nextEventSeq: events.length + 1,
  };
}

export function applyBatchProgress(
  state: LiveBatchState,
  progress: UploadProgress,
  clock: () => string = defaultClock,
): LiveBatchState {
  if (!state.files.length) return state;

  const targetIndex =
    progress.fileNumber !== null && progress.fileNumber > 0 && progress.fileNumber <= state.files.length
      ? progress.fileNumber - 1
      : null;

  let files = state.files;
  let message = '';

  switch (progress.stage) {
    case 'Receiving': {
      message =
        progress.percentage !== null
          ? `Receiving upload (${progress.percentage}%)`
          : 'Receiving upload';
      const applyUpload = (file: UploadFile): UploadFile => ({
        ...file,
        stages: {
          ...file.stages,
          upload:
            file.stages.upload.status === 'complete'
              ? file.stages.upload
              : {
                  status: 'running',
                  transferredBytes:
                    targetIndex !== null && progress.bytes !== null
                      ? progress.bytes
                      : progress.percentage !== null
                        ? Math.floor((file.sizeBytes * progress.percentage) / 100)
                        : undefined,
                  totalBytes:
                    targetIndex !== null && progress.totalBytes !== null
                      ? progress.totalBytes
                      : file.sizeBytes,
                },
        },
      });
      files = targetIndex !== null ? updateFileAt(files, targetIndex, applyUpload) : updateAllFiles(files, applyUpload);
      break;
    }
    case 'CheckingMime': {
      message = 'Checking file type and MIME signature';
      const applyType = (file: UploadFile): UploadFile => ({
        ...file,
        stages: {
          ...file.stages,
          upload: completedTransferStage(file.sizeBytes),
          type: {
            status: 'running',
            checks: resolveTypeChecks(file.stages.type, 'running'),
          },
        },
      });
      files = targetIndex !== null ? updateFileAt(files, targetIndex, applyType) : updateAllFiles(files, applyType);
      break;
    }
    case 'PendingScan': {
      message = 'Queued for background threat scan';
      files = updateAllFiles(files, (file) => ({
        ...file,
        stages: {
          ...file.stages,
          upload: completedTransferStage(file.sizeBytes),
          type: {
            status: 'complete',
            checks: resolveTypeChecks(file.stages.type, 'complete'),
          },
          scan: {
            status: 'running',
            checks: resolveScanChecks(file.stages.scan, 'waiting', 'Queued for worker'),
          },
        },
      }));
      break;
    }
    case 'Scanning': {
      message = 'Scanning for threats';
      const applyScan = (file: UploadFile): UploadFile => ({
        ...file,
        stages: {
          ...file.stages,
          upload: completedTransferStage(file.sizeBytes),
          type: {
            status: 'complete',
            checks: resolveTypeChecks(file.stages.type, 'complete'),
          },
          scan: {
            status: 'running',
            checks: resolveScanChecks(file.stages.scan, 'running'),
          },
        },
      });
      files = targetIndex !== null ? updateFileAt(files, targetIndex, applyScan) : updateAllFiles(files, applyScan);
      break;
    }
    case 'Promoting':
    case 'Storing': {
      message = progress.stage === 'Promoting' ? 'Promoting to final storage' : 'Saving to final storage';
      const applySave = (file: UploadFile): UploadFile => ({
        ...file,
        stages: {
          ...file.stages,
          upload: completedTransferStage(file.sizeBytes),
          type: {
            status: 'complete',
            checks: resolveTypeChecks(file.stages.type, 'complete'),
          },
          scan: {
            status: 'complete',
            checks: resolveScanChecks(file.stages.scan, 'passed'),
          },
          save:
            file.stages.save.status === 'complete'
              ? file.stages.save
              : {
                  status: 'running',
                  transferredBytes:
                    targetIndex !== null && progress.bytes !== null
                      ? progress.bytes
                      : progress.percentage !== null
                        ? Math.floor((file.sizeBytes * progress.percentage) / 100)
                        : undefined,
                  totalBytes:
                    targetIndex !== null && progress.totalBytes !== null
                      ? progress.totalBytes
                      : file.sizeBytes,
                  checks: existingChecks(file.stages.save),
                },
        },
      });
      files = targetIndex !== null ? updateFileAt(files, targetIndex, applySave) : updateAllFiles(files, applySave);
      break;
    }
    case 'Completed': {
      message = 'Upload complete';
      files = updateAllFiles(files, (file) => ({
        ...file,
        stages: {
          upload: completedTransferStage(file.sizeBytes),
          type: {
            status: 'complete',
            checks: resolveTypeChecks(file.stages.type, 'complete'),
          },
          scan: {
            status: 'complete',
            checks: resolveScanChecks(file.stages.scan, 'passed'),
          },
          save: completedTransferStage(file.sizeBytes, existingChecks(file.stages.save)),
        },
      }));
      break;
    }
    case 'Rejected': {
      message = 'Upload rejected by validation or scanner';
      files = updateAllFiles(files, (file) => {
        if (file.stages.save.status === 'complete') return file;
        const failedStage = activeStageId(file);
        const stageId: StageId = failedStage === 'upload' ? 'type' : failedStage;
        return markBlocked(file, stageId, 'rejected', 'Upload rejected');
      });
      break;
    }
    case 'Failed': {
      message = 'Upload failed';
      files = updateAllFiles(files, (file) => {
        if (file.stages.save.status === 'complete') return file;
        return markBlocked(file, activeStageId(file), 'failed', 'Upload failed');
      });
      break;
    }
    case 'Canceled': {
      message = 'Upload canceled';
      files = updateAllFiles(files, (file) => {
        if (file.stages.save.status === 'complete') return file;
        return markBlocked(file, activeStageId(file), 'failed', 'Canceled', 'Canceled by user');
      });
      break;
    }
  }

  const labelName =
    targetIndex !== null
      ? state.files[targetIndex].name
      : state.files.length === 1
        ? state.files[0].name
        : `Batch (${state.files.length} files)`;
  const next = appendEvent(state, labelName, message, clock);
  return { files, ...next };
}

export function applyFileProgress(
  state: LiveBatchState,
  progress: UploadFileProgress,
  clock: () => string = defaultClock,
): LiveBatchState {
  const index = progress.fileNumber - 1;
  if (index < 0 || index >= state.files.length) return state;

  const target = state.files[index];
  const completed = progress.status === 'Completed';
  let message = '';

  const files = updateFileAt(state.files, index, (file) => {
    const nextStages: Record<StageId, StageProgress> = { ...file.stages };
    switch (progress.stage) {
      case 'Receiving':
        nextStages.upload = completed
          ? completedTransferStage(progress.totalBytes ?? file.sizeBytes)
          : {
              status: 'running',
              transferredBytes: progress.bytes ?? undefined,
              totalBytes: progress.totalBytes ?? file.sizeBytes,
            };
        message = completed
          ? 'Upload from device complete'
          : progress.percentage !== null
            ? `Uploading (${progress.percentage}%)`
            : 'Uploading from device';
        break;
      case 'CheckingMime':
        nextStages.upload = completedTransferStage(file.sizeBytes);
        nextStages.type = completed
          ? { status: 'complete', checks: resolveTypeChecks(file.stages.type, 'complete') }
          : { status: 'running', checks: resolveTypeChecks(file.stages.type, 'running') };
        message = completed ? 'File type verified' : 'Checking file type';
        break;
      case 'PendingScan':
        nextStages.upload = completedTransferStage(file.sizeBytes);
        nextStages.type = {
          status: 'complete',
          checks: resolveTypeChecks(file.stages.type, 'complete'),
        };
        nextStages.scan = {
          status: 'running',
          checks: resolveScanChecks(file.stages.scan, 'waiting', 'Queued for security scan'),
        };
        message = 'Queued for security scan';
        break;
      case 'Scanning':
        nextStages.upload = completedTransferStage(file.sizeBytes);
        nextStages.type = {
          status: 'complete',
          checks: resolveTypeChecks(file.stages.type, 'complete'),
        };
        nextStages.scan = completed
          ? { status: 'complete', checks: resolveScanChecks(file.stages.scan, 'passed') }
          : { status: 'running', checks: resolveScanChecks(file.stages.scan, 'running') };
        message = completed ? 'Threat scan passed' : 'Scanning for threats';
        break;
      case 'Promoting':
      case 'Storing':
        nextStages.upload = completedTransferStage(file.sizeBytes);
        nextStages.type = {
          status: 'complete',
          checks: resolveTypeChecks(file.stages.type, 'complete'),
        };
        nextStages.scan = {
          status: 'complete',
          checks: resolveScanChecks(file.stages.scan, 'passed'),
        };
        nextStages.save = completed
          ? completedTransferStage(progress.totalBytes ?? file.sizeBytes, existingChecks(file.stages.save))
          : {
              status: 'running',
              transferredBytes: progress.bytes ?? undefined,
              totalBytes: progress.totalBytes ?? file.sizeBytes,
              checks: existingChecks(file.stages.save),
            };
        message = completed
          ? 'Saved to final storage'
          : progress.stage === 'Promoting'
            ? 'Promoting to final storage'
            : 'Saving to final storage';
        break;
    }
    return { ...file, stages: nextStages };
  });

  const next = appendEvent(state, target.name, message, clock);
  return { files, ...next };
}

export function applyMimeDetectorProgress(
  state: LiveBatchState,
  progress: UploadMimeDetectorProgress,
  clock: () => string = defaultClock,
): LiveBatchState {
  const index = progress.fileNumber - 1;
  if (index < 0 || index >= state.files.length) return state;

  const targetFile = state.files[index];
  const updatedCheck = mimeDetectorOutcomeToCheck(progress);

  const files = updateFileAt(state.files, index, (file) => {
    const nextChecks = upsertRealCheck(
      existingChecks(file.stages.type),
      DETECTOR_CHECK_PREFIX,
      updatedCheck,
    );
    const currentType = file.stages.type;
    const nextType: StageProgress =
      currentType.status === 'rejected' || currentType.status === 'failed'
        ? { ...currentType, checks: nextChecks }
        : currentType.status === 'complete'
          ? { status: 'complete', checks: nextChecks }
          : { status: 'running', checks: nextChecks };

    return {
      ...file,
      stages: {
        ...file.stages,
        upload: completedTransferStage(file.sizeBytes),
        type: nextType,
      },
    };
  });

  const label = updatedCheck.label;
  let summary: string;
  if (progress.status === 'InProgress') {
    summary = `Checking file type with ${label}`;
  } else if (progress.status === 'Skipped') {
    summary = `MIME detector ${label} skipped`;
  } else if (progress.status === 'Failed') {
    summary = `MIME detector ${label} failed${progress.error ? `: ${progress.error}` : ''}`;
  } else if (progress.extensionMatchesMimeType === false) {
    summary = `MIME detector ${label} reported extension mismatch (${progress.mimeType ?? 'unknown'})`;
  } else {
    summary = `MIME detector ${label} detected ${progress.mimeType ?? 'unknown type'}`;
  }

  const next = appendEvent(state, targetFile.name, summary, clock);
  return { files, ...next };
}

export function applyScannerProgress(
  state: LiveBatchState,
  progress: UploadScannerProgress,
  clock: () => string = defaultClock,
): LiveBatchState {
  const index = progress.fileNumber - 1;
  if (index < 0 || index >= state.files.length) return state;

  const targetFile = state.files[index];
  const updatedCheck = scannerProgressToCheck(progress);

  const files = updateFileAt(state.files, index, (file) => {
    const nextChecks = upsertRealCheck(
      existingChecks(file.stages.scan),
      SCANNER_CHECK_PREFIX,
      updatedCheck,
    );
    const currentScan = file.stages.scan;
    const nextScan: StageProgress =
      currentScan.status === 'rejected' || currentScan.status === 'failed'
        ? { ...currentScan, checks: nextChecks }
        : currentScan.status === 'complete'
          ? { status: 'complete', checks: nextChecks }
          : { status: 'running', checks: nextChecks };

    return {
      ...file,
      stages: {
        ...file.stages,
        upload: completedTransferStage(file.sizeBytes),
        type: {
          status: 'complete',
          checks: resolveTypeChecks(file.stages.type, 'complete'),
        },
        scan: nextScan,
      },
    };
  });

  const label = updatedCheck.label;
  const verdict = normalizeVerdict(progress.verdict);
  let summary: string;
  if (progress.status === 'InProgress') {
    summary = `Scanning with ${label}`;
  } else if (progress.status === 'Skipped') {
    summary = `Scanner ${label} skipped`;
  } else if (progress.status === 'Failed') {
    summary = `Scanner ${label} failed${progress.error ? `: ${progress.error}` : ''}`;
  } else if (verdict === 'Infected') {
    summary = `Scanner ${label} detected threat${progress.detail ? `: ${progress.detail}` : ''}`;
  } else if (verdict === 'Error') {
    const reason = progress.error ?? progress.detail;
    summary = `Scanner ${label} reported error${reason ? `: ${reason}` : ''}`;
  } else {
    const duration =
      progress.durationMilliseconds !== null && progress.durationMilliseconds !== undefined
        ? ` (${Math.round(progress.durationMilliseconds)} ms)`
        : '';
    summary = `Scanner ${label} clean${duration}`;
  }

  const next = appendEvent(state, targetFile.name, summary, clock);
  return { files, ...next };
}

export function applyStorageTargetProgress(
  state: LiveBatchState,
  progress: UploadStorageTargetProgress,
  clock: () => string = defaultClock,
): LiveBatchState {
  const index = progress.fileNumber - 1;
  if (index < 0 || index >= state.files.length) return state;

  const targetFile = state.files[index];
  const checkStatus: CheckResult['status'] =
    progress.status === 'Completed'
      ? 'passed'
      : progress.status === 'Failed'
        ? 'failed'
        : 'running';

  const checkDetail =
    progress.error ??
    (progress.percentage !== null ? `${progress.percentage}%` : undefined);

  const files = updateFileAt(state.files, index, (file) => {
    const prevChecks = existingChecks(file.stages.save);
    const updatedCheck: CheckResult = {
      id: `${TARGET_CHECK_PREFIX}${progress.targetName}`,
      label: `Target: ${progress.targetName}`,
      status: checkStatus,
      ...(checkDetail ? { detail: checkDetail } : {}),
    };
    const exists = prevChecks.some((c) => c.id === updatedCheck.id);
    const nextChecks = exists
      ? prevChecks.map((c) => (c.id === updatedCheck.id ? updatedCheck : c))
      : [...prevChecks, updatedCheck];

    const transferred =
      progress.aggregatedAverageBytes ??
      progress.bytes ??
      (progress.aggregatedAveragePercentage !== null
        ? Math.floor((file.sizeBytes * progress.aggregatedAveragePercentage) / 100)
        : undefined);

    return {
      ...file,
      stages: {
        ...file.stages,
        upload: completedTransferStage(file.sizeBytes),
        type: {
          status: 'complete',
          checks: resolveTypeChecks(file.stages.type, 'complete'),
        },
        scan: {
          status: 'complete',
          checks: resolveScanChecks(file.stages.scan, 'passed'),
        },
        save: {
          status: 'running',
          transferredBytes: transferred,
          totalBytes: progress.totalBytes ?? file.sizeBytes,
          checks: nextChecks,
        },
      },
    };
  });

  const summary =
    progress.status === 'Failed'
      ? `Storage target ${progress.targetName} failed${progress.error ? `: ${progress.error}` : ''}`
      : progress.status === 'Completed'
        ? `Storage target ${progress.targetName} completed`
        : `Writing to storage target ${progress.targetName}${progress.percentage !== null ? ` (${progress.percentage}%)` : ''}`;

  const next = appendEvent(state, targetFile.name, summary, clock);
  return { files, ...next };
}

export function applyJobStatus(
  state: LiveBatchState,
  job: UploadJobStatusResult,
  clock: () => string = defaultClock,
): LiveBatchState {
  if (!state.files.length) return state;

  const files = updateAllFiles(state.files, (file, idx) => {
    const serverFile = job.files[idx];
    const mimeDetail = serverFile?.mimeType;
    const verdict = serverFile?.verdict;
    const scannerDetail = serverFile?.scannerDetail ?? undefined;
    const typeChecks = resolveTypeChecks(
      file.stages.type,
      'complete',
      mimeDetail,
      serverFile?.mimeDetectors,
    );

    if (job.status === 'PendingScan') {
      return {
        ...file,
        stages: {
          upload: completedTransferStage(file.sizeBytes),
          type: { status: 'complete', checks: typeChecks },
          scan: {
            status: 'running',
            checks: resolveScanChecks(
              file.stages.scan,
              'waiting',
              'Quarantined · awaiting worker',
              null,
              serverFile?.engineVerdicts,
            ),
          },
          save: { status: 'waiting' },
        },
      };
    }

    if (job.status === 'Scanning') {
      return {
        ...file,
        stages: {
          upload: completedTransferStage(file.sizeBytes),
          type: { status: 'complete', checks: typeChecks },
          scan: {
            status: 'running',
            checks: resolveScanChecks(
              file.stages.scan,
              'running',
              scannerDetail,
              null,
              serverFile?.engineVerdicts,
            ),
          },
          save: { status: 'waiting' },
        },
      };
    }

    if (job.status === 'Promoting') {
      return {
        ...file,
        stages: {
          upload: completedTransferStage(file.sizeBytes),
          type: { status: 'complete', checks: typeChecks },
          scan: {
            status: 'complete',
            checks: resolveScanChecks(
              file.stages.scan,
              'passed',
              scannerDetail,
              null,
              serverFile?.engineVerdicts,
            ),
          },
          save: {
            status: 'running',
            transferredBytes: undefined,
            totalBytes: file.sizeBytes,
            checks: existingChecks(file.stages.save),
          },
        },
      };
    }

    if (job.status === 'Completed') {
      const targetChecks = existingChecks(file.stages.save).filter((check) =>
        check.id.startsWith(TARGET_CHECK_PREFIX),
      );
      const storageChecks: CheckResult[] = serverFile?.destinationId
        ? [
            ...targetChecks,
            {
              id: 'destination',
              label: 'Final storage',
              status: 'passed',
              detail: serverFile.destinationId,
            },
          ]
        : [...existingChecks(file.stages.save)];
      return {
        ...file,
        stages: {
          upload: completedTransferStage(file.sizeBytes),
          type: { status: 'complete', checks: typeChecks },
          scan: {
            status: 'complete',
            checks: resolveScanChecks(
              file.stages.scan,
              'passed',
              verdict ?? scannerDetail,
              null,
              serverFile?.engineVerdicts,
            ),
          },
          save: completedTransferStage(file.sizeBytes, storageChecks),
        },
      };
    }

    if (job.status === 'Rejected') {
      const realOrEngineScanChecks =
        hasRealChecks(file.stages.scan, SCANNER_CHECK_PREFIX) ||
        (serverFile?.engineVerdicts && Object.keys(serverFile.engineVerdicts).length > 0)
          ? resolveScanChecks(
              file.stages.scan,
              'rejected',
              scannerDetail,
              null,
              serverFile?.engineVerdicts,
            )
          : [
              {
                id: 'verdict',
                label: 'Security scanner',
                status: 'rejected' as const,
                detail: scannerDetail ?? verdict ?? job.errorMessage ?? 'Rejected',
              },
            ];
      return markBlocked(
        {
          ...file,
          stages: {
            ...file.stages,
            type: { status: 'complete', checks: typeChecks },
          },
        },
        'scan',
        'rejected',
        verdict ?? 'Threat detected',
        scannerDetail ?? job.errorMessage ?? undefined,
        realOrEngineScanChecks,
      );
    }

    if (job.status === 'Canceled') {
      return markBlocked(
        file,
        activeStageId(file),
        'failed',
        'Canceled',
        job.errorMessage ?? 'Job canceled',
      );
    }

    return markBlocked(
      file,
      activeStageId(file),
      'failed',
      job.status === 'Expired' ? 'Job expired' : 'Upload failed',
      job.errorMessage ?? undefined,
    );
  });

  const next = appendEvent(
    state,
    `Job ${job.jobId.slice(0, 8)}`,
    `Status changed to ${job.status}${job.errorMessage ? ` · ${job.errorMessage}` : ''}`,
    clock,
  );
  return { files, ...next };
}

export function applySyncResult(
  state: LiveBatchState,
  result: UploadResult,
  clock: () => string = defaultClock,
): LiveBatchState {
  if (!state.files.length) return state;

  const files = updateAllFiles(state.files, (file, idx) => {
    const stored = result.files[idx];
    const targetChecks = existingChecks(file.stages.save).filter((check) =>
      check.id.startsWith(TARGET_CHECK_PREFIX),
    );
    const storageChecks: CheckResult[] = stored?.storage.id
      ? [
          ...targetChecks,
          {
            id: 'storage-id',
            label: 'Stored object',
            status: 'passed',
            detail: stored.storage.id,
          },
        ]
      : [...existingChecks(file.stages.save)];

    return {
      ...file,
      stages: {
        upload: completedTransferStage(file.sizeBytes),
        type: {
          status: 'complete',
          checks: resolveTypeChecks(
            file.stages.type,
            'complete',
            stored?.file.mimeType,
            stored?.file.mimeDetectors,
          ),
        },
        scan: {
          status: 'complete',
          checks: resolveScanChecks(
            file.stages.scan,
            'passed',
            undefined,
            stored?.scanResult?.engines,
          ),
        },
        save: completedTransferStage(file.sizeBytes, storageChecks),
      },
    };
  });

  const next = appendEvent(
    state,
    state.files.length === 1 ? state.files[0].name : `${result.files.length} files`,
    `Stored successfully (${result.files.length} file(s))`,
    clock,
  );
  return { files, ...next };
}

export function applyUploadFailure(
  state: LiveBatchState,
  message: string,
  canceled = false,
  clock: () => string = defaultClock,
): LiveBatchState {
  if (!state.files.length) return state;

  const files = updateAllFiles(state.files, (file) => {
    if (file.stages.save.status === 'complete') return file;
    const isRejected =
      file.stages.type.status === 'rejected' || file.stages.scan.status === 'rejected';
    if (isRejected) return file;
    return markBlocked(
      file,
      activeStageId(file),
      'failed',
      canceled ? 'Canceled' : 'Upload failed',
      message,
    );
  });

  const label = state.files.length === 1 ? state.files[0].name : `Batch (${state.files.length} files)`;
  const next = appendEvent(state, label, canceled ? 'Upload canceled' : message, clock);
  return { files, ...next };
}
