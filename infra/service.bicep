// One service in Container Apps.

param name string
param location string
param image string
param environmentId string
param identityId string
param clientId string

@description('The Service Bus namespace, as Azure gives it: https://name.servicebus.windows.net:443/')
param broker string

param copies int

@description('Whether it can be reached from outside. If not, only the other services can.')
param openToTheWorld bool = false

@description('If set, the only address outside that gets an answer.')
param onlyFrom string = ''

param settings object = {}

var allSettings = union(settings, {
  AZURE_CLIENT_ID: clientId
  ServiceBus__Address: split(split(broker, '//')[1], ':')[0]
  Database__MigrateOnStartup: 'true'
  Inbox__AtOnce: '2' // Each message being handled holds a database connection, and there are few of those.
})

resource app 'Microsoft.App/containerApps@2026-07-01' = {
  name: name
  location: location
  identity: {
    type: 'UserAssigned'
    userAssignedIdentities: {
      '${identityId}': {}
    }
  }
  properties: {
    environmentId: environmentId
    configuration: {
      ingress: {
        external: openToTheWorld
        targetPort: 8080
        ipSecurityRestrictions: empty(onlyFrom)
          ? []
          : [
              {
                name: 'admin'
                action: 'Allow'
                ipAddressRange: '${onlyFrom}/32'
              }
            ]
      }
    }
    template: {
      containers: [
        {
          name: name
          image: image
          resources: {
            cpu: json('0.25')
            memory: '0.5Gi'
          }
          env: [
            for setting in items(allSettings): {
              name: setting.key
              value: setting.value
            }
          ]
          probes: [
            {
              // It answers once its database is there, which takes a while the first time.
              type: 'Startup'
              httpGet: {
                path: '/health'
                port: 8080
              }
              periodSeconds: 10
              failureThreshold: 10
            }
            {
              type: 'Liveness'
              httpGet: {
                path: '/health'
                port: 8080
              }
            }
          ]
        }
      ]
      // Never zero: the outbox is sent by a worker inside, and nothing from outside would wake it.
      scale: {
        minReplicas: copies
        maxReplicas: copies
      }
    }
  }
}

output url string = 'https://${app.properties.configuration.ingress.fqdn}'
