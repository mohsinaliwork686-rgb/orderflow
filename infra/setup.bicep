// Run once, by hand, with scripts/azure-setup.sh. It makes the resource group, and the identity that GitHub's workflow
// signs in with. GitHub proves which repository and environment a run belongs to, so there is no password to store.

targetScope = 'subscription'

@description('How GitHub names the runs that may deploy, such as repo:owner@1/name@2:environment:azure')
param subject string

param location string

resource group 'Microsoft.Resources/resourceGroups@2025-04-01' = {
  name: 'orderflow'
  location: location
}

module deployer 'deployer.bicep' = {
  name: 'deployer'
  scope: group
  params: {
    location: location
    subject: subject
  }
}

output clientId string = deployer.outputs.clientId
