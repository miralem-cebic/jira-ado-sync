#!/usr/bin/env bash
# Deploys jira-ado-sync to Azure (docs/deployment.md, ADR 0011):
#   1. the resources of infra/main.bicep into the resource group (created if missing),
#   2. the Key Vault secrets the app settings reference, where they are missing,
#   3. the Function code; your configuration file becomes the app setting SYNC_CONFIG_JSON (ADR 0014),
#   4. a check: an unsigned delivery gets 401, a signed one 202.
# Before any of that, it builds the Function and checks the configuration with the host's own loader (#39), so a
# mistake stops here and not the running Function.
#
#   scripts/deploy-azure.sh <resource-group> <location> <config.json> [parameters.json]
#
# Needs the Azure CLI (logged in, subscription selected), the .NET SDK from global.json, python3, zip, openssl and
# curl. The signed-in account needs Contributor and Role Based Access Control Administrator (or Owner) on the
# resource group. A service principal sets DEPLOYER_OBJECT_ID to its object ID; a person needs nothing extra.
#
# Running it again is safe: existing secrets are kept, and the code and configuration are replaced. A value of
# SYNC_CONFIG_JSON changed in the portal is replaced by the file too.
set -euo pipefail

usage="usage: deploy-azure.sh <resource-group> <location> <config.json> [parameters.json]"
resource_group="${1:?$usage}"
location="${2:?$usage}"
config="${3:?$usage}"
parameters="${4:-}"

cd "$(dirname "$0")/.."

fail() {
  echo "error: $*" >&2
  exit 1
}

[[ -f "$config" ]] || fail "configuration file not found: $config"
python3 -c 'import json, sys; json.load(open(sys.argv[1]))' "$config" 2>/dev/null ||
  fail "$config is not valid JSON"
if grep -q '[<>]' "$config"; then
  fail "$config still contains a placeholder in angle brackets"
fi
[[ -z "$parameters" || -f "$parameters" ]] || fail "parameters file not found: $parameters"

for tool in az dotnet python3 zip openssl curl; do
  command -v "$tool" >/dev/null || fail "$tool is not installed"
done

work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT

echo "Build the Function and check the configuration"
# From the lock files only, as CI builds it (#49).
dotnet publish src/JiraAdoSync.Functions -c Release -o "$work/app" --nologo -v quiet -p:RestoreLockedMode=true
dotnet "$work/app/JiraAdoSync.Functions.dll" --check-config "$config" ||
  fail "$config is not a valid configuration (see above). Nothing was changed in Azure."

account_type="$(az account show --query user.type -o tsv)" || fail "not logged in: run 'az login' first"
if [[ -n "${DEPLOYER_OBJECT_ID:-}" ]]; then
  deployer_id="$DEPLOYER_OBJECT_ID"
  deployer_type="${DEPLOYER_PRINCIPAL_TYPE:-ServicePrincipal}"
elif [[ "$account_type" == "user" ]]; then
  deployer_id="$(az ad signed-in-user show --query id -o tsv)"
  deployer_type="User"
else
  fail "set DEPLOYER_OBJECT_ID to the object ID of the service principal"
fi

echo "Resource group $resource_group in $location"
az group create --name "$resource_group" --location "$location" --tags project=jira-ado-sync --output none

echo "Resources from infra/main.bicep"
deployment="jira-ado-sync-$(date -u +%Y%m%d%H%M%S)"
args=(--resource-group "$resource_group" --name "$deployment" --template-file infra/main.bicep)
if [[ -n "$parameters" ]]; then
  args+=(--parameters "@$parameters")
fi
args+=(--parameters "location=$location" "deployerPrincipalId=$deployer_id" "deployerPrincipalType=$deployer_type")
args+=(--parameters "syncConfig=@$config")
az deployment group create "${args[@]}" --output none

output() {
  az deployment group show --resource-group "$resource_group" --name "$deployment" \
    --query "properties.outputs.$1.value" -o tsv
}
app="$(output functionAppName)"
host="$(output defaultHostName)"
vault="$(output keyVaultName)"
principal="$(output functionPrincipalId)"

