import { Component, DestroyRef, inject, signal } from '@angular/core';
import { bootstrapApplication } from '@angular/platform-browser';
import { AsyncUpload, BufferedUpload, HybridUpload, MultipartUpload } from '@adaskothebeast/angular/upload';
import type { UploadJobStatusResult, UploadResult } from '@adaskothebeast/angular/upload';

@Component({
  selector: 'upload-demo',
  imports: [BufferedUpload, MultipartUpload, AsyncUpload, HybridUpload],
  template: `
    <main>
      <header><p class="eyebrow">ADASKOTHEBEAST · ANGULAR</p><h1>Validated uploads</h1>
        <p>Choose a route to watch reception, MIME validation, FileScan scanning, and sync or async promotion.</p></header>
      @switch (session()) {
        @case ('loading') { <p role="status">Connecting to the sample API…</p> }
        @case ('error') { <p role="alert">Could not start a demo session. Start the sample API and reload.</p> }
        @case ('ready') {
          <div class="cards">
            <section aria-labelledby="buffered"><h2 id="buffered">Buffered form</h2><p>ASP.NET Core IFormFile</p>
              <adasko-buffered-upload [options]="buffered" (uploaded)="outcome.set($event)" />
            </section>
            <section aria-labelledby="streaming"><h2 id="streaming">Streaming multipart</h2><p>File-size manifest</p>
              <adasko-multipart-upload [options]="streaming" (uploaded)="outcome.set($event)" />
            </section>
            <section aria-labelledby="async-mode"><h2 id="async-mode">Async Mode 2A</h2><p>202 Accepted · Quarantine &amp; background scan</p>
              <adasko-async-upload [options]="asyncRoute" (completed)="outcome.set($event)" />
            </section>
            <section aria-labelledby="hybrid-mode"><h2 id="hybrid-mode">Hybrid threshold</h2><p>Small sync (200) · Large async (202)</p>
              <adasko-hybrid-upload [options]="hybridRoute" (completed)="outcome.set($event)" />
            </section>
          </div>
        }
      }
      @if (outcome(); as receipt) {
        <p role="status" class="receipt">{{ describeOutcome(receipt) }}</p>
      }
    </main>
  `,
})
class App {
  protected readonly buffered = { hubUrl: '/hubs/uploads', endpoint: '/uploads/form' };
  protected readonly streaming = { hubUrl: '/hubs/uploads', endpoint: '/uploads/stream' };
  protected readonly asyncRoute = { hubUrl: '/hubs/uploads', endpoint: '/uploads/async' };
  protected readonly hybridRoute = { hubUrl: '/hubs/uploads', endpoint: '/uploads/hybrid' };
  protected readonly session = signal<'loading' | 'ready' | 'error'>('loading');
  protected readonly outcome = signal<UploadResult | UploadJobStatusResult | undefined>(undefined);

  constructor() {
    const controller = new AbortController();
    inject(DestroyRef).onDestroy(() => controller.abort());
    fetch('/demo/session', { method: 'POST', headers: { 'X-Upload-Demo': '1' }, signal: controller.signal })
      .then(response => this.session.set(response.ok ? 'ready' : 'error'), () => {
        if (!controller.signal.aborted) this.session.set('error');
      });
  }

  protected describeOutcome(receipt: UploadResult | UploadJobStatusResult): string {
    if ('jobId' in receipt) {
      return `Async job ${receipt.jobId.slice(0, 8)} finished with status ${receipt.status} (${receipt.files.length} file(s)).`;
    }
    return `Last successful upload: ${receipt.files.length} file(s) stored.`;
  }
}

void bootstrapApplication(App);
