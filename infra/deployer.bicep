param location string
param subject string

resource identity 'Microsoft.ManagedIdentity/userAssignedIdentities@2024-11-30' = {
  name: 'orderflow-deployer'
  location: location

  resource github 'federatedIdentityCredentials' = {
    name: 'github'
    properties: {
      issuer: 'https://token.actions.githubusercontent.com'
      subject: subject
      audiences: ['api://AzureADTokenExchange']
    }
  }
}

var contributor = roleDefinitions('Contributor').id
var roleAdministrator = roleDefinitions('Role Based Access Control Administrator').id

// The two roles that main.bicep gives to the services: send to Service Bus, and receive from it.
var mayGive = '{${roleDefinitions('Azure Service Bus Data Sender').roleDefinitionId}, ${roleDefinitions('Azure Service Bus Data Receiver').roleDefinitionId}}'

resource mayDeploy 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(resourceGroup().id, identity.id, contributor)
  properties: {
    roleDefinitionId: contributor
    principalId: identity.properties.principalId
    principalType: 'ServicePrincipal'
  }
}

// Without the condition, the workflow could make itself the owner of the group.
resource mayGiveTwoRoles 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(resourceGroup().id, identity.id, roleAdministrator)
  properties: {
    roleDefinitionId: roleAdministrator
    principalId: identity.properties.principalId
    principalType: 'ServicePrincipal'
    conditionVersion: '2.0'
    condition: '((!(ActionMatches{\'Microsoft.Authorization/roleAssignments/write\'})) OR (@Request[Microsoft.Authorization/roleAssignments:RoleDefinitionId] ForAnyOfAnyValues:GuidEquals ${mayGive})) AND ((!(ActionMatches{\'Microsoft.Authorization/roleAssignments/delete\'})) OR (@Resource[Microsoft.Authorization/roleAssignments:RoleDefinitionId] ForAnyOfAnyValues:GuidEquals ${mayGive}))'
  }
}

output clientId string = identity.properties.clientId
