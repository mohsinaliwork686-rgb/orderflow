// Everything orderflow needs in Azure. The "azure" workflow deploys it, and deletes it again.
// No password is stored anywhere: each service signs in to the broker and to PostgreSQL with an identity of its own.

@description('The commit whose images to run. The ci workflow publishes them once every test has passed.')
param commit string

@description('Copies of each service. PostgreSQL\'s smallest size allows 35 connections, and two copies use up to 32.')
@minValue(1)
@maxValue(2)
param copies int = 2

@description('The only address that may open the page for failed messages, such as 203.0.113.7. Empty: nobody outside can.')
param adminAddress string = ''

param location string = resourceGroup().location

param images string = 'ghcr.io/mohsinaliwork686-rgb/orderflow'

var services = ['orders', 'payments', 'stock', 'dead-letters']
var suffix = uniqueString(resourceGroup().id)

// The topics are the emulator's, so that the two can't drift apart.
var topics = loadJsonContent('../servicebus/config.json').UserConfig.Namespaces[0].Topics
var subscriptions = flatten(map(
  topics,
  topic =>
    map(topic.Subscriptions, subscription => {
      topic: topic.Name
      service: subscription.Name
      lockDuration: subscription.Properties.LockDuration
      maxDeliveryCount: subscription.Properties.MaxDeliveryCount
    })
))

resource identities 'Microsoft.ManagedIdentity/userAssignedIdentities@2024-11-30' = [
  for service in services: {
    name: 'orderflow-${service}'
    location: location
  }
]

// ---- The broker ----

resource broker 'Microsoft.ServiceBus/namespaces@2026-01-01' = {
  name: 'orderflow-${suffix}'
  location: location
  sku: {
    name: 'Standard' // Basic has no topics.
    tier: 'Standard'
  }
  properties: {
    disableLocalAuth: true
    minimumTlsVersion: '1.2'
  }
}

resource topic 'Microsoft.ServiceBus/namespaces/topics@2026-01-01' = [
  for item in topics: {
    parent: broker
    name: item.Name
    properties: {
      // The emulator allows an hour at most. The inbox remembers a message for seven days, so it must not live longer here.
      defaultMessageTimeToLive: 'P6D'
    }
  }
]

resource subscription 'Microsoft.ServiceBus/namespaces/topics/subscriptions@2026-01-01' = [
  for item in subscriptions: {
    name: '${broker.name}/${item.topic}/${item.service}'
    properties: {
      lockDuration: item.lockDuration
      maxDeliveryCount: item.maxDeliveryCount
      deadLetteringOnMessageExpiration: true
    }
    dependsOn: [topic]
  }
]

var sender = roleDefinitions('Azure Service Bus Data Sender').id
var receiver = roleDefinitions('Azure Service Bus Data Receiver').id

// A service sends only to the topic with its own name.
resource maySend 'Microsoft.Authorization/roleAssignments@2022-04-01' = [
  for (item, i) in topics: {
    scope: topic[i]
    name: guid(topic[i].id, item.Name, sender)
    properties: {
      roleDefinitionId: sender
      principalId: identities[indexOf(services, item.Name)].properties.principalId
      principalType: 'ServicePrincipal'
    }
  }
]

// And it reads only its own subscriptions.
resource mayReceive 'Microsoft.Authorization/roleAssignments@2022-04-01' = [
  for (item, i) in subscriptions: {
    scope: subscription[i]
    name: guid(subscription[i].id, item.service, receiver)
    properties: {
      roleDefinitionId: receiver
      principalId: identities[indexOf(services, item.service)].properties.principalId
      principalType: 'ServicePrincipal'
    }
  }
]

// The page for failed messages looks into every subscription and sends to every topic.
resource pageMay 'Microsoft.Authorization/roleAssignments@2022-04-01' = [
  for role in ['Azure Service Bus Data Sender', 'Azure Service Bus Data Receiver']: {
    scope: broker
    name: guid(broker.id, 'dead-letters', role)
    properties: {
      roleDefinitionId: roleDefinitions(role).id
      principalId: identities[indexOf(services, 'dead-letters')].properties.principalId
      principalType: 'ServicePrincipal'
    }
  }
]

