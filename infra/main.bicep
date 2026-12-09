// Azure resources of jira-ado-sync (ADR 0011): a Function App on the Flex Consumption plan with its storage account,
// Key Vault, Application Insights and Log Analytics. Deploy into an existing resource group:
//
//   az deployment group create -g <resource-group> -f infra/main.bicep -p @infra/main.parameters.json
//
// scripts/deploy-azure.sh runs this, creates the secrets the app settings reference, and deploys the code.
// The template holds no secret values: the Key Vault secrets are created by the script, never here.

@description('Base of the default resource names. Lowercase letters, digits and hyphens.')
@minLength(3)
@maxLength(20)
param baseName string = 'jira-ado-sync'

@description('Azure region of every resource. The Flex Consumption plan must be offered there.')
param location string = resourceGroup().location

@description('Tags on every resource.')
param tags object = {
  project: 'jira-ado-sync'
}

@description('Name of the Function App. Part of its default host name.')
@maxLength(60)
param functionAppName string = 'func-${baseName}-${uniqueString(resourceGroup().id)}'

@description('Name of the Flex Consumption plan.')
param planName string = 'asp-${baseName}'

@description('Name of the storage account: 3 to 24 lowercase letters and digits, unique in Azure.')
@minLength(3)
@maxLength(24)
param storageAccountName string = take('st${replace(baseName, '-', '')}${uniqueString(resourceGroup().id)}', 24)

@description('Name of the Key Vault: 3 to 24 characters, unique in Azure.')
@minLength(3)
@maxLength(24)
param keyVaultName string = take('kv-${baseName}-${uniqueString(resourceGroup().id)}', 24)

@description('Name of the Application Insights component.')
param appInsightsName string = 'appi-${baseName}'

@description('Name of the Log Analytics workspace.')
param logAnalyticsName string = 'log-${baseName}'

@description('Days after which stored raw deliveries are deleted (ADR 0004).')
@minValue(1)
param rawDeliveryRetentionDays int = 7

@description('Highest number of instances the Flex Consumption plan may scale out to.')
@minValue(1)
param maximumInstanceCount int = 40

@description('Names of the app settings that hold the secrets. They must match the configuration file.')
param appSettingNames object = {
  jiraApiToken: 'JIRA_API_TOKEN'
  jiraWebhookSecret: 'JIRA_WEBHOOK_SECRET'
  adoWebhookUser: 'ADO_WEBHOOK_USER'
  adoWebhookPassword: 'ADO_WEBHOOK_PASSWORD'
}

@description('The configuration (config/config.schema.json) as an object. It becomes the app setting SYNC_CONFIG_JSON (ADR 0014). Empty: the app reads config.json from its package.')
param syncConfig object = {}

@description('Object ID of the person or service principal that writes the secrets. Gets Key Vault Secrets Officer. Empty: no assignment.')
param deployerPrincipalId string = ''

@description('E-mail address that gets the alerts (poison queue, failed processing, webhook 5xx). Empty: the alerts fire in the portal only.')
param alertEmail string = ''

@description('Type of that principal.')
@allowed([
  'User'
  'ServicePrincipal'
  'Group'
])
param deployerPrincipalType string = 'User'

// Names of the secrets in Key Vault. scripts/deploy-azure.sh creates them under these names.
var secretNames = {
  jiraApiToken: 'jira-api-token'
  jiraWebhookSecret: 'jira-webhook-secret'
  adoWebhookUser: 'ado-webhook-user'
  adoWebhookPassword: 'ado-webhook-password'
}

// Built-in role definitions.
var keyVaultSecretsUserRoleId = '4633458b-17de-408a-b874-0445c86b69e6'
var keyVaultSecretsOfficerRoleId = 'b86a8fe4-44ce-4948-aee5-eccb2c155cd7'
var storageBlobDataOwnerRoleId = 'b7e6dc6d-f1e8-4753-8033-0f276bb0955b'
var storageBlobDataReaderRoleId = '2a2b9908-6ea1-4ae2-8e65-a410df84e7d1'
var storageQueueDataContributorRoleId = '974c5e8b-45b9-4653-ba55-5f855dd0fb88'
var storageTableDataContributorRoleId = '0a9a7e1f-b9d0-4cc4-a60d-0319b160aaa3'

