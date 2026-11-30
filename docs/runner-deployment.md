# Runner Control Plane deployment

This document describes the deployment implemented by `infra/main.bicep` and the GitHub Actions workflows.

## Provisioned topology

`infra/main.bicep` is a subscription-scope template. It creates:

- A resource group named `mm-ghshr-uks-prod-rg`
- A dedicated Linux App Service plan and web app named `mm-ghshr-uks-prod-asp` and `mm-ghshr-uks-prod-app`
- A dedicated worker App Service named `mm-ghshr-uks-prod-worker`
- A user-assigned managed identity named `mm-ghshr-uks-prod-id`
- A Key Vault named `mm-ghshr-uks-prod-kv`
- A storage account with Table Storage and a private data-protection blob container
- When a runner image is supplied, a custom VMSS operator role and a VM Scale Set named `mm-ghshr-uks-prod-vmss`

The template uses `uksouth` and the App Service plan defaults to the `B2` SKU. It always enables Table Storage and VMSS integration. Leave `vmssImageId` empty or whitespace to skip the VMSS, its custom role, and its role assignment. The control plane still targets the VMSS, so runner capacity operations cannot succeed until it exists. To provision it, supply `vmssImageId`, `vmssSubnetId`, and `vmssAdminSshPublicKey`; it starts at zero capacity.

The control-plane resources are deployed in the generated resource group. The template does not expose resource names or location parameters; names and region are fixed in `infra/main.bicep`.

## Deployment parameters

The required deployment parameters are:

| Parameter | Purpose |
| --- | --- |
| `entraSecretName` | Existing Entra client-secret name in the generated Key Vault |
| `githubTokenSecretName` | Existing GitHub token secret name in the generated Key Vault |
| `dataProtectionKeyName` | Existing Key Vault key used for ASP.NET Core data protection |
| `entraTenantId` | Entra tenant ID |
| `entraClientId` | Web/API application client ID |
| `entraApiAudience` | Expected v2 API token audience |
| `entraReadOnlyGroupId` | Reader security-group object ID |
| `entraOperatorGroupId` | Operator security-group object ID |
| `githubOrganization` | GitHub organization slug |
| `githubRunnerGroupId` | Positive organization Runner group ID |
| `runnerLabel` | Runner label; defaults to `linux-dotnet` |
| `imageWorkloadClientId` | App-only image-workload application client ID |
| `appServiceSku` | App Service SKU: `B1`, `B2`, or `B3`; defaults to `B2` |
| `vmssVmSize` | VMSS VM size; defaults to `Standard_D2s_v5` |
| `vmssImageId` | Resource ID of the generalized runner image |
| `vmssSubnetId` | Resource ID of the existing runner subnet |
| `vmssAdminUsername` | VMSS administrator name; defaults to `runneradmin` |
| `vmssAdminSshPublicKey` | SSH public key for the VMSS administrator |

See `infra/main.bicepparam` for an example parameter file. Keep secret values out of parameter files and source control; only Key Vault object names are passed to Bicep.

## Provisioning the infrastructure

Provision the Key Vault secrets and data-protection key before a complete deployment.

```bash
az login
az stack sub create \
  --name ghshr-prod \
  --location uksouth \
  --template-file infra/main.bicep \
  --parameters infra/main.bicepparam \
  --deny-settings-mode none \
  --action-on-unmanage detachAll
```

The deployer needs subscription-scope deployment permissions and permission to create the resource group, VMSS, custom role, role assignments, App Services, storage account, identity, and Key Vault objects. Preview changes before applying them:

```bash
az deployment sub what-if \
  --location uksouth \
  --template-file infra/main.bicep \
  --parameters infra/main.bicepparam
```

With `detachAll`, omitting a previously managed VMSS and its roles detaches them from the stack rather than deleting them. Review the stack and resource list before updating or deleting it.

## GitHub Actions deployment

The `build-infrastructure` job builds `infra/main.bicep`. The protected `deploy` job then creates or updates the subscription deployment stack from `infra/main.bicep` before deploying application packages.

The `deploy` job runs only for `main` in the protected `production` environment. It deploys the infrastructure and tested package directly to:

