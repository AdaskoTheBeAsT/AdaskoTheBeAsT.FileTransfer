export {};

declare global {
  interface Window {
    _env_?: {
      apiBaseUrl?: string;
      defaultTransport?: 'sse' | 'signalr' | 'none';
      authMode?: 'auto' | 'demo' | 'bff' | 'msal';
      entraTenantId?: string;
      entraClientId?: string;
      entraApiScope?: string;
    };
  }
}
