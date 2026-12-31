#!/usr/bin/env bash
# Run once, with "az" and "gh" signed in: lets this repository's "azure" workflow deploy to one resource group.
# Nothing it makes costs money, and there is no password to keep. Usage: scripts/azure-setup.sh [region]
set -euo pipefail
cd "$(dirname "$0")/.."

region=${1:-northeurope}
subscription=$(az account show --query name --output tsv)
repository=$(gh repo view --json nameWithOwner --jq .nameWithOwner)

echo "Azure subscription: $subscription, signed in as $(az account show --query user.name --output tsv)"
echo "GitHub repository:  $repository"
read -rp "Type the subscription's name to go on: " typed
[[ $typed == "$subscription" ]] || { echo "that is another name, so nothing was done" >&2; exit 1; }

for provider in App DBforPostgreSQL Insights ManagedIdentity OperationalInsights ServiceBus; do
  az provider register --namespace "Microsoft.$provider" --wait
done

# How GitHub names this repository's runs. Newer repositories have their number in it.
subject=$(gh api "repos/$repository/actions/oidc/customization/sub" --jq '.sub_claim_prefix // empty')
subject=${subject:-repo:$repository}:environment:azure

client=$(az deployment sub create --name orderflow-setup --location "$region" --template-file infra/setup.bicep \
  --parameters location="$region" subject="$subject" --query properties.outputs.clientId.value --output tsv)

gh variable set AZURE_CLIENT_ID --body "$client"
gh variable set AZURE_TENANT_ID --body "$(az account show --query tenantId --output tsv)"
gh variable set AZURE_SUBSCRIPTION_ID --body "$(az account show --query id --output tsv)"
echo "ok: start the azure workflow to deploy, and again with \"delete\" when you are done"