var deploymentContainerName = 'app-package-${take(uniqueString(resourceGroup().id, functionAppName), 13)}'

resource logAnalytics 'Microsoft.OperationalInsights/workspaces@2023-09-01' = {
  name: logAnalyticsName
  location: location
  tags: tags
  properties: {
    sku: {
      name: 'PerGB2018'
    }
    retentionInDays: 30
  }
}

resource appInsights 'Microsoft.Insights/components@2020-02-02' = {
  name: appInsightsName
  location: location
  tags: tags
  kind: 'web'
  properties: {
    Application_Type: 'web'
    WorkspaceResourceId: logAnalytics.id
  }
}

resource storage 'Microsoft.Storage/storageAccounts@2023-05-01' = {
  name: storageAccountName
  location: location
  tags: tags
  kind: 'StorageV2'
  sku: {
    name: 'Standard_LRS'
  }
  properties: {
    minimumTlsVersion: 'TLS1_2'
    supportsHttpsTrafficOnly: true
    allowBlobPublicAccess: false
    // The host, the runtime and the deployment reach the account with the Function's identity (ADR 0017): no keys.
    allowSharedKeyAccess: false
  }
}

resource blobService 'Microsoft.Storage/storageAccounts/blobServices@2023-05-01' = {
  parent: storage
  name: 'default'
}

resource deploymentContainer 'Microsoft.Storage/storageAccounts/blobServices/containers@2023-05-01' = {
  parent: blobService
  name: deploymentContainerName
}

// The host creates raw-deliveries, sync-deliveries and SyncItems at startup. This rule only needs the prefix.
resource lifecycle 'Microsoft.Storage/storageAccounts/managementPolicies@2023-05-01' = {
  parent: storage
  name: 'default'
  properties: {
    policy: {
      rules: [
        {
          enabled: true
          name: 'delete-raw-deliveries'
          type: 'Lifecycle'
          definition: {
            actions: {
              baseBlob: {
                delete: {
                  daysAfterModificationGreaterThan: rawDeliveryRetentionDays
                }
              }
            }
            filters: {
              blobTypes: [
                'blockBlob'
              ]
              prefixMatch: [
                'raw-deliveries/'
              ]
            }
          }
        }
      ]
    }
  }
}

// Public network access stays on: the Flex Consumption app has no virtual network here, and it reads the secrets
// over the public endpoint. Access needs an Entra ID token and a role (ADR 0011).
resource keyVault 'Microsoft.KeyVault/vaults@2023-07-01' = {
  name: keyVaultName
  location: location
  tags: tags
  properties: {
    tenantId: subscription().tenantId
    sku: {
      family: 'A'
      name: 'standard'
    }
    enableRbacAuthorization: true
    enableSoftDelete: true
    softDeleteRetentionInDays: 90
    // A deleted secret cannot be purged before the retention ends, not even by an owner (#52). This cannot be undone.
    enablePurgeProtection: true
    publicNetworkAccess: 'Enabled'
    networkAcls: {
      defaultAction: 'Allow'
      bypass: 'AzureServices'
    }
  }
}

resource plan 'Microsoft.Web/serverfarms@2024-04-01' = {
  name: planName
  location: location
  tags: tags
  kind: 'functionapp'
  sku: {
    tier: 'FlexConsumption'
    name: 'FC1'
  }
  properties: {
    reserved: true
  }
}

// The configuration is not secret: it names the settings that hold the secrets (DESIGN.md, section 9).
var configSettings = empty(syncConfig)
  ? []
  : [
      {
        name: 'SYNC_CONFIG_JSON'
        value: string(syncConfig)
      }
    ]

