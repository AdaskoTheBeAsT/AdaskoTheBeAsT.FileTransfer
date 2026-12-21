import { HubConnectionBuilder } from '@microsoft/signalr';
import { dispatchProgressEvent } from './upload-client';
import type {
  UploadFileProgress,
  UploadMimeDetectorProgress,
  UploadProgressEvent,
  UploadProgressHandlers,
  UploadProgressTransport,
  UploadScannerProgress,
  UploadStorageTargetProgress,
} from './upload-client';

/**
 * Creates a SignalR progress transport subscribing to the unified JSON notification events
 * (UploadProgress, UploadFileProgress, UploadMimeDetectorProgress, UploadScannerProgress,
 * UploadStorageTargetProgress).
 */
export function createSignalRProgressTransport(
  hubUrl: string,
  accessToken?: () => string | Promise<string>,
): UploadProgressTransport {
  return {
    async connect(
      operationId: string,
      fileCount: number,
      handlers: UploadProgressHandlers,
      signal: AbortSignal,
    ): Promise<() => Promise<void>> {
      signal.throwIfAborted();
      const hub = new HubConnectionBuilder()
        .withUrl(hubUrl, { accessTokenFactory: accessToken })
        .build();

      hub.on('UploadProgress', (progress: UploadProgressEvent) => {
        dispatchProgressEvent('UploadProgress', progress, operationId, fileCount, handlers, signal);
      });
      if (handlers.onFileProgress) {
        hub.on('UploadFileProgress', (progress: UploadFileProgress) => {
          dispatchProgressEvent(
            'UploadFileProgress',
            progress,
            operationId,
            fileCount,
            handlers,
            signal,
          );
        });
      }
      if (handlers.onMimeDetectorProgress) {
        hub.on('UploadMimeDetectorProgress', (progress: UploadMimeDetectorProgress) => {
          dispatchProgressEvent(
            'UploadMimeDetectorProgress',
            progress,
            operationId,
            fileCount,
            handlers,
            signal,
          );
        });
      }
      if (handlers.onScannerProgress) {
        hub.on('UploadScannerProgress', (progress: UploadScannerProgress) => {
          dispatchProgressEvent(
            'UploadScannerProgress',
            progress,
            operationId,
            fileCount,
            handlers,
            signal,
          );
        });
      }
      if (handlers.onStorageTargetProgress) {
        hub.on('UploadStorageTargetProgress', (progress: UploadStorageTargetProgress) => {
          dispatchProgressEvent(
            'UploadStorageTargetProgress',
            progress,
            operationId,
            fileCount,
            handlers,
            signal,
          );
        });
      }

      const stop = () => {
        void hub.stop().catch(() => undefined);
      };
      signal.addEventListener('abort', stop, { once: true });

      try {
        await hub.start();
        signal.throwIfAborted();
      } catch (error) {
        signal.removeEventListener('abort', stop);
        await hub.stop().catch(() => undefined);
        throw error;
      }

      return async () => {
        signal.removeEventListener('abort', stop);
        await hub.stop().catch(() => undefined);
      };
    },
  };
}
