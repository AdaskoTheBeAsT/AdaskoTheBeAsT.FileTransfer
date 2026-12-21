import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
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
  TransportChoice,
  UploadJobStatusResult,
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

export function FileTransferWorkbench({
  layout,
  frameworkLabel = 'React',
  title,
  description,
}: {
  layout: Layout;
  frameworkLabel?: string;
  title?: string;
  description?: string;
}) {
  const env = useMemo(() => getRuntimeEnvConfig(), []);
  const initialParams = useMemo(() => readInitialWorkbenchParams(), []);
  const layoutInfo = useMemo(() => getLayoutDefinition(layout), [layout]);

  const [mode, setMode] = useState<WorkbenchMode>(initialParams.initialMode);
  const [session, setSession] = useState<SessionState>('idle');
  const [authModes, setAuthModes] = useState<ActiveAuthMode[]>(['demo']);
  const [authMode, setAuthMode] = useState<ActiveAuthMode>('demo');
  const [userDisplayName, setUserDisplayName] = useState<string | null>(null);
  const [authError, setAuthError] = useState<string | null>(
    initialParams.authError
      ? `Microsoft Entra ID sign-in failed (${initialParams.authError}). Verify redirect URIs, tenant ID, and client credentials.`
      : null,
  );
  const [authBusy, setAuthBusy] = useState(false);
  const [msalConfigured, setMsalConfigured] = useState(false);
  const [transport, setTransport] = useState<TransportChoice>(env.defaultTransport);
  const [route, setRoute] = useState<UploadRouteKey>('streaming');
  const [outcome, setOutcome] = useState<UploadResult | UploadJobStatusResult | undefined>();
  const [liveState, setLiveState] = useState<LiveBatchState>({
    files: [],
    events: [],
    nextEventSeq: 1,
  });

  const [elapsed, setElapsed] = useState(0);
  const [playing, setPlaying] = useState(false);
  const finished = elapsed >= demoDuration;
  const simFiles = useMemo(() => demoFiles(elapsed), [elapsed]);
  const simEvents = useMemo(() => demoActivityEvents(elapsed), [elapsed]);
  const sessionAbort = useRef<AbortController | null>(null);
  const msalRef = useRef<MsalAuthController | null>(null);
  const msalKeyRef = useRef('');

  useEffect(() => {
    void handleMsalPopupOrIframeBridge();

    if (initialParams.authError && typeof window !== 'undefined' && window.history?.replaceState) {
      const cleaned = new URL(window.location.href);
      cleaned.searchParams.delete('authError');
      window.history.replaceState(null, '', cleaned.toString());
    }
  }, [initialParams.authError]);

  useEffect(() => {
    if (!playing || finished) return;
    const interval = setInterval(
      () => setElapsed((time) => Math.min(time + 250, demoDuration)),
      250,
    );
    return () => clearInterval(interval);
  }, [playing, finished]);

  useEffect(() => () => sessionAbort.current?.abort(), []);

  const activateAuthMode = useCallback(
    async (targetMode: ActiveAuthMode, signal: AbortSignal) => {
      setAuthMode(targetMode);
      setUserDisplayName(null);
      setAuthError(null);

      if (targetMode === 'demo') {
        setSession('loading');
        try {
          const ok = await connectDemoSession(env.apiBaseUrl, signal);
          if (!signal.aborted) {
            setSession(ok ? 'ready' : 'error');
          }
        } catch {
          if (!signal.aborted) setSession('error');
        }
        return;
      }

      if (targetMode === 'bff') {
        setSession('loading');
        try {
          const info = await fetchAuthSession(env.apiBaseUrl, signal);
          if (!signal.aborted) {
            if (info.authenticated) {
              setUserDisplayName(info.displayName ?? info.userId);
              setSession('ready');
            } else {
              setSession('unauthenticated');
            }
          }
        } catch {
          if (!signal.aborted) setSession('error');
        }
        return;
      }

      if (!msalRef.current) {
        setSession('unauthenticated');
        setAuthError(
          'MSAL requires Entra Tenant ID, Frontend Client ID, and API Scope in runtime configuration.',
        );
        return;
      }

      const user = msalRef.current.getActiveUser();
      if (user.authenticated) {
        setUserDisplayName(user.displayName ?? user.userId);
        setSession('ready');
      } else {
        setSession('unauthenticated');
      }
    },
    [env.apiBaseUrl],
  );

  const initializeSession = useCallback(() => {
    sessionAbort.current?.abort();
    const controller = new AbortController();
    sessionAbort.current = controller;
    setSession('loading');
    setAuthError(null);

    void (async () => {
      try {
        const serverConfig = await fetchServerAuthConfig(env.apiBaseUrl, controller.signal);
        const capabilities = resolveAuthCapabilities(
          env,
          serverConfig,
          initialParams.requestedAuthMode,
        );

        setAuthModes(capabilities.availableModes);
        setMsalConfigured(capabilities.msalConfig !== null);

        if (capabilities.msalConfig) {
          const nextKey = `${capabilities.msalConfig.tenantId}|${capabilities.msalConfig.clientId}|${capabilities.msalConfig.apiScope}`;
          if (nextKey !== msalKeyRef.current || !msalRef.current) {
            msalRef.current = createMsalAuthController(capabilities.msalConfig);
            msalKeyRef.current = nextKey;
          }
        } else {
          msalRef.current = null;
          msalKeyRef.current = '';
        }

        await activateAuthMode(capabilities.defaultMode, controller.signal);
      } catch {
        if (!controller.signal.aborted) setSession('error');
      }
    })();
  }, [activateAuthMode, env, initialParams.requestedAuthMode]);

  useEffect(() => {
    if (initialParams.initialMode === 'live') {
      initializeSession();
    }
  }, [initialParams.initialMode, initializeSession]);

  const handleModeChange = (nextMode: WorkbenchMode) => {
    setMode(nextMode);
    if (nextMode === 'live' && session === 'idle') {
      initializeSession();
    }
  };

  const handleAuthModeSwitch = (nextMode: ActiveAuthMode) => {
    sessionAbort.current?.abort();
    const controller = new AbortController();
    sessionAbort.current = controller;
    void activateAuthMode(nextMode, controller.signal);
  };

  const handleSignIn = async () => {
    if (authMode === 'bff') {
      if (typeof window !== 'undefined') {
        window.location.assign(buildBffLoginUrl(env.apiBaseUrl, '/?mode=live&authMode=bff'));
      }
      return;
    }

    if (authMode === 'msal') {
      const msal = msalRef.current;
      if (!msal) {
        setAuthError(
          'MSAL configuration is incomplete. Set Entra Tenant ID, Frontend Client ID, and API Scope.',
        );
        return;
      }

      setAuthBusy(true);
      setAuthError(null);
      try {
        const msalUser = await msal.signIn();
        const verified = await fetchAuthSession(env.apiBaseUrl, undefined, () =>
          msal.getAccessToken(),
        );
        if (verified.authenticated) {
          setUserDisplayName(verified.displayName ?? msalUser.displayName ?? verified.userId);
          setSession('ready');
        } else {
          setSession('unauthenticated');
          setAuthError(
            'UploadApi rejected the MSAL Bearer token. Check Entra:FrontendClientId, Entra:RequiredScope, and API permissions.',
          );
        }
      } catch (error) {
        setSession('unauthenticated');
        setAuthError(error instanceof Error ? error.message : 'Microsoft Entra ID sign-in failed.');
      } finally {
        setAuthBusy(false);
      }
    }
  };

  const handleSignOut = async () => {
    setAuthBusy(true);
    setAuthError(null);
    try {
      if (authMode === 'bff') {
        await logoutBffSession(env.apiBaseUrl);
      } else if (authMode === 'msal' && msalRef.current) {
        await msalRef.current.signOut();
      }
      setUserDisplayName(null);
      setSession('unauthenticated');
    } catch (error) {
      setAuthError(error instanceof Error ? error.message : 'Sign-out failed.');
    } finally {
      setAuthBusy(false);
    }
  };

  const activeAccessToken = useMemo<(() => Promise<string>) | undefined>(() => {
    if (authMode === 'msal' && session === 'ready' && msalRef.current) {
      const controller = msalRef.current;
      return () => controller.getAccessToken();
    }
    return undefined;
  }, [authMode, session]);

  const progress = useMemo<UploadProgressTransport | undefined>(() => {
    if (transport === 'sse') {
      return createSseProgressTransport(
        resolveApiUrl(env.apiBaseUrl, '/events/uploads'),
        activeAccessToken,
      );
    }
    if (transport === 'signalr') {
      return createSignalRProgressTransport(
        resolveApiUrl(env.apiBaseUrl, '/hubs/uploads'),
        activeAccessToken,
      );
    }
    return undefined;
  }, [activeAccessToken, env.apiBaseUrl, transport]);

  const cancelUrlTemplate = resolveApiUrl(env.apiBaseUrl, '/uploads/{jobId}/cancel');

  const sessionStatusText = useMemo(() => {
    if (session === 'loading') {
      return 'Checking UploadApi authentication configuration…';
    }
    if (session === 'error') {
      return 'Could not reach UploadApi. Ensure samples/UploadApi is running and retry.';
    }
    if (session === 'unauthenticated') {
      if (authMode === 'msal') {
        return 'Microsoft Entra ID (SPA MSAL PKCE) · Sign in to acquire an in-memory JWT Bearer token.';
      }
      return 'Microsoft Entra ID (BFF OIDC Cookie) · Sign in to start uploading.';
    }
    if (session === 'ready') {
      if (authMode === 'bff') {
        return `Signed in via Entra ID BFF Cookie as ${userDisplayName ?? 'authenticated user'} · Ready to upload.`;
      }
      if (authMode === 'msal') {
        return `Signed in via Entra ID MSAL PKCE (in-memory Bearer token) as ${userDisplayName ?? 'authenticated user'} · Ready to upload.`;
      }
      return 'Demo session active · Pick a notification transport and upload route below.';
    }
    return 'Preparing session…';
  }, [authMode, session, userDisplayName]);

  return (
    <main className="upload-progress ft-workbench">
      <header className="ft-header">
        <div className="ft-header-top">
          <p className="ft-eyebrow">
            ADASKOTHEBEAST · {frameworkLabel} · {layoutInfo.appName}
          </p>
          <div className="ft-mode-switch" role="group" aria-label="Workspace mode">
            <button
              type="button"
              aria-pressed={mode === 'simulation'}
              onClick={() => handleModeChange('simulation')}
            >
              Simulated batch
            </button>
            <button
              type="button"
              aria-pressed={mode === 'live'}
              onClick={() => handleModeChange('live')}
            >
              Live Upload API
            </button>
          </div>
        </div>
        <h1>{title || layoutInfo.label}</h1>
        <p className="ft-subtitle">{description || layoutInfo.description}</p>
      </header>

      {mode === 'simulation' ? (
        <>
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
            files={simFiles}
            events={simEvents}
            initialLayout={layout}
            showToolbar={false}
          />
        </>
      ) : (
        <>
          <div className="ft-live-shell">
            <div className="ft-card">
              <div className="ft-session-bar">
                <div>
                  <h2>Live Upload API Connection</h2>
                  <p className="ft-status-banner" role="status">
                    {sessionStatusText}
                  </p>
                </div>
                <div className="upload-actions">
                  {session === 'unauthenticated' && authMode === 'bff' && (
                    <button type="button" disabled={authBusy} onClick={() => void handleSignIn()}>
                      Sign in with Microsoft Entra ID (BFF)
                    </button>
                  )}
                  {session === 'unauthenticated' && authMode === 'msal' && (
                    <button
                      type="button"
                      disabled={authBusy || !msalConfigured}
                      onClick={() => void handleSignIn()}
                    >
                      Sign in with Microsoft Entra ID (MSAL)
                    </button>
                  )}
                  {session === 'ready' && authMode !== 'demo' && (
                    <button type="button" disabled={authBusy} onClick={() => void handleSignOut()}>
                      Sign out
                    </button>
                  )}
                  {session === 'error' && (
                    <button type="button" onClick={initializeSession}>
                      Retry connection
                    </button>
                  )}
                </div>
              </div>

              {authError && (
                <p role="alert" className="ft-alert" style={{ marginTop: 10 }}>
                  {authError}
                </p>
              )}

              {authModes.length > 1 && (
                <fieldset className="ft-fieldset" style={{ marginTop: 12 }}>
                  <legend>Authentication mode</legend>
                  <label>
                    <input
                      type="radio"
                      name="ft-auth-mode"
                      value="bff"
                      checked={authMode === 'bff'}
                      onChange={() => handleAuthModeSwitch('bff')}
                    />
                    BFF OIDC Cookie (<code>HttpOnly</code>, <code>SameSite=Strict</code>)
                  </label>
                  <label>
                    <input
                      type="radio"
                      name="ft-auth-mode"
                      value="msal"
                      checked={authMode === 'msal'}
                      onChange={() => handleAuthModeSwitch('msal')}
                    />
                    SPA MSAL PKCE + JWT Bearer (in-memory token)
                  </label>
                </fieldset>
              )}

              <fieldset className="ft-fieldset" style={{ marginTop: 12 }}>
                <legend>Notification transport</legend>
                <label>
                  <input
                    type="radio"
                    name="ft-transport"
                    value="sse"
                    checked={transport === 'sse'}
                    onChange={() => setTransport('sse')}
                  />
                  SSE (<code>/events/uploads</code>)
                </label>
                <label>
                  <input
                    type="radio"
                    name="ft-transport"
                    value="signalr"
                    checked={transport === 'signalr'}
                    onChange={() => setTransport('signalr')}
                  />
                  SignalR (<code>/hubs/uploads</code>)
                </label>
                <label>
                  <input
                    type="radio"
                    name="ft-transport"
                    value="none"
                    checked={transport === 'none'}
                    onChange={() => setTransport('none')}
                  />
                  None (HTTP / polling only)
                </label>
              </fieldset>
            </div>

            <div className="ft-card">
              <div className="ft-route-tabs" role="group" aria-label="Upload route">
                <button
                  type="button"
                  aria-pressed={route === 'buffered'}
                  onClick={() => setRoute('buffered')}
                >
                  Buffered form
                </button>
                <button
                  type="button"
                  aria-pressed={route === 'streaming'}
                  onClick={() => setRoute('streaming')}
                >
                  Streaming multipart
                </button>
                <button
                  type="button"
                  aria-pressed={route === 'async'}
                  onClick={() => setRoute('async')}
                >
                  Async Mode 2A
                </button>
                <button
                  type="button"
                  aria-pressed={route === 'hybrid'}
                  onClick={() => setRoute('hybrid')}
                >
                  Hybrid threshold
                </button>
              </div>

              {route === 'buffered' && (
                <>
                  <h2>Buffered form</h2>
                  <p>
                    ASP.NET Core IFormFile · <code>/uploads/form</code>
                  </p>
                  <BufferedUpload
                    progress={progress}
                    accessToken={activeAccessToken}
                    endpoint={resolveApiUrl(env.apiBaseUrl, '/uploads/form')}
                    showInlineList={false}
                    onUploaded={setOutcome}
                    onLiveStateChange={setLiveState}
                  />
                </>
              )}
              {route === 'streaming' && (
                <>
                  <h2>Streaming multipart</h2>
                  <p>
                    File-size manifest · <code>/uploads/stream</code>
                  </p>
                  <MultipartUpload
                    progress={progress}
                    accessToken={activeAccessToken}
                    endpoint={resolveApiUrl(env.apiBaseUrl, '/uploads/stream')}
                    showInlineList={false}
                    onUploaded={setOutcome}
                    onLiveStateChange={setLiveState}
                  />
                </>
              )}
              {route === 'async' && (
                <>
                  <h2>Async Mode 2A</h2>
                  <p>
                    202 Accepted · Quarantine &amp; background scan · <code>/uploads/async</code>
                  </p>
                  <AsyncUpload
                    progress={progress}
                    accessToken={activeAccessToken}
                    endpoint={resolveApiUrl(env.apiBaseUrl, '/uploads/async')}
                    cancelUrlTemplate={cancelUrlTemplate}
                    showInlineList={false}
                    onCompleted={setOutcome}
                    onLiveStateChange={setLiveState}
                  />
                </>
              )}
              {route === 'hybrid' && (
                <>
                  <h2>Hybrid threshold</h2>
                  <p>
                    Small sync (200) · Large async (202) · <code>/uploads/hybrid</code>
                  </p>
                  <HybridUpload
                    progress={progress}
                    accessToken={activeAccessToken}
                    endpoint={resolveApiUrl(env.apiBaseUrl, '/uploads/hybrid')}
                    cancelUrlTemplate={cancelUrlTemplate}
                    showInlineList={false}
                    onCompleted={setOutcome}
                    onLiveStateChange={setLiveState}
                  />
                </>
              )}
            </div>

            {outcome && (
              <p role="status" className="ft-receipt">
                {describeUploadOutcome(outcome)}
              </p>
            )}
          </div>

          <UploadProgressPage
            files={liveState.files}
            events={liveState.events}
            initialLayout={layout}
            showToolbar={false}
          />
        </>
      )}
    </main>
  );
}
