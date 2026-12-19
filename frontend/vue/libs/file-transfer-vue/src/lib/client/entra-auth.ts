import { resolveApiUrl } from './upload-client';
import type { AuthMode, RuntimeEnvConfig } from './upload-client';

export type ActiveAuthMode = 'demo' | 'bff' | 'msal';

export interface ServerAuthConfig {
  entraEnabled: boolean;
  mode: 'demo' | 'both' | 'bffcookie' | 'jwtbearer';
  tenantId: string;
  frontendClientId: string;
  apiScope: string;
}

export interface AuthSessionInfo {
  authenticated: boolean;
  userId: string | null;
  displayName: string | null;
  authenticationType: string | null;
}

export interface MsalConfig {
  tenantId: string;
  clientId: string;
  apiScope: string;
  redirectUri?: string;
}

export interface ResolvedAuthCapabilities {
  entraEnabled: boolean;
  availableModes: ActiveAuthMode[];
  defaultMode: ActiveAuthMode;
  msalConfig: MsalConfig | null;
}

export interface MsalAuthController {
  signIn(): Promise<AuthSessionInfo>;
  signOut(): Promise<void>;
  getAccessToken(): Promise<string>;
  getActiveUser(): AuthSessionInfo;
}

const DEFAULT_DEMO_CONFIG: ServerAuthConfig = {
  entraEnabled: false,
  mode: 'demo',
  tenantId: '',
  frontendClientId: '',
  apiScope: '',
};

const UNAUTHENTICATED_SESSION: AuthSessionInfo = {
  authenticated: false,
  userId: null,
  displayName: null,
  authenticationType: null,
};

export function normalizeServerAuthMode(
  raw: unknown,
  entraEnabled: boolean,
): ServerAuthConfig['mode'] {
  if (!entraEnabled) {
    return 'demo';
  }
  const normalized = typeof raw === 'string' ? raw.trim().toLowerCase() : '';
  if (normalized === 'bffcookie' || normalized === 'bff') {
    return 'bffcookie';
  }
  if (normalized === 'jwtbearer' || normalized === 'msal' || normalized === 'bearer') {
    return 'jwtbearer';
  }
  return 'both';
}

export async function fetchServerAuthConfig(
  apiBaseUrl: string,
  signal?: AbortSignal,
): Promise<ServerAuthConfig> {
  const response = await fetch(resolveApiUrl(apiBaseUrl, '/auth/config'), {
    method: 'GET',
    headers: { Accept: 'application/json' },
    credentials: 'include',
    signal,
  });

  if (response.status === 404) {
    return DEFAULT_DEMO_CONFIG;
  }

  if (!response.ok) {
    throw new Error(`HTTP ${response.status} while loading /auth/config`);
  }

  const raw = (await response.json()) as Partial<ServerAuthConfig>;
  const entraEnabled = Boolean(raw.entraEnabled);
  return {
    entraEnabled,
    mode: normalizeServerAuthMode(raw.mode, entraEnabled),
    tenantId: typeof raw.tenantId === 'string' ? raw.tenantId.trim() : '',
    frontendClientId: typeof raw.frontendClientId === 'string' ? raw.frontendClientId.trim() : '',
    apiScope: typeof raw.apiScope === 'string' ? raw.apiScope.trim() : '',
  };
}

export function resolveAuthCapabilities(
  env: RuntimeEnvConfig,
  server: ServerAuthConfig,
  preferredMode?: string | null,
): ResolvedAuthCapabilities {
  if (!server.entraEnabled) {
    return {
      entraEnabled: false,
      availableModes: ['demo'],
      defaultMode: 'demo',
      msalConfig: null,
    };
  }

  const availableModes: ActiveAuthMode[] = [];
  if (server.mode === 'both' || server.mode === 'bffcookie') {
    availableModes.push('bff');
  }
  if (server.mode === 'both' || server.mode === 'jwtbearer') {
    availableModes.push('msal');
  }
  if (availableModes.length === 0) {
    availableModes.push('bff');
  }

  const tenantId = env.entraTenantId || server.tenantId;
  const clientId = env.entraClientId || server.frontendClientId;
  const apiScope = env.entraApiScope || server.apiScope;
  const msalConfig =
    tenantId && clientId && apiScope
      ? { tenantId, clientId, apiScope }
      : null;

  const parseRequested = (value: string | AuthMode | null | undefined): ActiveAuthMode | null => {
    const normalized = (value ?? '').trim().toLowerCase();
    if (normalized === 'bff' || normalized === 'bffcookie') return 'bff';
    if (normalized === 'msal' || normalized === 'jwtbearer') return 'msal';
    if (normalized === 'demo') return 'demo';
    return null;
  };

  const queryChoice = parseRequested(preferredMode);
  const envChoice = parseRequested(env.authMode);

  let defaultMode: ActiveAuthMode = availableModes[0];
  if (queryChoice && availableModes.includes(queryChoice)) {
    defaultMode = queryChoice;
  } else if (envChoice && availableModes.includes(envChoice)) {
    defaultMode = envChoice;
  }

  return {
    entraEnabled: true,
    availableModes,
    defaultMode,
    msalConfig,
  };
}