func keyVaultReference(vaultName string, secretName string) string =>
  '@Microsoft.KeyVault(VaultName=${vaultName};SecretName=${secretName})'

resource functionApp 'Microsoft.Web/sites@2024-04-01' = {
  name: functionAppName
  location: location
  tags: tags
  kind: 'functionapp,linux'
  identity: {
    type: 'SystemAssigned'
  }
  properties: {
    serverFarmId: plan.id
    httpsOnly: true
    siteConfig: {
      minTlsVersion: '1.2'
      // Flex Consumption sets the runtime in functionAppConfig, not with FUNCTIONS_WORKER_RUNTIME.
      appSettings: concat(configSettings, [
        {
          // Identity-based connection (ADR 0017): the runtime and the host use the Function's managed identity.
          name: 'AzureWebJobsStorage__accountName'
          value: storage.name
        }
        {
          name: 'APPLICATIONINSIGHTS_CONNECTION_STRING'
          value: appInsights.properties.ConnectionString
        }
        {
          name: appSettingNames.jiraApiToken
          value: keyVaultReference(keyVault.name, secretNames.jiraApiToken)
        }
        {
          name: appSettingNames.jiraWebhookSecret
          value: keyVaultReference(keyVault.name, secretNames.jiraWebhookSecret)
        }
        {
          name: appSettingNames.adoWebhookUser
          value: keyVaultReference(keyVault.name, secretNames.adoWebhookUser)
        }
        {
          name: appSettingNames.adoWebhookPassword
          value: keyVaultReference(keyVault.name, secretNames.adoWebhookPassword)
        }
      ])
    }
    functionAppConfig: {
      deployment: {
        storage: {
          type: 'blobContainer'
          value: '${storage.properties.primaryEndpoints.blob}${deploymentContainer.name}'
          authentication: {
            type: 'SystemAssignedIdentity'
          }
        }
      }
      scaleAndConcurrency: {
        maximumInstanceCount: maximumInstanceCount
        instanceMemoryMB: 2048
      }
      runtime: {
        name: 'dotnet-isolated'
        version: '10.0'
      }
    }
  }
}

// Who read or changed a secret, in the Log Analytics workspace (#52). Storage logs are left out: the Functions runtime
// polls the queues and renews blob leases every few seconds, so they would cost more than they tell.
resource keyVaultAudit 'Microsoft.Insights/diagnosticSettings@2021-05-01-preview' = {
  name: 'audit-to-log-analytics'
  scope: keyVault
  properties: {
    workspaceId: logAnalytics.id
    logs: [
      {
        categoryGroup: 'audit'
        enabled: true
      }
    ]
  }
}

// Alerts (#31). Each one is a log query on Application Insights, every five minutes over the last fifteen. Without an
// e-mail address they fire in the portal only (Monitor, Alerts).
resource alertGroup 'Microsoft.Insights/actionGroups@2023-01-01' = if (!empty(alertEmail)) {
  name: 'ag-${baseName}'
  location: 'global'
  tags: tags
  properties: {
    groupShortName: 'jiraadosync'
    enabled: true
    emailReceivers: [
      {
        name: 'operator'
        emailAddress: alertEmail
        useCommonAlertSchema: true
      }
    ]
  }
}

var alerts = [
  {
    name: 'poison-queue'
    severity: 1
    description: 'A delivery moved to sync-deliveries-poison: refused by Jira or Azure DevOps (parked at once, ADR 0015) or failed ten times. Runbook: docs/runbooks/poison-queue.md.'
    query: 'traces | where (message has "MaxDequeueCount" and message has "sync-deliveries-poison") or message has "parked in the poison queue"'
  }
  {
    name: 'processing-failures'
    severity: 2
    description: 'ProcessDelivery failed. Each failure is retried; the exceptions table says why.'
    query: 'requests | where name == "ProcessDelivery" and success == false'
  }
  {
    name: 'webhook-5xx'
    severity: 2
    description: 'A webhook endpoint answered 5xx. Jira and Azure DevOps retry, but repeated failures disable an ADO service hook.'
    query: 'requests | where name in ("JiraWebhook", "AdoWebhook") and toint(resultCode) >= 500'
  }
]

