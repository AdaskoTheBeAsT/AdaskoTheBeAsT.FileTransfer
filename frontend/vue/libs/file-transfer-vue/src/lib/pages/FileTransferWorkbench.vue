<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref } from 'vue';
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
import AsyncUpload from '../organisms/AsyncUpload.vue';
import BufferedUpload from '../organisms/BufferedUpload.vue';
import HybridUpload from '../organisms/HybridUpload.vue';
import MultipartUpload from '../organisms/MultipartUpload.vue';
import UploadProgressPage from './UploadProgressPage.vue';

type WorkbenchMode = 'simulation' | 'live';
type SessionState = 'idle' | 'loading' | 'unauthenticated' | 'ready' | 'error';

const props = withDefaults(
  defineProps<{
    layout: Layout;
    frameworkLabel?: string;
    title?: string;
    description?: string;
  }>(),
  {
    frameworkLabel: 'Vue',
    title: '',
    description: '',
  },
);

const env = getRuntimeEnvConfig();
const initialParams = readInitialWorkbenchParams();
const layoutInfo = computed(() => getLayoutDefinition(props.layout));
const mode = ref<WorkbenchMode>(initialParams.initialMode);
const session = ref<SessionState>('idle');
const authModes = ref<ActiveAuthMode[]>(['demo']);
const authMode = ref<ActiveAuthMode>('demo');
const userDisplayName = ref<string | null>(null);
const authError = ref<string | null>(
  initialParams.authError
    ? `Microsoft Entra ID sign-in failed (${initialParams.authError}). Verify redirect URIs, tenant ID, and client credentials.`
    : null,
);
const authBusy = ref(false);
const msalConfigured = ref(false);
const transport = ref<TransportChoice>(env.defaultTransport);
const route = ref<UploadRouteKey>('streaming');
const outcome = ref<UploadResult | UploadJobStatusResult | undefined>(undefined);
const liveState = ref<LiveBatchState>({ files: [], events: [], nextEventSeq: 1 });

const elapsed = ref(0);
const playing = ref(false);
const finished = computed(() => elapsed.value >= demoDuration);
const simFiles = computed(() => demoFiles(elapsed.value));
const simEvents = computed(() => demoActivityEvents(elapsed.value));

let timer: ReturnType<typeof setInterval> | undefined;
let sessionController: AbortController | undefined;
let msalController: MsalAuthController | undefined;
let msalConfigKey = '';