export async function connectDemoSession(
  apiBaseUrl: string,
  signal?: AbortSignal,
): Promise<boolean> {
  const response = await fetch(resolveApiUrl(apiBaseUrl, '/demo/session'), {
    method: 'POST',
    headers: { 'X-Upload-Demo': '1' },
    credentials: 'include',
    signal,
  });
  return response.ok;
}

export async function fetchAuthSession(
  apiBaseUrl: string,
  signal?: AbortSignal,
  accessToken?: () => string | Promise<string>,
): Promise<AuthSessionInfo> {
  const headers = new Headers({ Accept: 'application/json' });
  if (accessToken) {
    headers.set('Authorization', `Bearer ${await accessToken()}`);
  }

  const response = await fetch(resolveApiUrl(apiBaseUrl, '/auth/me'), {
    method: 'GET',
    headers,
    credentials: accessToken ? 'omit' : 'include',
    signal,
  });

  if (!response.ok) {
    throw new Error(`HTTP ${response.status} while checking /auth/me`);
  }

  const raw = (await response.json()) as Partial<AuthSessionInfo>;
  return {
    authenticated: Boolean(raw.authenticated),
    userId: typeof raw.userId === 'string' ? raw.userId : null,
    displayName: typeof raw.displayName === 'string' ? raw.displayName : null,
    authenticationType: typeof raw.authenticationType === 'string' ? raw.authenticationType : null,
  };
}

export function buildBffLoginUrl(apiBaseUrl: string, returnUrl = '/?mode=live&authMode=bff'): string {
  const safeReturnUrl =
    returnUrl.startsWith('/') && !returnUrl.startsWith('//')
      ? returnUrl
      : '/?mode=live&authMode=bff';
  return resolveApiUrl(
    apiBaseUrl,
    `/auth/login?returnUrl=${encodeURIComponent(safeReturnUrl)}`,
  );
}

export async function logoutBffSession(
  apiBaseUrl: string,
  signal?: AbortSignal,
): Promise<void> {
  const response = await fetch(resolveApiUrl(apiBaseUrl, '/auth/logout'), {
    method: 'POST',
    headers: { 'X-CSRF': '1' },
    credentials: 'include',
    signal,
  });
  if (!response.ok) {
    throw new Error(`HTTP ${response.status} while signing out`);
  }
}

export function readInitialWorkbenchParams(search?: string): {
  initialMode: 'simulation' | 'live';
  requestedAuthMode: string | null;
  authError: string | null;
} {
  const rawSearch =
    search !== undefined
      ? search
      : typeof window !== 'undefined'
        ? window.location.search
        : '';
  const params = new URLSearchParams(rawSearch);
  const modeParam = (params.get('mode') ?? '').trim().toLowerCase();
  const authModeParam = params.get('authMode')?.trim() || null;
  const authErrorParam = params.get('authError')?.trim() || null;

  return {
    initialMode: modeParam === 'live' || authErrorParam !== null ? 'live' : 'simulation',
    requestedAuthMode: authModeParam,
    authError: authErrorParam,
  };
}

