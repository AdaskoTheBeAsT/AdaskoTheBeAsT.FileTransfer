#!/bin/sh
set -eu

json_escape() {
  printf '%s' "$1" | tr -d '\r\n' | sed -e 's/\\/\\\\/g' -e 's/"/\\"/g'
}

API_BASE_URL_ESCAPED="$(json_escape "${API_BASE_URL:-}")"
DEFAULT_TRANSPORT_ESCAPED="$(json_escape "${DEFAULT_TRANSPORT:-sse}")"
AUTH_MODE_ESCAPED="$(json_escape "${AUTH_MODE:-auto}")"
ENTRA_TENANT_ID_ESCAPED="$(json_escape "${ENTRA_TENANT_ID:-}")"
ENTRA_CLIENT_ID_ESCAPED="$(json_escape "${ENTRA_CLIENT_ID:-}")"
ENTRA_API_SCOPE_ESCAPED="$(json_escape "${ENTRA_API_SCOPE:-}")"

cat > /tmp/env-config.js <<JS
window._env_ = {
  apiBaseUrl: "${API_BASE_URL_ESCAPED}",
  defaultTransport: "${DEFAULT_TRANSPORT_ESCAPED}",
  authMode: "${AUTH_MODE_ESCAPED}",
  entraTenantId: "${ENTRA_TENANT_ID_ESCAPED}",
  entraClientId: "${ENTRA_CLIENT_ID_ESCAPED}",
  entraApiScope: "${ENTRA_API_SCOPE_ESCAPED}"
};
JS

exec nginx -g 'daemon off;'