const sessionStatusText = computed(() => {
  const state = session.value;
  const activeMode = authMode.value;
  const user = userDisplayName.value;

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

const activeAccessToken = computed<(() => Promise<string>) | undefined>(() => {
  if (authMode.value === 'msal' && session.value === 'ready' && msalController) {
    const controller = msalController;
    return () => controller.getAccessToken();
  }
  return undefined;
});

const progressTransport = computed<UploadProgressTransport | undefined>(() => {
  const tokenProvider = activeAccessToken.value;
  if (transport.value === 'sse') {
    return createSseProgressTransport(
      resolveApiUrl(env.apiBaseUrl, '/events/uploads'),
      tokenProvider,
    );
  }
  if (transport.value === 'signalr') {
    return createSignalRProgressTransport(
      resolveApiUrl(env.apiBaseUrl, '/hubs/uploads'),
      tokenProvider,
    );
  }
  return undefined;
});

const bufferedOptions = computed<UploadOptions>(() => ({
  progress: progressTransport.value,
  accessToken: activeAccessToken.value,
  endpoint: resolveApiUrl(env.apiBaseUrl, '/uploads/form'),
}));

const streamingOptions = computed<UploadOptions>(() => ({
  progress: progressTransport.value,
  accessToken: activeAccessToken.value,
  endpoint: resolveApiUrl(env.apiBaseUrl, '/uploads/stream'),
}));

const asyncOptions = computed<AsyncUploadOptions>(() => ({
  progress: progressTransport.value,
  accessToken: activeAccessToken.value,
  endpoint: resolveApiUrl(env.apiBaseUrl, '/uploads/async'),
  cancelUrlTemplate: resolveApiUrl(env.apiBaseUrl, '/uploads/{jobId}/cancel'),
}));

const hybridOptions = computed<AsyncUploadOptions>(() => ({
  progress: progressTransport.value,
  accessToken: activeAccessToken.value,
  endpoint: resolveApiUrl(env.apiBaseUrl, '/uploads/hybrid'),
  cancelUrlTemplate: resolveApiUrl(env.apiBaseUrl, '/uploads/{jobId}/cancel'),
}));

async function activateAuthMode(targetMode: ActiveAuthMode, signal: AbortSignal) {
  authMode.value = targetMode;
  userDisplayName.value = null;
  authError.value = null;

  if (targetMode === 'demo') {
    session.value = 'loading';
    try {
      const ok = await connectDemoSession(env.apiBaseUrl, signal);
      if (!signal.aborted) {
        session.value = ok ? 'ready' : 'error';
      }
    } catch {
      if (!signal.aborted) session.value = 'error';
    }
    return;
  }

  if (targetMode === 'bff') {
    session.value = 'loading';
    try {
      const info = await fetchAuthSession(env.apiBaseUrl, signal);
      if (!signal.aborted) {
        if (info.authenticated) {
          userDisplayName.value = info.displayName ?? info.userId;
          session.value = 'ready';
        } else {
          session.value = 'unauthenticated';
        }
      }
    } catch {
      if (!signal.aborted) session.value = 'error';
    }
    return;
  }

  if (!msalController) {
    session.value = 'unauthenticated';
    authError.value =
      'MSAL requires Entra Tenant ID, Frontend Client ID, and API Scope in runtime configuration.';
    return;
  }

  const user = msalController.getActiveUser();
  if (user.authenticated) {
    userDisplayName.value = user.displayName ?? user.userId;
    session.value = 'ready';
  } else {
    session.value = 'unauthenticated';
  }
}

function initializeSession() {
  sessionController?.abort();
  const controller = new AbortController();
  sessionController = controller;
  session.value = 'loading';
  authError.value = null;

  void (async () => {
    try {
      const serverConfig = await fetchServerAuthConfig(env.apiBaseUrl, controller.signal);
      const capabilities = resolveAuthCapabilities(
        env,
        serverConfig,
        initialParams.requestedAuthMode,
      );

      authModes.value = capabilities.availableModes;
      msalConfigured.value = capabilities.msalConfig !== null;

      if (capabilities.msalConfig) {
        const nextKey = `${capabilities.msalConfig.tenantId}|${capabilities.msalConfig.clientId}|${capabilities.msalConfig.apiScope}`;
        if (nextKey !== msalConfigKey || !msalController) {
          msalController = createMsalAuthController(capabilities.msalConfig);
          msalConfigKey = nextKey;
        }
      } else {
        msalController = undefined;
        msalConfigKey = '';
      }

      await activateAuthMode(capabilities.defaultMode, controller.signal);
    } catch {
      if (!controller.signal.aborted) session.value = 'error';
    }
  })();
}

function switchAuthMode(nextMode: ActiveAuthMode) {
  sessionController?.abort();
  const controller = new AbortController();
  sessionController = controller;
  void activateAuthMode(nextMode, controller.signal);
}

async function signIn() {
  if (authMode.value === 'bff') {
    if (typeof window !== 'undefined') {
      window.location.assign(buildBffLoginUrl(env.apiBaseUrl, '/?mode=live&authMode=bff'));
    }
    return;
  }

  if (authMode.value === 'msal') {
    if (!msalController) {
      authError.value =
        'MSAL configuration is incomplete. Set Entra Tenant ID, Frontend Client ID, and API Scope.';
      return;
    }

    authBusy.value = true;
    authError.value = null;
    try {
      const controller = msalController;
      const msalUser = await controller.signIn();
      const verified = await fetchAuthSession(env.apiBaseUrl, undefined, () =>
        controller.getAccessToken(),
      );
      if (verified.authenticated) {
        userDisplayName.value = verified.displayName ?? msalUser.displayName ?? verified.userId;
        session.value = 'ready';
      } else {
        session.value = 'unauthenticated';
        authError.value =
          'UploadApi rejected the MSAL Bearer token. Check Entra:FrontendClientId, Entra:RequiredScope, and API permissions.';
      }
    } catch (error) {
      session.value = 'unauthenticated';
      authError.value =
        error instanceof Error ? error.message : 'Microsoft Entra ID sign-in failed.';
    } finally {
      authBusy.value = false;
    }
  }
}

async function signOut() {
  authBusy.value = true;
  authError.value = null;
  try {
    if (authMode.value === 'bff') {
      await logoutBffSession(env.apiBaseUrl);
    } else if (authMode.value === 'msal' && msalController) {
      await msalController.signOut();
    }
    userDisplayName.value = null;
    session.value = 'unauthenticated';
  } catch (error) {
    authError.value = error instanceof Error ? error.message : 'Sign-out failed.';
  } finally {
    authBusy.value = false;
  }
}

function setMode(nextMode: WorkbenchMode) {
  mode.value = nextMode;
  if (nextMode === 'live' && session.value === 'idle') {
    initializeSession();
  }
}

function stopSimulation() {
  clearInterval(timer);
  timer = undefined;
  playing.value = false;
}

function toggleSimulation() {
  if (playing.value) {
    stopSimulation();
    return;
  }
  playing.value = true;
  timer = setInterval(() => {
    elapsed.value = Math.min(elapsed.value + 250, demoDuration);
    if (finished.value) stopSimulation();
  }, 250);
}

function resetSimulation() {
  stopSimulation();
  elapsed.value = 0;
}

onMounted(() => {
  void handleMsalPopupOrIframeBridge();

  if (initialParams.authError && typeof window !== 'undefined' && window.history?.replaceState) {
    const cleaned = new URL(window.location.href);
    cleaned.searchParams.delete('authError');
    window.history.replaceState(null, '', cleaned.toString());
  }

  if (mode.value === 'live') {
    initializeSession();
  }
});

onBeforeUnmount(() => {
  stopSimulation();
  sessionController?.abort();
});
</script>

<template>
  <main class="upload-progress ft-workbench">
    <header class="ft-header">
      <div class="ft-header-top">
        <p class="ft-eyebrow">
          ADASKOTHEBEAST · {{ frameworkLabel }} · {{ layoutInfo.appName }}
        </p>
        <div class="ft-mode-switch" role="group" aria-label="Workspace mode">
          <button
            type="button"
            :aria-pressed="mode === 'simulation'"
            @click="setMode('simulation')"
          >
            Simulated batch
          </button>
          <button type="button" :aria-pressed="mode === 'live'" @click="setMode('live')">
            Live Upload API
          </button>
        </div>
      </div>
      <h1>{{ title || layoutInfo.label }}</h1>
      <p class="ft-subtitle">{{ description || layoutInfo.description }}</p>
    </header>

    <template v-if="mode === 'simulation'">
      <div class="up-demo-controls" role="group" aria-label="Demo controls">
        <button type="button" :disabled="finished" @click="toggleSimulation">
          {{ finished ? 'Simulation complete' : playing ? 'Pause simulation' : 'Play simulation' }}
        </button>
        <button type="button" @click="resetSimulation">Reset</button>
      </div>
      <UploadProgressPage
        :files="simFiles"
        :events="simEvents"
        :initial-layout="layout"
        :show-toolbar="false"
      />
    </template>

    <template v-else>
      <div class="ft-live-shell">
        <div class="ft-card">
          <div class="ft-session-bar">
            <div>
              <h2>Live Upload API Connection</h2>
              <p class="ft-status-banner" role="status">{{ sessionStatusText }}</p>
            </div>
            <div class="upload-actions">
              <button
                v-if="session === 'unauthenticated' && authMode === 'bff'"
                type="button"
                :disabled="authBusy"
                @click="signIn"
              >
                Sign in with Microsoft Entra ID (BFF)
              </button>
              <button
                v-if="session === 'unauthenticated' && authMode === 'msal'"
                type="button"
                :disabled="authBusy || !msalConfigured"
                @click="signIn"
              >
                Sign in with Microsoft Entra ID (MSAL)
              </button>
              <button
                v-if="session === 'ready' && authMode !== 'demo'"
                type="button"
                :disabled="authBusy"
                @click="signOut"
              >
                Sign out
              </button>
              <button v-if="session === 'error'" type="button" @click="initializeSession">
                Retry connection
              </button>
            </div>
          </div>

          <p v-if="authError" role="alert" class="ft-alert" style="margin-top: 10px">
            {{ authError }}
          </p>

          <fieldset v-if="authModes.length > 1" class="ft-fieldset" style="margin-top: 12px">
            <legend>Authentication mode</legend>
            <label>
              <input
                type="radio"
                name="ft-auth-mode"
                value="bff"
                :checked="authMode === 'bff'"
                @change="switchAuthMode('bff')"
              />
              BFF OIDC Cookie (<code>HttpOnly</code>, <code>SameSite=Strict</code>)
            </label>
            <label>
              <input
                type="radio"
                name="ft-auth-mode"
                value="msal"
                :checked="authMode === 'msal'"
                @change="switchAuthMode('msal')"
              />
              SPA MSAL PKCE + JWT Bearer (in-memory token)
            </label>
          </fieldset>

          <fieldset class="ft-fieldset" style="margin-top: 12px">
            <legend>Notification transport</legend>
            <label>
              <input
                type="radio"
                name="ft-transport"
                value="sse"
                :checked="transport === 'sse'"
                @change="transport = 'sse'"
              />
              SSE (<code>/events/uploads</code>)
            </label>
            <label>
              <input
                type="radio"
                name="ft-transport"
                value="signalr"
                :checked="transport === 'signalr'"
                @change="transport = 'signalr'"
              />
              SignalR (<code>/hubs/uploads</code>)
            </label>
            <label>
              <input
                type="radio"
                name="ft-transport"
                value="none"
                :checked="transport === 'none'"
                @change="transport = 'none'"
              />
              None (HTTP / polling only)
            </label>
          </fieldset>
        </div>

        <div class="ft-card">
          <div class="ft-route-tabs" role="group" aria-label="Upload route">
            <button
              type="button"
              :aria-pressed="route === 'buffered'"
              @click="route = 'buffered'"
            >
              Buffered form
            </button>
            <button
              type="button"
              :aria-pressed="route === 'streaming'"
              @click="route = 'streaming'"
            >
              Streaming multipart
            </button>
            <button type="button" :aria-pressed="route === 'async'" @click="route = 'async'">
              Async Mode 2A
            </button>
            <button type="button" :aria-pressed="route === 'hybrid'" @click="route = 'hybrid'">
              Hybrid threshold
            </button>
          </div>

          <template v-if="route === 'buffered'">
            <h2>Buffered form</h2>
            <p>ASP.NET Core IFormFile · <code>/uploads/form</code></p>
            <BufferedUpload
              :options="bufferedOptions"
              :show-inline-list="false"
              @uploaded="outcome = $event"
              @live-state-change="liveState = $event"
            />
          </template>
          <template v-else-if="route === 'streaming'">
            <h2>Streaming multipart</h2>
            <p>File-size manifest · <code>/uploads/stream</code></p>
            <MultipartUpload
              :options="streamingOptions"
              :show-inline-list="false"
              @uploaded="outcome = $event"
              @live-state-change="liveState = $event"
            />
          </template>
          <template v-else-if="route === 'async'">
            <h2>Async Mode 2A</h2>
            <p>202 Accepted · Quarantine &amp; background scan · <code>/uploads/async</code></p>
            <AsyncUpload
              :options="asyncOptions"
              :show-inline-list="false"
              @completed="outcome = $event"
              @live-state-change="liveState = $event"
            />
          </template>
          <template v-else>
            <h2>Hybrid threshold</h2>
            <p>Small sync (200) · Large async (202) · <code>/uploads/hybrid</code></p>
            <HybridUpload
              :options="hybridOptions"
              :show-inline-list="false"
              @completed="outcome = $event"
              @live-state-change="liveState = $event"
            />
          </template>
        </div>

        <p v-if="outcome" role="status" class="ft-receipt">{{ describeUploadOutcome(outcome) }}</p>
      </div>

      <UploadProgressPage
        :files="liveState.files"
        :events="liveState.events"
        :initial-layout="layout"
        :show-toolbar="false"
      />
    </template>
  </main>
</template>
