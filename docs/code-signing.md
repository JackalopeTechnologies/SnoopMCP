# Code signing

SnoopMCP's release build signs every file it builds from source, and the MSI, with
[Azure Artifact Signing](https://learn.microsoft.com/azure/artifact-signing/). Windows Defender
quarantined the unsigned injector launcher as a behaviour detection; a verified publisher is the
main thing Microsoft weighs for programs that legitimately load code into other processes.

## What gets signed

- Before WiX packs the installer: `SnoopMCP.*`, `Snoop.*` (the injector, built from the
  `external/snoopwpf` submodule) and `SampleWpfApp.*` executables and DLLs, and the installer's
  upgrade-actions DLL. `SnoopMCP.Installer/Get-SigningTargets.ps1` picks them and fails if a file the
  product needs is missing.
- After WiX: the MSI.
- Not signed: third-party libraries (ModelContextProtocol, H.NotifyIcon, Tomlyn, CommandLine and
  others) keep the form their publishers shipped. Signing them would put Jackalope's name on code
  it did not write.

Every signature is time-stamped, so it stays valid after the service's three-day certificate
expires. `SnoopMCP.Installer/Invoke-CodeSigning.ps1` reads each signature back and fails the build
if Windows does not accept it.

## Why the public repository cannot leak the signature

There is no key file and no password. The key lives in Microsoft's hardware security modules and
never leaves them. To sign, a caller needs an Azure sign-in that holds the signer role on the
certificate profile. The only such sign-in is the GitHub release job:

- Azure trusts a token that GitHub issues only to a job of `JackalopeTechnologies/SnoopMCP` running
  in its `release` environment. Forks, pull requests and other repositories get no such token.
- The `release` environment requires Doug's approval before the job starts, and only accepts `v*`
  tags.
- Each token lasts minutes. Nothing reusable is stored in GitHub.

## One-time setup (Doug)

Use the **personal** Azure account, not the Penske tenant. Until steps 1–6 are done, a tagged
release still builds, unsigned, with a warning on the run.

1. **Subscription.** In the Azure portal, signed in with the personal account, pick or create a
   pay-as-you-go subscription. Under the subscription's *Resource providers*, register
   `Microsoft.CodeSigning`.
2. **Artifact Signing account.** Create a resource group, then an *Artifact Signing account* in it:
   Basic tier (about US$10 a month), in a US region such as West US 2. Note the account name and its
   **Account URI** (for West US 2, `https://wus2.codesigning.azure.net`). The URI must match the
   region, or signing fails with 403.
3. **Identity validation** (portal only, 1–30 business days). On the account, under *Access control
   (IAM)*, give yourself the *Artifact Signing Identity Verifier* role. Then *Identity validations* >
   *New identity* > *Public*:
   - Organization: the legal name *Jackalope Technologies, Inc.*, its business address, website and
     business identifier. Microsoft requires at least three years of verifiable tax history.
   - Primary email: an individual's mailbox on the company's own domain, not a shared box.
   - Microsoft then asks the named person to prove their identity with a government ID through
     Microsoft Authenticator, and may ask for business documents.
   If the company does not qualify, an *Individual* validation in Doug's name works instead. The
   certificate then shows Doug's name, and the subscription's billing account must be of type
   Individual with the legal name and address on the ID.
4. **Certificate profile.** When validation shows *Completed*: *Certificate profiles* > *Create* >
   *Public Trust*. Choose the validation for *Verified CN and O*. Note the profile name.
5. **App registration for GitHub.** In Microsoft Entra ID (personal tenant), *App registrations* >
   *New registration*, for example "SnoopMCP release signing". Note its *Application (client) ID*
   and the *Directory (tenant) ID*. Under *Certificates & secrets* > *Federated credentials* > *Add*:
   - Scenario: *GitHub Actions deploying Azure resources*.
   - Organization `JackalopeTechnologies`, repository `SnoopMCP`, entity type *Environment*,
     environment name `release`.
   Do not create a client secret.
6. **Signer role.** On the certificate profile (not the whole account), *Access control (IAM)* >
   *Add role assignment* > *Artifact Signing Certificate Profile Signer*, assigned to the app from
   step 5.
7. **GitHub environment.** In the repository: *Settings* > *Environments* > *New environment*
   `release`.
   - *Required reviewers*: WyoDoug. Turn on *Prevent self-review* only if someone else will approve.
   - *Deployment branches and tags*: selected tags only, pattern `v*`.
   - *Environment variables* (identifiers, not secrets):

     | Name | Value |
     | --- | --- |
     | `AZURE_CLIENT_ID` | the app's client ID (step 5) |
     | `AZURE_TENANT_ID` | the personal tenant ID (step 5) |
     | `AZURE_SUBSCRIPTION_ID` | the subscription ID (step 1) |
     | `ARTIFACT_SIGNING_ENDPOINT` | the Account URI (step 2) |
     | `ARTIFACT_SIGNING_ACCOUNT` | the signing account name (step 2) |
     | `ARTIFACT_SIGNING_PROFILE` | the certificate profile name (step 4) |

   Step 7's environment and its approval rule can be set up right away. The release job uses the
   environment from this change on, so every tagged release waits for approval even before signing
   is configured.

## Checking a release

After the release job runs, download the MSI and check it in PowerShell:

```powershell
Get-AuthenticodeSignature .\SnoopMCP-<version>.msi | Format-List Status, SignerCertificate
```

`Status` should be `Valid` and the signer should name Jackalope Technologies, Inc. After installing,
the same check on `%LOCALAPPDATA%\SnoopMCP\injector\Snoop.InjectorLauncher.x64.exe` should match.

A new publisher still sees SmartScreen prompts until its signed downloads build reputation, which
Microsoft says takes several weeks. Reputation is tied to the verified identity, so it carries over
from release to release.

## Signing locally

Not needed for releases. To sign a local build by hand: install the Artifact Signing Client Tools
(`winget install -e --id Microsoft.Azure.ArtifactSigningClientTools`), `az login` to the personal
tenant with an account that has the signer role, write a `metadata.json` with `Endpoint`,
`CodeSigningAccountName` and `CertificateProfileName`, and run `build-installer.ps1` with
`-SigningMetadata`, `-SignToolPath` and `-SigningDlibPath`.
