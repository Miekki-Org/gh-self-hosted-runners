targetScope = 'subscription'

param entraTenantId string
param entraClientId string
param entraApiAudience string
param entraReadOnlyGroupId string
param entraOperatorGroupId string
param githubOrganization string
@minValue(1)
param githubRunnerGroupId int
param imageWorkloadClientId string

param runnerLabel string = 'linux-dotnet'

@description('Secret names in the Key Vault created by the control-plane module. Values are never passed to ARM.')
param entraSecretName string = 'EntraClientSecret'
param githubTokenSecretName string = 'GITHUBPAT'
@description('Existing Key Vault key used to wrap the shared ASP.NET Core data-protection key ring.')
param dataProtectionKeyName string = 'DataProtectionKey'

@description('Dedicated App Service and plan names. The plan must not be shared with other apps.')
@allowed([
  'B1'
  'B2'
  'B3'
])
param appServiceSku string = 'B2'

@description('VM size for a newly created VMSS.')
param vmssVmSize string = 'Standard_D2s_v5'
@description('Resource ID of a generalized, versioned runner image with runner bootstrap configured.')
param vmssImageId string = ''
@description('Resource ID of an existing subnet with outbound access to GitHub.')
param vmssSubnetId string = ''
param vmssAdminUsername string = 'runneradmin'
@description('SSH public key for the VMSS administrator.')
param vmssAdminSshPublicKey string = ''

var company string = 'mm'
var product string = 'ghshr'
var environmentName string = 'prod'
var locationShort string = 'uks'
var location string = 'uksouth'

var name = '${company}-${product}-${locationShort}-${environmentName}'

var webAppName string = '${company}-${product}-${locationShort}-${environmentName}-app'
var workerAppName string = '${company}-${product}-${locationShort}-${environmentName}-worker'
var appServicePlanName string = '${company}-${product}-${locationShort}-${environmentName}-asp'
var identityName string = '${company}-${product}-${locationShort}-${environmentName}-id'

var keyVaultName string = '${company}-${product}-${locationShort}-${environmentName}-kv'

var storageAccountName = '${take(toLower(replace('${company}${product}${locationShort}${environmentName}', '-', '')), 14)}st'

resource rg 'Microsoft.Resources/resourceGroups@2021-04-01' = {
  name: '${name}-rg'
  location: location
}

var deployVmss = !empty(trim(vmssImageId))
module runnerVmss 'runner-vmss.bicep' = if (deployVmss) {
  name: guid(deployment().name, name, 'runner-vmss')
  scope: rg
  params: {
    name: '${name}-vmss'
    location: location
    vmSize: vmssVmSize
    imageId: vmssImageId
    subnetId: vmssSubnetId
    adminUsername: vmssAdminUsername
    adminSshPublicKey: vmssAdminSshPublicKey
  }
}

resource vmssRole 'Microsoft.Authorization/roleDefinitions@2022-04-01' = if (deployVmss) {
  name: guid(rg.id, 'runner-vmss-control-plane')
  properties: {
    roleName: '${name}-${take(uniqueString(subscription().id), 8)}-vmss-operator'
    description: 'Read and scale the runner VM Scale Set.'
    type: 'CustomRole'
    assignableScopes: [
      rg.id
    ]
    permissions: [
      {
        actions: [
          'Microsoft.Compute/virtualMachineScaleSets/read'
          'Microsoft.Compute/virtualMachineScaleSets/write'
          'Microsoft.Compute/virtualMachineScaleSets/virtualMachines/read'
          'Microsoft.Compute/virtualMachineScaleSets/delete/action'
        ]
        notActions: []
        dataActions: []
        notDataActions: []
      }
    ]
  }
}

module controlPlane 'control-plane.bicep' = {
  name: guid(deployment().name, name, 'control-plane')
  scope: rg
  params: {
    company: company
    product: product
    environmentName: environmentName
    locationShort: locationShort
    location: location
    webAppName: webAppName
    workerAppName: workerAppName
    appServicePlanName: appServicePlanName
    identityName: identityName
    appServiceSku: appServiceSku
    keyVaultName: keyVaultName
    entraSecretName: entraSecretName
    githubTokenSecretName: githubTokenSecretName
    dataProtectionKeyName: dataProtectionKeyName
    entraTenantId: entraTenantId
    entraClientId: entraClientId
    entraApiAudience: entraApiAudience
    entraReadOnlyGroupId: entraReadOnlyGroupId
    entraOperatorGroupId: entraOperatorGroupId
    githubOrganization: githubOrganization
    githubRunnerGroupId: githubRunnerGroupId
    runnerLabel: runnerLabel
    imageWorkloadClientId: imageWorkloadClientId
    deployVmss: deployVmss
    vmssName: '${name}-vmss'
    vmssCustomRoleDefinitionId: vmssRole.id
    storageAccountName: storageAccountName
  }
  dependsOn: [
    runnerVmss
  ]
}

output appUrl string = controlPlane.outputs.appUrl
output workerUrl string = controlPlane.outputs.workerUrl
output tableStorageAccountName string = controlPlane.outputs.tableStorageAccountName
output tableStorageEndpoint string = controlPlane.outputs.tableStorageEndpoint
// output createdVmssId string = runnerVmss!.outputs.id
// output createdVmssPrincipalId string = runnerVmss!.outputs.principalId
output resourceGroupName string = rg.name
output webAppName string = controlPlane.outputs.webAppName
output workerAppName string = controlPlane.outputs.workerAppName
output createdVmssId string = deployVmss ? runnerVmss!.outputs.id : ''
output createdVmssPrincipalId string = deployVmss ? runnerVmss!.outputs.principalId : ''
