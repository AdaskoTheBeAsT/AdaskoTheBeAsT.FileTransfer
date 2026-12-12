import { useEffect, useState } from 'react';
import { createRoot } from 'react-dom/client';
import { AsyncUpload, BufferedUpload, HybridUpload, MultipartUpload } from '@adaskothebeast/react/upload';
import type { UploadJobStatusResult, UploadResult } from '@adaskothebeast/react/upload';
import '../../../demo.css';

function describeOutcome(outcome: UploadResult | UploadJobStatusResult): string {
  if ('jobId' in outcome) {
    return `Async job ${outcome.jobId.slice(0, 8)} finished with status ${outcome.status} (${outcome.files.length} file(s)).`;
  }
  return `Last successful upload: ${outcome.files.length} file(s) stored.`;
}

function App() {
  const [session, setSession] = useState<'loading' | 'ready' | 'error'>('loading');
  const [outcome, setOutcome] = useState<UploadResult | UploadJobStatusResult>();
  useEffect(() => {
    const controller = new AbortController();
    fetch('/demo/session', { method: 'POST', headers: { 'X-Upload-Demo': '1' }, signal: controller.signal })
      .then(response => setSession(response.ok ? 'ready' : 'error'), () => {
        if (!controller.signal.aborted) setSession('error');
      });
    return () => controller.abort();
  }, []);

  return <main>
    <header><p className="eyebrow">ADASKOTHEBEAST · REACT</p><h1>Validated uploads</h1>
      <p>Choose a route to watch reception, MIME validation, FileScan scanning, and sync or async promotion.</p></header>
    {session === 'loading' && <p role="status">Connecting to the sample API…</p>}
    {session === 'error' && <p role="alert">Could not start a demo session. Start the sample API and reload.</p>}
    {session === 'ready' && <div className="cards">
      <section aria-labelledby="buffered"><h2 id="buffered">Buffered form</h2><p>ASP.NET Core IFormFile</p>
        <BufferedUpload hubUrl="/hubs/uploads" endpoint="/uploads/form" onUploaded={setOutcome} />
      </section>
      <section aria-labelledby="streaming"><h2 id="streaming">Streaming multipart</h2><p>File-size manifest</p>
        <MultipartUpload hubUrl="/hubs/uploads" endpoint="/uploads/stream" onUploaded={setOutcome} />
      </section>
      <section aria-labelledby="async-mode"><h2 id="async-mode">Async Mode 2A</h2><p>202 Accepted · Quarantine &amp; background scan</p>
        <AsyncUpload hubUrl="/hubs/uploads" endpoint="/uploads/async" onCompleted={setOutcome} />
      </section>
      <section aria-labelledby="hybrid-mode"><h2 id="hybrid-mode">Hybrid threshold</h2><p>Small sync (200) · Large async (202)</p>
        <HybridUpload hubUrl="/hubs/uploads" endpoint="/uploads/hybrid" onCompleted={setOutcome} />
      </section>
    </div>}
    {outcome && <p role="status" className="receipt">{describeOutcome(outcome)}</p>}
  </main>;
}

createRoot(document.getElementById('root')!).render(<App />);