- `mm-ghshr-uks-prod-app`
- `mm-ghshr-uks-prod-worker`

Configure these production environment variables:

| Variable | Default |
| --- | --- |
| `ENTRA_SECRET_NAME` | Key Vault secret name containing the Entra client-secret value |
| `GITHUB_TOKEN_SECRET_NAME` | Key Vault secret name containing the GitHub token |
| `DATA_PROTECTION_KEY_NAME` | Key Vault key name used for data protection |
| `ENTRA_TENANT_ID` | Entra tenant ID |
| `ENTRA_CLIENT_ID` | Web/API app client ID |
| `ENTRA_API_AUDIENCE` | Expected v2 API audience |
| `ENTRA_READ_ONLY_GROUP_ID` | Reader security-group object ID |
| `ENTRA_OPERATOR_GROUP_ID` | Operator security-group object ID |
| `GITHUB_ORGANIZATION` | GitHub organization slug |
| `GITHUB_RUNNER_GROUP_ID` | Positive GitHub organization Runner group ID |
| `RUNNER_LABEL` | Runner label; defaults to `linux-dotnet` |
| `APP_SERVICE_SKU` | `B1`, `B2`, or `B3`; defaults to `B2` |
| `VMSS_VM_SIZE` | VM size; defaults to `Standard_D2s_v5` |
| `VMSS_IMAGE_ID` | Resource ID of the generalized runner image |
| `VMSS_SUBNET_ID` | Resource ID of the Runner VM subnet |
| `VMSS_ADMIN_USERNAME` | VMSS administrator name; defaults to `runneradmin` |
| `VMSS_ADMIN_SSH_PUBLIC_KEY` | SSH public key for the VMSS administrator |

The web app must use `BackgroundWorkers__Enabled=false` and `BackgroundWorkers__WorkerOnly=false`. The worker must use `BackgroundWorkers__Enabled=true` and `BackgroundWorkers__WorkerOnly=true`. Both must use table-backed state.

The workflow reads `appUrl` and `workerUrl` from the infrastructure deployment outputs, deploys and starts both App Services, and waits for `/health/ready` at those URLs. Package deployment may interrupt in-flight work; reconcile capacity locks and claimed image builds after interruptions.

The weekly image workflow uses the same fixed resource-group default and discovers `mm-ghshr-uks-prod-app` through Azure. Configure `AZURE_RESOURCE_GROUP` and `AZURE_WEBAPP_NAME` overrides only when provisioning with different names.

## Identity and permissions

Register a single-tenant Entra web/API application. Configure v2 access tokens and two distinct reader/operator security groups. Configure the exact HTTPS sign-in redirect:

`https://<actual-default-hostname>/signin-oidc`

and sign-out callback:

`https://<actual-default-hostname>/signout-callback-oidc`

The image workload must obtain an app-only token for `api://<api-client-id>/.default`. It must have `idtyp: app`, no `scp`, and an `azp` or `appid` matching `imageWorkloadClientId`. It may register image builds and report results but is not a reader or operator.

The managed identity is granted storage-table and blob access, Key Vault secret access, and the data-protection key permissions by the template. The VMSS custom role is assigned to the app identity at the VMSS scope.

The GitHub OIDC identity needs permissions to deploy and update the subscription, register subscription resource providers (including `Microsoft.VirtualMachineImages`), resource group, App Services, storage, Key Vault, role assignments, and VMSS resources used by the template. It also needs to create role assignments on the image gallery so the Image Builder managed identity can publish gallery artifacts.

## Validation

Before production use:

1. Build the template with `az bicep build --file infra/main.bicep --stdout`.
2. Run a subscription what-if using `infra/main.bicepparam`.
3. Verify the resource group, app, worker, plan, identity, Key Vault, storage tables, blob container, VMSS, custom role, and role assignments.
4. Verify Key Vault references are resolved and `/health/ready` succeeds for both apps.
5. Verify user reader/operator authorization and app-only image workload authorization.
6. Test package deployment and VMSS startup in an isolated environment before production.

Use a protected `production` GitHub environment and OIDC federation. Restrict environment access and secret visibility.
