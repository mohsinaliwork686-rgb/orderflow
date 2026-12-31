// One small server for all the services' databases, which only an Azure identity can open.

param name string
param location string

@description('The services that have databases here: { name, principalId }')
param administrators array

resource server 'Microsoft.DBforPostgreSQL/flexibleServers@2026-10-01' = {
  name: name
  location: location
  sku: {
    name: 'Standard_B1ms'
    tier: 'Burstable'
  }
  properties: {
    version: '17'
    storage: {
      storageSizeGB: 32
    }
    authConfig: {
      activeDirectoryAuth: 'Enabled'
      passwordAuth: 'Disabled'
      tenantId: tenant().tenantId
    }
  }
}

// Each service makes its own databases when it starts, and owns them. The server takes one administrator at a time.
@batchSize(1)
resource administrator 'Microsoft.DBforPostgreSQL/flexibleServers/administrators@2026-10-01' = [
  for service in administrators: {
    parent: server
    name: service.principalId
    properties: {
      principalName: service.name
      principalType: 'ServicePrincipal'
      tenantId: tenant().tenantId
    }
  }
]

// This special range means "from inside Azure". That includes other people's Azure, who would still need one of the tokens.
resource fromAzure 'Microsoft.DBforPostgreSQL/flexibleServers/firewallRules@2026-10-01' = {
  parent: server
  name: 'from-azure'
  properties: {
    startIpAddress: '0.0.0.0'
    endIpAddress: '0.0.0.0'
  }
  dependsOn: [administrator]
}

output host string = server.properties.fullyQualifiedDomainName
