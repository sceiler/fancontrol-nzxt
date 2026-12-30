# Signing releases

SignPath enrollment is pending. Local builds and ordinary CI artifacts are unsigned.
Only the manual signing job produces release candidates. It cannot publish a GitHub release.

## One-time setup after acceptance

1. Enable MFA on GitHub and SignPath for all maintainers. Follow the [Foundation requirements](https://signpath.org/terms).
2. In SignPath, link the GitHub trusted build system to this repository. Grant the [SignPath GitHub App](https://docs.signpath.io/trusted-build-systems/github) access only to this repository. Restrict signing to the reviewed workflow on main. Use the Foundation release policy with mandatory human approval.
3. Import [the artifact configuration](../.signpath/artifact-configuration.xml) into the project with the Foundation team. It expects GitHub's ZIP containing only FanControl.NzxtHub.dll. The required version parameter is the DLL ProductVersion including the commit SHA. Check the production certificate subject against the publisher check in scripts/verify-signature.ps1 before the first release.
4. In Settings → Environments create **signpath** and restrict deployment to the **main** branch only. Protect main against unreviewed changes to builds, scripts and workflows. Create these environment variables using the actual values shown by SignPath.

| Variable | Value |
| --- | --- |
| SIGNPATH_ORGANIZATION_ID | Organization ID |
| SIGNPATH_PROJECT_SLUG | Project slug |
| SIGNPATH_SIGNING_POLICY_SLUG | Release signing policy slug |
| SIGNPATH_ARTIFACT_CONFIGURATION_SLUG | Slug of the imported configuration |

5. Add **SIGNPATH_API_TOKEN** as an environment secret. Use a submitter-only token with no approval rights. Keep credentials out of the repository and logs.
6. Once signing is active, update the README status and include this attribution on the homepage and signed release pages.

> Free code signing provided by [SignPath.io](https://signpath.io/), certificate by [SignPath Foundation](https://signpath.org/).

## Prepare each signed release

1. Review the changes, update Directory.Build.props and README download examples for a new version, and merge the reviewed commit to main. Leave older release assets intact.
2. In Actions → Build and verify plugin → Run workflow, choose main and check the signing box. Verify the commit, version, workflow and DLL in SignPath before approving the request. The workflow waits up to one hour. If a request times out, check its status before starting another run.
3. Download the signed-release artifact. The job checks the embedded Windows signature, publisher, timestamp presence, original filename, product name and version before packaging. The DLL in the ZIP and the standalone file use identical bytes. Each has a SHA-256 file. Never publish unsigned-plugin artifacts as signed.
4. Test loading the signed DLL on a Smart App Control machine. Verify the expected sensors and controls before using fan curves. Tests alone cannot verify hardware behavior.
5. For a manually approved release, tag the exact workflow commit. Attach the four files inside the artifact and include the attribution above and the following link in the release notes.

[Code signing policy](https://github.com/sceiler/fancontrol-nzxt#code-signing-policy)

If verification fails, stop and investigate the signing request and certificate. Do not substitute the unsigned build.
