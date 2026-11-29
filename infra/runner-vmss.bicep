targetScope = 'resourceGroup'

@description('Name of the VM Scale Set.')
param name string
param location string
@description('VM size for each Runner VM.')
param vmSize string
@description('Resource ID of a generalized, versioned runner image with runner bootstrap configured.')
param imageId string
@description('Resource ID of an existing subnet with outbound access to GitHub.')
param subnetId string
@description('Linux administrator username.')
param adminUsername string
@description('SSH public key for the Linux administrator.')
param adminSshPublicKey string

resource vmss 'Microsoft.Compute/virtualMachineScaleSets@2024-11-01' = {
  name: name
  location: location
  sku: {
    name: vmSize
    tier: 'Standard'
    capacity: 0
  }
  identity: {
    type: 'SystemAssigned'
  }
  properties: {
    orchestrationMode: 'Uniform'
    overprovision: false
    upgradePolicy: {
      mode: 'Manual'
    }
    virtualMachineProfile: {
      osProfile: {
        computerNamePrefix: 'runner'
        adminUsername: adminUsername
        linuxConfiguration: {
          disablePasswordAuthentication: true
          ssh: {
            publicKeys: [
              {
                path: '/home/${adminUsername}/.ssh/authorized_keys'
                keyData: adminSshPublicKey
              }
            ]
          }
        }
      }
      storageProfile: {
        imageReference: {
          id: imageId
        }
        osDisk: {
          createOption: 'FromImage'
          managedDisk: {
            storageAccountType: 'StandardSSD_LRS'
          }
        }
      }
      networkProfile: {
        networkInterfaceConfigurations: [
          {
            name: 'runner-nic'
            properties: {
              primary: true
              ipConfigurations: [
                {
                  name: 'runner-ip'
                  properties: {
                    primary: true
                    subnet: {
                      id: subnetId
                    }
                  }
                }
              ]
            }
          }
        ]
      }
    }
  }
}

output id string = vmss.id
output name string = vmss.name
output principalId string = vmss.identity.principalId