export function hasMsalRedirectCallbackInUrl(
  loc?: Pick<Location, 'hash' | 'search'>,
): boolean {
  const target = loc ?? (typeof window !== 'undefined' ? window.location : undefined);
  if (!target) {
    return false;
  }
  const combined = `${target.hash ?? ''}&${target.search ?? ''}`;
  const hasState = /(?:^|[#?&])state=/.test(combined);
  const hasPayload = /(?:^|[#?&])(?:code|error|id_token)=/.test(combined);
  return hasState && hasPayload;
}

/**
 * Completes MSAL Browser v5 BroadcastChannel handoff when this window is a popup
 * or silent-renewal iframe returning from Microsoft Entra ID.
 */
export async function handleMsalPopupOrIframeBridge(): Promise<boolean> {
  if (typeof window === 'undefined') {
    return false;
  }
  const isPopupOrIframe = window.opener != null || window !== window.parent;
  if (!isPopupOrIframe || !hasMsalRedirectCallbackInUrl(window.location)) {
    return false;
  }

  try {
    const { broadcastResponseToMainFrame } = await import('@azure/msal-browser/redirect-bridge');
    await broadcastResponseToMainFrame();
    return true;
  } catch {
    return false;
  }
}

export function createMsalAuthController(config: MsalConfig): MsalAuthController {
  let pcaPromise: Promise<import('@azure/msal-browser').IPublicClientApplication> | null = null;
  let activeSession: AuthSessionInfo = UNAUTHENTICATED_SESSION;

  const getPca = async () => {
    if (!pcaPromise) {
      pcaPromise = (async () => {
        const { PublicClientApplication, BrowserCacheLocation } =
          await import('@azure/msal-browser');
        const redirectUri =
          config.redirectUri ??
          (typeof window !== 'undefined' ? window.location.origin : 'http://localhost');

        const pca = new PublicClientApplication({
          auth: {
            clientId: config.clientId,
            authority: `https://login.microsoftonline.com/${encodeURIComponent(config.tenantId)}`,
            redirectUri,
            postLogoutRedirectUri: redirectUri,
          },
          cache: {
            // Keep tokens strictly in memory; never persist to localStorage or sessionStorage.
            cacheLocation: BrowserCacheLocation.MemoryStorage,
          },
          system: {
            // Avoid Windows WAM broker redirect URI mismatch on local http://localhost testing.
            allowPlatformBroker: false,
          },
        });
        await pca.initialize();
        return pca;
      })();
    }
    return await pcaPromise;
  };

  return {
    async signIn(): Promise<AuthSessionInfo> {
      const pca = await getPca();
      const result = await pca.loginPopup({
        scopes: [config.apiScope],
        prompt: 'select_account',
      });
      if (result.account) {
        pca.setActiveAccount(result.account);
      }
      const account = result.account ?? pca.getActiveAccount() ?? pca.getAllAccounts()[0];
      activeSession = account
        ? {
            authenticated: true,
            userId: account.localAccountId || account.homeAccountId || null,
            displayName: account.name || account.username || account.localAccountId || null,
            authenticationType: 'MSAL PKCE (in-memory JWT Bearer)',
          }
        : UNAUTHENTICATED_SESSION;
      return activeSession;
    },

    async signOut(): Promise<void> {
      const pca = await getPca();
      const account = pca.getActiveAccount() ?? pca.getAllAccounts()[0];
      activeSession = UNAUTHENTICATED_SESSION;
      pca.setActiveAccount(null);
      if (account) {
        try {
          await pca.logoutPopup({ account });
        } catch {
          await pca.clearCache({ account }).catch(() => undefined);
        }
      }
    },

    async getAccessToken(): Promise<string> {
      const pca = await getPca();
      const account = pca.getActiveAccount() ?? pca.getAllAccounts()[0];
      if (!account) {
        throw new Error('Sign in with Microsoft Entra ID (MSAL) before uploading.');
      }

      const { InteractionRequiredAuthError } = await import('@azure/msal-browser');
      try {
        const silent = await pca.acquireTokenSilent({
          account,
          scopes: [config.apiScope],
        });
        return silent.accessToken;
      } catch (error) {
        if (error instanceof InteractionRequiredAuthError) {
          const interactive = await pca.acquireTokenPopup({
            account,
            scopes: [config.apiScope],
          });
          return interactive.accessToken;
        }
        throw error;
      }
    },

    getActiveUser(): AuthSessionInfo {
      return activeSession;
    },
  };
}
