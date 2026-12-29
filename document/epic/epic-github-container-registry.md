# Epic — Publish Campuchia to GHCR and deploy from Synology

**Status** Proposed

**Goal** Release from a browser and one NAS command. GitHub Actions tests and publishes the image. The operator chooses when Synology replaces the running app. Routine releases eliminate local builds, archive transfers, DSM image imports and manual YAML edits.

## Operator experience

1. Choose **Actions → Publish Campuchia → Run workflow** on the default branch. Review the source commit, image digest and database migration notes in the run summary.
2. On the NAS, run the proposed command `./deploy.sh ghcr.io/hp93/le-quyen-campuchia@sha256:<digest>` from the project directory. Copy the complete command from the summary.
3. Confirm the reported release and open the public site. Releases with database changes require the maintenance procedure in step 4 below.

The digest selects the exact image even if another build finishes before deployment. A commit tag makes releases easy to find in GitHub Packages.

## Implementation checklist

### 1. Confirm the deployment target

- [x] Record the NAS architecture with `uname -m` and check the installed Compose command and version. Build for `linux/amd64` on x86_64 or `linux/arm64` on aarch64.
- [x] Identify the running DSM project name, directory and active Compose file. Compare its app settings with [compose.yaml](../../scripts/compose.yaml). The repository also has a [different Compose file](../../scripts/docker-compose.yml) with different mounts. Explicitly select the live project and file in every deployment command.
- [x] Record the current image ID, tag, database version and mounted paths. Save the working project definition and confirm the current image is available for recovery.

### 2. Publish a private image from GitHub Actions

- [x] Add [publish.yml](../../.github/workflows/publish.yml) with [manual dispatch](https://docs.github.com/en/actions/how-tos/manage-workflow-runs/manually-run-a-workflow). Restrict publication to the default branch.
- [x] Set up .NET 10 and run `dotnet test Campuchia.slnx -c Release`, matching [build-release.ps1](../../scripts/build-release.ps1). Require success before publication.
- [x] Use Buildx with the existing [Dockerfile](../../Dockerfile) and NAS platform. Authenticate to GHCR with the workflow's `GITHUB_TOKEN`. Grant the publishing job `contents: read` and `packages: write`. Tag the image with the Git SHA and architecture and add source and revision labels.
- [x] Include the digest, source commit, release migration notes and deployment command in the summary.
- [ ] Run the workflow from the default branch with the NAS platform selected. Verify the package is private and linked to the repository after the first publish. Keep production configuration, certificates and NAS access on Synology. See [GHCR authentication and publishing](https://docs.github.com/en/packages/working-with-a-github-packages-registry/working-with-the-container-registry).

**Acceptance** A failed test prevents publication. A passing run produces a pullable image for the NAS and leaves the running release under operator control.

### 3. Rehearse on Synology

- [ ] Give the NAS deployment account package read access. Use a classic GitHub personal access token scoped to `read:packages` with `docker login ghcr.io --username <account> --password-stdin`. Supply the token through standard input under the same OS account that runs Docker. Document token renewal.
- [ ] Pull the digest while production is running. Start an isolated Compose project with a separate port, fresh data directory and test settings. Keep live SePay credentials and the public tunnel out of this project.
- [ ] Check `/healthz`, create test data, replace the container and verify persistence. Confirm the original DSM project is still running.

### 4. Automate the NAS update

- [ ] Add a NAS deployment script and parameterize the app image once in the DSM project, for example `image: ${CAMPUCHIA_IMAGE:?Image required}`. Persist the selected reference in the project's environment file so DSM can recreate the same release. Verify DSM resolves it during rehearsal.
- [ ] Publish the required SQLite schema version as an image label. Serialize deployments. Validate the repository and digest, pull first, check available backup space and compare the live database version with the image label. Pause before stopping the app if compatibility is unknown or maintenance is required. Verify legacy version-zero databases against the [documented starting schema](../../src/Database/migrations/README.md).
- [ ] For routine updates, stop the app, take the [documented backup](../deploy-synology.md#6-back-up-upgrade-and-recover), save the previous image reference and atomically update the selected image. Run [Compose up](https://docs.docker.com/reference/cli/docker/compose/up/) with `up -d app` against the existing project. Preserve the live UID/GID, DNS, ports, SQLite directory, keys, certificate and config mounts.
- [ ] For schema changes, have the operator stop the app, back up, apply and verify each required migration in order, then explicitly resume with the reviewed digest. Provide the SQL files from that exact release alongside the workflow output. The current Docker image includes the fresh schema only.
- [ ] Verify the running image against the pulled image ID and retry `/healthz` with a timeout. Record the successful digest and database version. On failure, report the failed stage and recovery instructions. Restart the previous app if backup fails before any database or image change.

### 5. Prove recovery and switch production

- [ ] Rehearse a failed pull, a failed health check and a rollback. A failed pull must leave the app serving traffic. For a compatible database, restore the previous image reference and recreate the service. For incompatible data, preserve the failed state and follow the runbook's matching backup restore procedure. Review intervening payments before reopening.
- [ ] Perform the first production deployment in a maintenance window. Verify DSM recognizes the existing project, public health, Google sign-in, an existing bill and receiving checks where enabled.
- [ ] Update the [Synology runbook](../deploy-synology.md) with the verified commands and rollback procedure. Retain the previous known-good image and matching backup. Keep the local archive build available for recovery.

**Done when** A second routine release succeeds from GitHub and one NAS command, the operator can identify the running commit, and a rehearsed rollback restores service. Automatic production updates and unattended database migrations are separate follow-up decisions.