# In GitHub Actions the run log of a public repository is readable by anyone: mask the names of the installation (#25).
if [[ "${GITHUB_ACTIONS:-}" == "true" ]]; then
  for value in "$app" "$host" "$vault" "$principal"; do
    echo "::add-mask::$value"
  done
fi

# A new role assignment takes a few minutes to reach Key Vault. Wait until the secrets can be listed.
echo "Secrets in Key Vault $vault"
existing=""
for attempt in $(seq 1 30); do
  if existing="$(az keyvault secret list --vault-name "$vault" --query "[].name" -o tsv 2>/dev/null)"; then
    break
  fi
  if [[ "$attempt" -eq 30 ]]; then
    fail "no access to the secrets of $vault after five minutes. Check the role Key Vault Secrets Officer."
  fi
  sleep 10
done

has_secret() {
  grep -qx "$1" <<<"$existing"
}

# Values are generated here and never printed. They go to Key Vault through a file, not on a command line that other
# processes can read (#48). The Jira API token comes from the Jira service account later.
generated_secret() {
  # printf is a shell builtin, so the value never appears on a command line. No trailing newline in the secret.
  printf '%s' "$(openssl rand -hex 32)" >"$work/secret"
  az keyvault secret set --vault-name "$vault" --name "$1" --file "$work/secret" --encoding utf-8 --output none
  rm -f "$work/secret"
  echo "  created $1"
}
if ! has_secret jira-webhook-secret; then
  generated_secret jira-webhook-secret
fi
if ! has_secret ado-webhook-user; then
  az keyvault secret set --vault-name "$vault" --name ado-webhook-user --value "jira-ado-sync" --output none
  echo "  created ado-webhook-user"
fi
if ! has_secret ado-webhook-password; then
  generated_secret ado-webhook-password
fi
if ! has_secret jira-api-token; then
  az keyvault secret set --vault-name "$vault" --name jira-api-token --value "placeholder" --output none
  echo "  created jira-api-token as a placeholder: replace it with the token of the Jira service account"
fi

echo "Deploy the Function $app"
(cd "$work/app" && zip -qr "$work/app.zip" .)
az functionapp deployment source config-zip --resource-group "$resource_group" --name "$app" \
  --src "$work/app.zip" --output none

endpoint="https://$host/api/webhooks/jira"
status() {
  curl -s -o /dev/null -w '%{http_code}' --max-time 30 -X POST "$endpoint" "$@" || true
}

# The first request after a deployment can take a while: try for up to three minutes.
echo "Check: an unsigned delivery is rejected"
code=""
for attempt in $(seq 1 18); do
  code="$(status -d '{}')"
  [[ "$code" == "401" ]] && break
  [[ "$attempt" -eq 18 ]] && fail "expected 401 from $endpoint, got $code. See the log stream of $app."
  sleep 10
done

# A signed delivery proves that the Function reads the webhook secret from Key Vault. It is stored and then
# dropped as an unsupported event; neither Jira nor Azure DevOps is called.
echo "Check: a signed delivery is accepted"
# The secret reaches python3 through its environment, not its command line (#48).
body='{"webhookEvent":"deploy-check"}'
signature="$(printf '%s' "$body" |
  SIGNING_SECRET="$(az keyvault secret show --vault-name "$vault" --name jira-webhook-secret --query value -o tsv)" \
    python3 -c 'import hashlib, hmac, os, sys; print(hmac.new(os.environ["SIGNING_SECRET"].encode(), sys.stdin.buffer.read(), hashlib.sha256).hexdigest())')"
code="$(status -H "Content-Type: application/json" -H "X-Hub-Signature: sha256=$signature" -d "$body")"
[[ "$code" == "202" ]] ||
  fail "expected 202 for a signed delivery, got $code. The Function does not read the secret from Key Vault."

cat <<EOF

Deployed.
  Function App:          $app
  Key Vault:             $vault
  Managed identity:      $principal (add it to the Azure DevOps organization)
  Jira webhook URL:      https://$host/api/webhooks/jira
  ADO service hook URL:  https://$host/api/webhooks/ado
EOF
