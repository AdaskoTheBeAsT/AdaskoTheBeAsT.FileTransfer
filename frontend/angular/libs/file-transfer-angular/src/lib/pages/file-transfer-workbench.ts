import {
  ChangeDetectionStrategy,
  Component,
  computed,
  DestroyRef,
  inject,
  input,
  signal,
} from '@angular/core';
import {
  buildBffLoginUrl,
  connectDemoSession,
  createMsalAuthController,
  fetchAuthSession,
  fetchServerAuthConfig,
  handleMsalPopupOrIframeBridge,
  logoutBffSession,
  readInitialWorkbenchParams,
  resolveAuthCapabilities,
} from '../client/entra-auth';
import type { ActiveAuthMode, MsalAuthController } from '../client/entra-auth';
import type { LiveBatchState } from '../client/live-snapshot-adapter';
import { createSignalRProgressTransport } from '../client/signalr-transport';
import {
  createSseProgressTransport,
  describeUploadOutcome,
  getRuntimeEnvConfig,
  resolveApiUrl,
} from '../client/upload-client';
import type {
  AsyncUploadOptions,
  TransportChoice,
  UploadJobStatusResult,
  UploadOptions,
  UploadProgressTransport,
  UploadResult,
  UploadRouteKey,
} from '../client/upload-client';
import { demoActivityEvents, demoDuration, demoFiles } from '../core/demo';
import { getLayoutDefinition } from '../core/layouts';
import type { Layout } from '../core/model';
import { AsyncUpload, HybridUpload } from '../organisms/async-upload-control';
import { BufferedUpload, MultipartUpload } from '../organisms/upload-control';
import { UploadProgressPage } from './upload-progress-page';

type WorkbenchMode = 'simulation' | 'live';
type SessionState = 'idle' | 'loading' | 'unauthenticated' | 'ready' | 'error';