// ---- PostgreSQL ----

module postgres 'postgres.bicep' = {
  name: 'postgres'
  params: {
    name: 'orderflow-${suffix}'
    location: location
    administrators: [
      for i in [0, 1, 2]: {
        name: identities[i].name
        principalId: identities[i].properties.principalId
      }
    ]
  }
}

// ---- Logs and traces ----

resource logs 'Microsoft.OperationalInsights/workspaces@2025-07-01' = {
  name: 'orderflow'
  location: location
  properties: {
    sku: {
      name: 'PerGB2018'
    }
    retentionInDays: 30
    workspaceCapping: {
      dailyQuotaGb: 1
    }
  }
}

resource traces 'Microsoft.Insights/components@2020-02-02' = {
  name: 'orderflow'
  location: location
  kind: 'web'
  properties: {
    Application_Type: 'web'
    WorkspaceResourceId: logs.id
  }
}

// ---- The services ----

resource environment 'Microsoft.App/managedEnvironments@2026-07-01' = {
  name: 'orderflow'
  location: location
  properties: {
    appLogsConfiguration: {
      destination: 'log-analytics'
      logAnalyticsConfiguration: {
        customerId: logs.properties.customerId
        sharedKey: logs.listKeys().primarySharedKey
      }
    }
    // Azure runs a collector here and tells every service where it is, in the variable that Jaeger's address has locally.
    appInsightsConfiguration: {
      connectionString: traces.properties.ConnectionString
    }
    openTelemetryConfiguration: {
      tracesConfiguration: {
        destinations: ['appInsights']
      }
    }
  }
}

var database = 'Host=${postgres.outputs.host};Ssl Mode=VerifyFull;Maximum Pool Size=4'

module orders 'service.bicep' = {
  name: 'orders'
  params: {
    name: 'orders'
    location: location
    image: '${images}/orders:${commit}'
    environmentId: environment.id
    identityId: identities[0].id
    clientId: identities[0].properties.clientId
    broker: broker.properties.serviceBusEndpoint
    copies: copies
    openToTheWorld: true
    settings: {
      ConnectionStrings__Orders: '${database};Database=orders;Username=${identities[0].name}'
    }
  }
  dependsOn: [maySend, mayReceive]
}

module payments 'service.bicep' = {
  name: 'payments'
  params: {
    name: 'payments'
    location: location
    image: '${images}/payments:${commit}'
    environmentId: environment.id
    identityId: identities[1].id
    clientId: identities[1].properties.clientId
    broker: broker.properties.serviceBusEndpoint
    copies: copies
    settings: {
      ConnectionStrings__Payments: '${database};Database=payments;Username=${identities[1].name}'
      ConnectionStrings__Provider: '${database};Database=payment_provider;Username=${identities[1].name}'
    }
  }
  dependsOn: [maySend, mayReceive]
}

module stock 'service.bicep' = {
  name: 'stock'
  params: {
    name: 'stock'
    location: location
    image: '${images}/stock:${commit}'
    environmentId: environment.id
    identityId: identities[2].id
    clientId: identities[2].properties.clientId
    broker: broker.properties.serviceBusEndpoint
    copies: copies
    settings: {
      ConnectionStrings__Stock: '${database};Database=stock;Username=${identities[2].name}'
    }
  }
  dependsOn: [maySend, mayReceive]
}

module deadLetters 'service.bicep' = {
  name: 'dead-letters'
  params: {
    name: 'dead-letters'
    location: location
    image: '${images}/dead-letters:${commit}'
    environmentId: environment.id
    identityId: identities[3].id
    clientId: identities[3].properties.clientId
    broker: broker.properties.serviceBusEndpoint
    copies: 1
    openToTheWorld: !empty(adminAddress)
    onlyFrom: adminAddress
  }
  dependsOn: [pageMay]
}

output ordersUrl string = orders.outputs.url
output failedMessagesUrl string = deadLetters.outputs.url
