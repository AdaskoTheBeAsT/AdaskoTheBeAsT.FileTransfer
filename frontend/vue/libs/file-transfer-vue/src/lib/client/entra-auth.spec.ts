import {
  buildBffLoginUrl,
  fetchServerAuthConfig,
  hasMsalRedirectCallbackInUrl,
  logoutBffSession,
  readInitialWorkbenchParams,
  resolveAuthCapabilities,
} from './entra-auth';
import { getRuntimeEnvConfig } from './upload-client';

describe('entra-auth', () => {
  it('resolves demo, bff, msal, and dual modes from server config and env', () => {
    const baseEnv = {
      apiBaseUrl: '',
      defaultTransport: 'sse' as const,
      authMode: 'auto' as const,
      entraTenantId: '',
      entraClientId: '',
      entraApiScope: '',
    };

    const demo = resolveAuthCapabilities(baseEnv, {
      entraEnabled: false,
      mode: 'demo',
      tenantId: '',
      frontendClientId: '',
      apiScope: '',
    });
    expect(demo.availableModes).toEqual(['demo']);
    expect(demo.defaultMode).toBe('demo');
    expect(demo.msalConfig).toBeNull();

    const both = resolveAuthCapabilities(
      { ...baseEnv, authMode: 'msal' },
      {
        entraEnabled: true,
        mode: 'both',
        tenantId: '11111111-1111-1111-1111-111111111111',
        frontendClientId: '22222222-2222-2222-2222-222222222222',
        apiScope: 'api://33333333-3333-3333-3333-333333333333/Uploads.Write',
      },
    );
    expect(both.availableModes).toEqual(['bff', 'msal']);
    expect(both.defaultMode).toBe('msal');
    expect(both.msalConfig).toEqual({
      tenantId: '11111111-1111-1111-1111-111111111111',
      clientId: '22222222-2222-2222-2222-222222222222',
      apiScope: 'api://33333333-3333-3333-3333-333333333333/Uploads.Write',
    });

    const queryOverride = resolveAuthCapabilities(
      { ...baseEnv, authMode: 'msal' },
      {
        entraEnabled: true,
        mode: 'both',
        tenantId: 'tid',
        frontendClientId: 'cid',
        apiScope: 'api://api/scope',
      },
      'bff',
    );
    expect(queryOverride.defaultMode).toBe('bff');
  });

  it('prevents open redirects in buildBffLoginUrl and parses initial workbench query params', () => {
    expect(buildBffLoginUrl('', '/?mode=live&authMode=bff')).toBe(
      '/auth/login?returnUrl=%2F%3Fmode%3Dlive%26authMode%3Dbff',
    );
    expect(buildBffLoginUrl('', '//evil.example')).toBe(
      '/auth/login?returnUrl=%2F%3Fmode%3Dlive%26authMode%3Dbff',
    );
    expect(buildBffLoginUrl('', 'https://evil.example')).toBe(
      '/auth/login?returnUrl=%2F%3Fmode%3Dlive%26authMode%3Dbff',
    );

    expect(readInitialWorkbenchParams('?mode=live&authMode=msal')).toEqual({
      initialMode: 'live',
      requestedAuthMode: 'msal',
      authError: null,
    });
    expect(readInitialWorkbenchParams('?authError=oidc_failed')).toEqual({
      initialMode: 'live',
      requestedAuthMode: null,
      authError: 'oidc_failed',
    });
    expect(readInitialWorkbenchParams('')).toEqual({
      initialMode: 'simulation',
      requestedAuthMode: null,
      authError: null,
    });
  });

  it('detects MSAL OAuth callback params in hash or query', () => {
    expect(hasMsalRedirectCallbackInUrl({ hash: '#code=abc&state=xyz', search: '' })).toBe(true);
    expect(hasMsalRedirectCallbackInUrl({ hash: '', search: '?error=access_denied&state=xyz' })).toBe(true);
    expect(hasMsalRedirectCallbackInUrl({ hash: '#section', search: '?mode=live' })).toBe(false);
  });

  it('reads Entra runtime fields from window._env_ and sends X-CSRF on BFF logout', async () => {
    const win = window as Window & { _env_?: Record<string, string> };
    const prev = win._env_;
    const originalFetch = globalThis.fetch;
    const calls: { url: string; method?: string; csrf: string | null }[] = [];

    win._env_ = {
      apiBaseUrl: '',
      defaultTransport: 'signalr',
      authMode: 'bff',
      entraTenantId: ' tenant-1 ',
      entraClientId: ' client-1 ',
      entraApiScope: ' api://api-1/Uploads.Write ',
    };

    globalThis.fetch = (async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      calls.push({
        url,
        method: init?.method,
        csrf: new Headers(init?.headers).get('X-CSRF'),
      });
      if (url === '/auth/config') {
        return {
          ok: true,
          status: 200,
          json: async () => ({
            entraEnabled: true,
            mode: 'both',
            tenantId: 'tenant-1',
            frontendClientId: 'client-1',
            apiScope: 'api://api-1/Uploads.Write',
          }),
        } as Response;
      }
      return { ok: true, status: 204 } as Response;
    }) as typeof fetch;

    try {
      expect(getRuntimeEnvConfig()).toEqual({
        apiBaseUrl: '',
        defaultTransport: 'signalr',
        authMode: 'bff',
        entraTenantId: 'tenant-1',
        entraClientId: 'client-1',
        entraApiScope: 'api://api-1/Uploads.Write',
      });

      const cfg = await fetchServerAuthConfig('');
      expect(cfg.entraEnabled).toBe(true);
      expect(cfg.mode).toBe('both');

      await logoutBffSession('');
      expect(calls[1]).toEqual({ url: '/auth/logout', method: 'POST', csrf: '1' });
    } finally {
      win._env_ = prev;
      globalThis.fetch = originalFetch;
    }
  });
});