@Component({
  selector: 'ft-file-transfer-workbench',
  standalone: true,
  imports: [BufferedUpload, MultipartUpload, AsyncUpload, HybridUpload, UploadProgressPage],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <main class="upload-progress ft-workbench">
      <header class="ft-header">
        <div class="ft-header-top">
          <p class="ft-eyebrow">ADASKOTHEBEAST · {{ frameworkLabel() }} · {{ layoutInfo().appName }}</p>
          <div class="ft-mode-switch" role="group" aria-label="Workspace mode">
            <button
              type="button"
              [attr.aria-pressed]="mode() === 'simulation'"
              (click)="setMode('simulation')"
            >
              Simulated batch
            </button>
            <button
              type="button"
              [attr.aria-pressed]="mode() === 'live'"
              (click)="setMode('live')"
            >
              Live Upload API
            </button>
          </div>
        </div>
        <h1>{{ title() || layoutInfo().label }}</h1>
        <p class="ft-subtitle">{{ description() || layoutInfo().description }}</p>
      </header>

      @if (mode() === 'simulation') {
        <div class="up-demo-controls" role="group" aria-label="Demo controls">
          <button type="button" [disabled]="finished()" (click)="toggleSimulation()">
            {{ finished() ? 'Simulation complete' : playing() ? 'Pause simulation' : 'Play simulation' }}
          </button>
          <button type="button" (click)="resetSimulation()">Reset</button>
        </div>
        <up-upload-progress-page
          [files]="simFiles()"
          [events]="simEvents()"
          [initialLayout]="layout()"
          [showToolbar]="false"
        />
      } @else {
        <div class="ft-live-shell">
          <div class="ft-card">
            <div class="ft-session-bar">
              <div>
                <h2>Live Upload API Connection</h2>
                <p class="ft-status-banner" role="status">{{ sessionStatusText() }}</p>
              </div>
              <div class="upload-actions">
                @if (session() === 'unauthenticated' && authMode() === 'bff') {
                  <button type="button" [disabled]="authBusy()" (click)="signIn()">
                    Sign in with Microsoft Entra ID (BFF)
                  </button>
                }
                @if (session() === 'unauthenticated' && authMode() === 'msal') {
                  <button
                    type="button"
                    [disabled]="authBusy() || !msalConfigured()"
                    (click)="signIn()"
                  >
                    Sign in with Microsoft Entra ID (MSAL)
                  </button>
                }
                @if (session() === 'ready' && authMode() !== 'demo') {
                  <button type="button" [disabled]="authBusy()" (click)="signOut()">
                    Sign out
                  </button>
                }
                @if (session() === 'error') {
                  <button type="button" (click)="initializeSession()">Retry connection</button>
                }
              </div>
            </div>

            @if (authError(); as errorMessage) {
              <p role="alert" class="ft-alert" style="margin-top: 10px;">{{ errorMessage }}</p>
            }

            @if (authModes().length > 1) {
              <fieldset class="ft-fieldset" style="margin-top: 12px;">
                <legend>Authentication mode</legend>
                <label>
                  <input
                    type="radio"
                    name="ft-auth-mode"
                    value="bff"
                    [checked]="authMode() === 'bff'"
                    (change)="switchAuthMode('bff')"
                  />
                  BFF OIDC Cookie (<code>HttpOnly</code>, <code>SameSite=Strict</code>)
                </label>
                <label>
                  <input
                    type="radio"
                    name="ft-auth-mode"
                    value="msal"
                    [checked]="authMode() === 'msal'"
                    (change)="switchAuthMode('msal')"
                  />
                  SPA MSAL PKCE + JWT Bearer (in-memory token)
                </label>
              </fieldset>
            }

            <fieldset class="ft-fieldset" style="margin-top: 12px;">
              <legend>Notification transport</legend>
              <label>
                <input
                  type="radio"
                  name="ft-transport"
                  value="sse"
                  [checked]="transport() === 'sse'"
                  (change)="transport.set('sse')"
                />
                SSE (<code>/events/uploads</code>)
              </label>
              <label>
                <input
                  type="radio"
                  name="ft-transport"
                  value="signalr"
                  [checked]="transport() === 'signalr'"
                  (change)="transport.set('signalr')"
                />
                SignalR (<code>/hubs/uploads</code>)
              </label>
              <label>
                <input
                  type="radio"
                  name="ft-transport"
                  value="none"
                  [checked]="transport() === 'none'"
                  (change)="transport.set('none')"
                />
                None (HTTP / polling only)
              </label>
            </fieldset>
          </div>

          <div class="ft-card">
            <div class="ft-route-tabs" role="group" aria-label="Upload route">
              <button
                type="button"
                [attr.aria-pressed]="route() === 'buffered'"
                (click)="route.set('buffered')"
              >
                Buffered form
              </button>
              <button
                type="button"
                [attr.aria-pressed]="route() === 'streaming'"
                (click)="route.set('streaming')"
              >
                Streaming multipart
              </button>
              <button
                type="button"
                [attr.aria-pressed]="route() === 'async'"
                (click)="route.set('async')"
              >
                Async Mode 2A
              </button>
              <button
                type="button"
                [attr.aria-pressed]="route() === 'hybrid'"
                (click)="route.set('hybrid')"
              >
                Hybrid threshold
              </button>
            </div>

            @switch (route()) {
              @case ('buffered') {
                <h2>Buffered form</h2>
                <p>ASP.NET Core IFormFile · <code>/uploads/form</code></p>
                <adasko-buffered-upload
                  [options]="bufferedOptions()"
                  [showInlineList]="false"
                  (uploaded)="outcome.set($event)"
                  (liveStateChange)="liveState.set($event)"
                />
              }
              @case ('streaming') {
                <h2>Streaming multipart</h2>
                <p>File-size manifest · <code>/uploads/stream</code></p>
                <adasko-multipart-upload
                  [options]="streamingOptions()"
                  [showInlineList]="false"
                  (uploaded)="outcome.set($event)"
                  (liveStateChange)="liveState.set($event)"
                />
              }
              @case ('async') {
                <h2>Async Mode 2A</h2>
                <p>202 Accepted · Quarantine &amp; background scan · <code>/uploads/async</code></p>
                <adasko-async-upload
                  [options]="asyncOptions()"
                  [showInlineList]="false"
                  (completed)="outcome.set($event)"
                  (liveStateChange)="liveState.set($event)"
                />
              }
              @case ('hybrid') {
                <h2>Hybrid threshold</h2>
                <p>Small sync (200) · Large async (202) · <code>/uploads/hybrid</code></p>
                <adasko-hybrid-upload
                  [options]="hybridOptions()"
                  [showInlineList]="false"
                  (completed)="outcome.set($event)"
                  (liveStateChange)="liveState.set($event)"
                />
              }
            }
          </div>

          @if (outcome(); as receipt) {
            <p role="status" class="ft-receipt">{{ describeOutcome(receipt) }}</p>
          }
        </div>

        <up-upload-progress-page
          [files]="liveState().files"
          [events]="liveState().events"
          [initialLayout]="layout()"
          [showToolbar]="false"
        />
      }
    </main>
  `,
})
export class FileTransferWorkbench {
  readonly layout = input.required<Layout>();
  readonly frameworkLabel = input('Angular');
  readonly title = input('');
  readonly description = input('');

  private readonly env = getRuntimeEnvConfig();
  private readonly initialParams = readInitialWorkbenchParams();
  protected readonly layoutInfo = computed(() => getLayoutDefinition(this.layout()));
  protected readonly mode = signal<WorkbenchMode>(this.initialParams.initialMode);
  protected readonly session = signal<SessionState>('idle');
  protected readonly authModes = signal<ActiveAuthMode[]>(['demo']);
  protected readonly authMode = signal<ActiveAuthMode>('demo');
  protected readonly userDisplayName = signal<string | null>(null);
  protected readonly authError = signal<string | null>(
    this.initialParams.authError
      ? `Microsoft Entra ID sign-in failed (${this.initialParams.authError}). Verify redirect URIs, tenant ID, and client credentials.`
      : null,
  );
  protected readonly authBusy = signal(false);
  protected readonly msalConfigured = signal(false);
  protected readonly transport = signal<TransportChoice>(this.env.defaultTransport);
  protected readonly route = signal<UploadRouteKey>('streaming');
  protected readonly outcome = signal<UploadResult | UploadJobStatusResult | undefined>(undefined);
  protected readonly liveState = signal<LiveBatchState>({
    files: [],
    events: [],
    nextEventSeq: 1,
  });

  private timer: ReturnType<typeof setInterval> | undefined;
  private sessionController?: AbortController;
  private msalController?: MsalAuthController;
  private msalConfigKey = '';
  private readonly elapsed = signal(0);
  protected readonly playing = signal(false);
  protected readonly finished = computed(() => this.elapsed() >= demoDuration);
  protected readonly simFiles = computed(() => demoFiles(this.elapsed()));
  protected readonly simEvents = computed(() => demoActivityEvents(this.elapsed()));
  protected readonly describeOutcome = describeUploadOutcome;

  protected readonly sessionStatusText = computed(() => {
    const state = this.session();
    const activeMode = this.authMode();
    const user = this.userDisplayName();

    if (state === 'loading') {
      return 'Checking UploadApi authentication configuration…';
    }
    if (state === 'error') {
      return 'Could not reach UploadApi. Ensure samples/UploadApi is running and retry.';
    }
    if (state === 'unauthenticated') {
      if (activeMode === 'msal') {
        return 'Microsoft Entra ID (SPA MSAL PKCE) · Sign in to acquire an in-memory JWT Bearer token.';
      }
      return 'Microsoft Entra ID (BFF OIDC Cookie) · Sign in to start uploading.';
    }
    if (state === 'ready') {
      if (activeMode === 'bff') {
        return `Signed in via Entra ID BFF Cookie as ${user ?? 'authenticated user'} · Ready to upload.`;
      }
      if (activeMode === 'msal') {
        return `Signed in via Entra ID MSAL PKCE (in-memory Bearer token) as ${user ?? 'authenticated user'} · Ready to upload.`;
      }
      return 'Demo session active · Pick a notification transport and upload route below.';
    }
    return 'Preparing session…';
  });

  private readonly activeAccessToken = computed<(() => Promise<string>) | undefined>(() => {
    if (this.authMode() === 'msal' && this.session() === 'ready' && this.msalController) {
      const controller = this.msalController;
      return () => controller.getAccessToken();
    }
    return undefined;
  });

  private readonly progressTransport = computed<UploadProgressTransport | undefined>(() => {
    const choice = this.transport();
    const tokenProvider = this.activeAccessToken();
    if (choice === 'sse') {
      return createSseProgressTransport(
        resolveApiUrl(this.env.apiBaseUrl, '/events/uploads'),
        tokenProvider,
      );
    }
    if (choice === 'signalr') {
      return createSignalRProgressTransport(
        resolveApiUrl(this.env.apiBaseUrl, '/hubs/uploads'),
        tokenProvider,
      );
    }
    return undefined;
  });

  protected readonly bufferedOptions = computed<UploadOptions>(() => ({
    progress: this.progressTransport(),
    accessToken: this.activeAccessToken(),
    endpoint: resolveApiUrl(this.env.apiBaseUrl, '/uploads/form'),
  }));

  protected readonly streamingOptions = computed<UploadOptions>(() => ({
    progress: this.progressTransport(),
    accessToken: this.activeAccessToken(),
    endpoint: resolveApiUrl(this.env.apiBaseUrl, '/uploads/stream'),
  }));

  protected readonly asyncOptions = computed<AsyncUploadOptions>(() => ({
    progress: this.progressTransport(),
    accessToken: this.activeAccessToken(),
    endpoint: resolveApiUrl(this.env.apiBaseUrl, '/uploads/async'),
    cancelUrlTemplate: resolveApiUrl(this.env.apiBaseUrl, '/uploads/{jobId}/cancel'),
  }));

  protected readonly hybridOptions = computed<AsyncUploadOptions>(() => ({
    progress: this.progressTransport(),
    accessToken: this.activeAccessToken(),
    endpoint: resolveApiUrl(this.env.apiBaseUrl, '/uploads/hybrid'),
    cancelUrlTemplate: resolveApiUrl(this.env.apiBaseUrl, '/uploads/{jobId}/cancel'),
  }));

  constructor() {
    void handleMsalPopupOrIframeBridge();

    if (this.initialParams.authError && typeof window !== 'undefined' && window.history?.replaceState) {
      const cleaned = new URL(window.location.href);
      cleaned.searchParams.delete('authError');
      window.history.replaceState(null, '', cleaned.toString());
    }

    if (this.mode() === 'live') {
      this.initializeSession();
    }

    inject(DestroyRef).onDestroy(() => {
      clearInterval(this.timer);
      this.sessionController?.abort();
    });
  }

  protected setMode(nextMode: WorkbenchMode): void {
    this.mode.set(nextMode);
    if (nextMode === 'live' && this.session() === 'idle') {
      this.initializeSession();
    }
  }

  protected initializeSession(): void {
    this.sessionController?.abort();
    const controller = new AbortController();
    this.sessionController = controller;
    this.session.set('loading');
    this.authError.set(null);

    void (async () => {
      try {
        const serverConfig = await fetchServerAuthConfig(this.env.apiBaseUrl, controller.signal);
        const capabilities = resolveAuthCapabilities(
          this.env,
          serverConfig,
          this.initialParams.requestedAuthMode,
        );

        this.authModes.set(capabilities.availableModes);
        this.msalConfigured.set(capabilities.msalConfig !== null);

        if (capabilities.msalConfig) {
          const nextKey = `${capabilities.msalConfig.tenantId}|${capabilities.msalConfig.clientId}|${capabilities.msalConfig.apiScope}`;
          if (nextKey !== this.msalConfigKey || !this.msalController) {
            this.msalController = createMsalAuthController(capabilities.msalConfig);
            this.msalConfigKey = nextKey;
          }
        } else {
          this.msalController = undefined;
          this.msalConfigKey = '';
        }

        await this.activateAuthMode(capabilities.defaultMode, controller.signal);
      } catch {
        if (!controller.signal.aborted) {
          this.session.set('error');
        }
      }
    })();
  }

  protected switchAuthMode(nextMode: ActiveAuthMode): void {
    this.sessionController?.abort();
    const controller = new AbortController();
    this.sessionController = controller;
    void this.activateAuthMode(nextMode, controller.signal);
  }

  protected async signIn(): Promise<void> {
    if (this.authMode() === 'bff') {
      if (typeof window !== 'undefined') {
        window.location.assign(buildBffLoginUrl(this.env.apiBaseUrl, '/?mode=live&authMode=bff'));
      }
      return;
    }

    if (this.authMode() === 'msal') {
      if (!this.msalController) {
        this.authError.set(
          'MSAL configuration is incomplete. Set Entra Tenant ID, Frontend Client ID, and API Scope.',
        );
        return;
      }

      this.authBusy.set(true);
      this.authError.set(null);
      try {
        const msalUser = await this.msalController.signIn();
        const verified = await fetchAuthSession(this.env.apiBaseUrl, undefined, () =>
          this.msalController!.getAccessToken(),
        );
        if (verified.authenticated) {
          this.userDisplayName.set(
            verified.displayName ?? msalUser.displayName ?? verified.userId ?? null,
          );
          this.session.set('ready');
        } else {
          this.session.set('unauthenticated');
          this.authError.set(
            'UploadApi rejected the MSAL Bearer token. Check Entra:FrontendClientId, Entra:RequiredScope, and API permissions.',
          );
        }
      } catch (error) {
        this.session.set('unauthenticated');
        this.authError.set(
          error instanceof Error ? error.message : 'Microsoft Entra ID sign-in failed.',
        );
      } finally {
        this.authBusy.set(false);
      }
    }
  }

  protected async signOut(): Promise<void> {
    this.authBusy.set(true);
    this.authError.set(null);
    try {
      if (this.authMode() === 'bff') {
        await logoutBffSession(this.env.apiBaseUrl);
      } else if (this.authMode() === 'msal' && this.msalController) {
        await this.msalController.signOut();
      }
      this.userDisplayName.set(null);
      this.session.set('unauthenticated');
    } catch (error) {
      this.authError.set(error instanceof Error ? error.message : 'Sign-out failed.');
    } finally {
      this.authBusy.set(false);
    }
  }

  private async activateAuthMode(targetMode: ActiveAuthMode, signal: AbortSignal): Promise<void> {
    this.authMode.set(targetMode);
    this.userDisplayName.set(null);
    this.authError.set(null);

    if (targetMode === 'demo') {
      this.session.set('loading');
      try {
        const ok = await connectDemoSession(this.env.apiBaseUrl, signal);
        if (!signal.aborted) {
          this.session.set(ok ? 'ready' : 'error');
        }
      } catch {
        if (!signal.aborted) {
          this.session.set('error');
        }
      }
      return;
    }

    if (targetMode === 'bff') {
      this.session.set('loading');
      try {
        const info = await fetchAuthSession(this.env.apiBaseUrl, signal);
        if (!signal.aborted) {
          if (info.authenticated) {
            this.userDisplayName.set(info.displayName ?? info.userId);
            this.session.set('ready');
          } else {
            this.session.set('unauthenticated');
          }
        }
      } catch {
        if (!signal.aborted) {
          this.session.set('error');
        }
      }
      return;
    }

    if (!this.msalController) {
      this.session.set('unauthenticated');
      this.authError.set(
        'MSAL requires Entra Tenant ID, Frontend Client ID, and API Scope in runtime configuration.',
      );
      return;
    }

    const user = this.msalController.getActiveUser();
    if (user.authenticated) {
      this.userDisplayName.set(user.displayName ?? user.userId);
      this.session.set('ready');
    } else {
      this.session.set('unauthenticated');
    }
  }

  protected toggleSimulation(): void {
    if (this.playing()) {
      this.stopSimulation();
      return;
    }
    this.playing.set(true);
    this.timer = setInterval(() => {
      this.elapsed.update((time) => Math.min(time + 250, demoDuration));
      if (this.finished()) this.stopSimulation();
    }, 250);
  }

  protected resetSimulation(): void {
    this.stopSimulation();
    this.elapsed.set(0);
  }

  private stopSimulation(): void {
    clearInterval(this.timer);
    this.timer = undefined;
    this.playing.set(false);
  }
}