resource alertRules 'Microsoft.Insights/scheduledQueryRules@2023-12-01' = [
  for alert in alerts: {
    name: 'alert-${baseName}-${alert.name}'
    location: location
    tags: tags
    kind: 'LogAlert'
    properties: {
      displayName: 'jira-ado-sync: ${alert.name}'
      description: alert.description
      severity: alert.severity
      enabled: true
      scopes: [
        appInsights.id
      ]
      evaluationFrequency: 'PT5M'
      windowSize: 'PT15M'
      criteria: {
        allOf: [
          {
            query: alert.query
            timeAggregation: 'Count'
            operator: 'GreaterThan'
            threshold: 0
            failingPeriods: {
              numberOfEvaluationPeriods: 1
              minFailingPeriodsToAlert: 1
            }
          }
        ]
      }
      autoMitigate: true
      actions: {
        actionGroups: empty(alertEmail) ? [] : [
          alertGroup.id
        ]
      }
    }
  }
]

// The Function reads the secrets that its app settings reference.
resource functionReadsSecrets 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(keyVault.id, functionApp.id, keyVaultSecretsUserRoleId)
  scope: keyVault
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', keyVaultSecretsUserRoleId)
    principalId: functionApp.identity.principalId
    principalType: 'ServicePrincipal'
  }
}

// The Function reaches its storage with its identity (ADR 0017): blobs (leases, raw deliveries, the deployment package),
// queues and the table.
var functionStorageRoles = [
  storageBlobDataOwnerRoleId
  storageQueueDataContributorRoleId
  storageTableDataContributorRoleId
]

resource functionUsesStorage 'Microsoft.Authorization/roleAssignments@2022-04-01' = [
  for roleId in functionStorageRoles: {
    name: guid(storage.id, functionApp.id, roleId)
    scope: storage
    properties: {
      roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', roleId)
      principalId: functionApp.identity.principalId
      principalType: 'ServicePrincipal'
    }
  }
]

// Whoever deploys replays the poison queue (docs/runbooks/poison-queue.md): read the raw deliveries, move the messages.
var deployerStorageRoles = [
  storageBlobDataReaderRoleId
  storageQueueDataContributorRoleId
]

resource deployerReplaysPoison 'Microsoft.Authorization/roleAssignments@2022-04-01' = [
  for roleId in deployerStorageRoles: if (!empty(deployerPrincipalId)) {
    name: guid(storage.id, deployerPrincipalId, roleId)
    scope: storage
    properties: {
      roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', roleId)
      principalId: deployerPrincipalId
      principalType: deployerPrincipalType
    }
  }
]

// Whoever deploys writes the secrets. Without this role, even an Owner of the subscription cannot.
resource deployerWritesSecrets 'Microsoft.Authorization/roleAssignments@2022-04-01' = if (!empty(deployerPrincipalId)) {
  name: guid(keyVault.id, deployerPrincipalId, keyVaultSecretsOfficerRoleId)
  scope: keyVault
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', keyVaultSecretsOfficerRoleId)
    principalId: deployerPrincipalId
    principalType: deployerPrincipalType
  }
}

@description('Name of the Function App.')
output functionAppName string = functionApp.name

@description('Default host name of the Function App. The webhook URLs start with it.')
output defaultHostName string = functionApp.properties.defaultHostName

@description('Name of the Key Vault that holds the secrets.')
output keyVaultName string = keyVault.name

@description('Name of the storage account.')
output storageAccountName string = storage.name

@description('Object ID of the Function\'s managed identity. Add it to the Azure DevOps organization.')
output functionPrincipalId string = functionApp.identity.principalId
