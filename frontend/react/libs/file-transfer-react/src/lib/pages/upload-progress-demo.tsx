import { useEffect, useMemo, useState } from 'react';
import { demoActivityEvents, demoDuration, demoFiles } from '../core/demo';
import type { Layout } from '../core/model';
import { UploadProgressPage } from './upload-progress-page';

export function UploadProgressDemo({
  initialLayout = 'list',
  showToolbar = true,
}: {
  initialLayout?: Layout;
  showToolbar?: boolean;
}) {
  const [elapsed, setElapsed] = useState(0);
  const [playing, setPlaying] = useState(false);
  const finished = elapsed >= demoDuration;
  const files = useMemo(() => demoFiles(elapsed), [elapsed]);
  const events = useMemo(() => demoActivityEvents(elapsed), [elapsed]);

  useEffect(() => {
    if (!playing || finished) return;
    const interval = setInterval(
      () => setElapsed((time) => Math.min(time + 250, demoDuration)),
      250,
    );
    return () => clearInterval(interval);
  }, [playing, finished]);

  return (
    <div className="upload-progress">
      <div className="up-demo-controls" role="group" aria-label="Demo controls">
        <button
          type="button"
          disabled={finished}
          onClick={() => setPlaying((current) => !current)}
        >
          {finished ? 'Simulation complete' : playing ? 'Pause simulation' : 'Play simulation'}
        </button>
        <button
          type="button"
          onClick={() => {
            setPlaying(false);
            setElapsed(0);
          }}
        >
          Reset
        </button>
      </div>
      <UploadProgressPage
        files={files}
        events={events}
        initialLayout={initialLayout}
        showToolbar={showToolbar}
      />
    </div>
  );
}
