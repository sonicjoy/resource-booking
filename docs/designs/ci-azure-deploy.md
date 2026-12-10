# Auto-deploy main to the Azure demo, retire Railway

*   **Author:** Joe Luo
*   **Status:** Approved
*   **Date:** 2026-12-10

> 2026-12-10, after the switch-over: Railway had already been deleted before it began, so passages describing Railway as running or as a fallback are the plan as approved. What happened is under Switch-over order › Results.

--------------------------------------------------------------------------------

## Overview

The resource-booking app now runs on a temporary Azure demo that a client will be shown. It was deployed by hand on 2026-12-10 and is live at <https://rb-demo.whitedune-f0a37ed0.uksouth.azurecontainerapps.io>.

Everything sits in one resource group, `rg-resource-booking-demo` in UK South:

*   Container App `rb-demo`, in the Container Apps environment `rb-demo-env`. It runs in single-revision mode, so only the latest revision receives traffic.
*   Azure Container Registry `ca0ab08e82c3acr`.
*   PostgreSQL Flexible Server `pg-rb-demo-jd0go8` (B1ms, PostgreSQL 17).
*   A Log Analytics workspace that receives the app's logs.

`rb-demo` keeps the database connection string in an app secret named `db`, which feeds the app's `ConnectionStrings__Db` setting.

When this design was written, Railway hosted the older public demo. It redeployed `main` after CI passed, using settings kept in the Railway dashboard. Among them was the OpenAI key for the assistant, the app's chat panel that turns plain-language requests such as "a room for 8 tomorrow morning" into booking proposals.

This design makes GitHub Actions deploy every merge to `main` to Azure once the existing build-and-test job passes. A deploy counts as done only when the commit just built is the one answering. A repository switch stops deploys before the demo and after it. Railway is retired once Azure has shown one verified deploy.

## The Problem

Each Azure deploy today is a manual sequence on the author's machine:

1.  Build the image with Docker. Azure cannot build it, because ACR Tasks are blocked on this subscription.
2.  Push it to the registry.
3.  Point `rb-demo` at the new tag.

The steps are easy to get wrong in ways that do not show:

*   A stale local base image would ship an unpatched ASP.NET runtime. The 2026-12-10 security fix (GHSA-rqwp-67g9-2w53) reached the server only through the runtime image.
*   An image could be built from a commit that never passed CI.
*   `az containerapp update` reports success when the new revision is submitted, not when it runs. The app migrates the database before it starts listening, so a revision that fails to start goes unnoticed while the command looks fine.

Meanwhile Railway keeps deploying every merge and billing for a demo the author no longer wants. The README still sends readers there.

The proposed solution has two parts. A deploy job in the existing CI workflow builds the image on the runner, signs in to Azure without a stored password, updates `rb-demo`, and reports success only once `/healthz` answers with this commit's hash. Railway is then switched off and deleted.

## Goals

*   While the switch is on, every push to `main` whose build-and-test job passes is live on `rb-demo` by the end of its own workflow run. The one exception is a run still waiting for an earlier deploy when a newer push arrives. That run is cancelled, and the newer one deploys in its place.
*   The deploy job passes only when `/healthz`, requested over HTTPS, returns the full commit hash it built, within 5 minutes of the update. Otherwise it fails and prints the commands that show the container's logs.
*   GitHub stores no Azure password. It signs in through OIDC with a federated credential.
*   The image is built from the commit being deployed, from a freshly pulled base image. It is tagged with the commit hash, and the hash is also built into the image.
*   One repository variable, `AZURE_DEPLOY`, turns deploys on. When it is unset or anything other than `true` (compared without regard to case, so `TRUE` also deploys), the deploy job is skipped, not failed. The same switch is the code freeze before the client demo and the shutdown after it.
*   Pull requests never deploy and never receive Azure credentials.
*   The app on Azure has every setting it had on Railway, the OpenAI key included, before Railway is deleted.
*   Railway is retired after one verified Azure deploy: auto-deploy off first, then the service and its database deleted.
*   No document states that Railway hosts the app. After teardown, the only document edit left is the README's live-demo line.
*   Deleting the resource group removes every Azure object this design creates, the CI identity included. The rest of the teardown is the GitHub variables and two repository edits, listed in the teardown checklist.

## Non-Goals

*   A lasting host after the client demo. Once the resource group is deleted, the app has no live site.
*   Keeping any Railway data. The app seeds sample data on first start.
*   Running migrations as a step separate from app start-up (see Alternative G).
*   Staging environments, manual approval before deploy, automatic rollback, blue-green or canary releases.
*   Building images in Azure (ACR Tasks are blocked).
*   Branch protection on `main`. A direct push to `main` deploys like a merge; the author is the only collaborator.
*   Running the end-to-end suite against the deployed app. Its fixture resets the demo data (`POST /api/admin/reseed`).
*   Testing the deploy job's failure path live (see Alternative L).

## Open Questions

None open.

*   **Answered 2026-12-10 (S5): Contributor on `rb-demo` covers a revision update.** The first deploy updated the app without `Microsoft.App/managedEnvironments/join/action` on `rb-demo-env`, so the fallback role was not assigned and CI cannot delete or reconfigure the environment.
    *   **If a later deploy is refused that action:** assign Contributor on `rb-demo-env` with the command under One-time setup, then rerun. CI could then also delete or reconfigure the environment. A custom role holding only that action is not an option: it is defined at subscription level, so it would outlive the resource group and break the teardown goal.

## Decisions

Made by the author on 2026-12-10, while drafting and while resolving two rounds of design review:

*   **CI identity:** a user-assigned managed identity, `rb-demo-deploy`, inside the resource group, so that deleting the group deletes it.
*   **CI access:** AcrPush and Reader on the registry, and Contributor on `rb-demo`. Contributor on `rb-demo-env` is added only if a deploy is refused without it; the first deploy did not need it. Risks states what this allows.
*   **Registry admin user:** kept. `rb-demo` goes on pulling images with the admin password, which is stored as an app secret. This is an accepted shortcut for a temporary setup.
*   **Deploy trigger:** every merge to `main`, behind the `AZURE_DEPLOY` switch (Alternative A).
*   **Deploy order:** a concurrency group only, with no check that a commit is still the head of `main` (Alternative M).
*   **Failure output:** the job prints how to read the logs, not the console logs themselves, because the repository is public (Alternative N).
*   **Failure path:** not drilled live (Alternative L).
*   **Docs:** a dated note in each design doc, plus edits to the lines that state Railway hosts the app. The Azure details live in this document.
*   **Teardown:** a checklist, not a script (Alternative K).

## Critical User Journeys (CUJs)

### CUJ 1: A merge reaches the demo

*   **Given:** `AZURE_DEPLOY` is `true`, and the identity and its roles exist.
*   **When:** a pull request is merged into `main`.
*   **Then:**
    1.  build-and-test passes.
    2.  The deploy job builds `rb-demo:<sha>` from a freshly pulled base image, with the hash built in, and pushes it.
    3.  It updates `rb-demo`, with one replica at most.
    4.  Within 5 minutes, `/healthz` returns `"build": "<sha>"`.
    5.  The job is green.

### CUJ 2: A deploy whose app cannot start fails

*   **Given:** the same as CUJ 1, but the new revision cannot start. For example, its migration throws, or it cannot reach the database.
*   **When:** the deploy job runs.
*   **Then:**
    1.  `/healthz` never returns the new hash, so after 5 minutes the job fails.
    2.  The job prints the commands for reading the system and console logs.
    3.  The author reads the logs, then fixes the cause or redeploys the previous image (Rollback).
*   **How this is checked:** by reading the workflow. It is not drilled live (Alternative L).

### CUJ 3: Freeze before the demo, and pull requests

*   **Given:** `AZURE_DEPLOY` is unset or `false`.
*   **When:** a pull request is opened, or a commit lands on `main`.
*   **Then:** build-and-test runs as it does today. The deploy job shows as skipped, the site is not touched, and no Azure token is requested.

### CUJ 4: Railway retired

*   **Given:** every Railway setting has been copied to `rb-demo`, and CUJ 1 has passed once.
*   **When:** the author turns off Railway's auto-deploy, then deletes the Railway service and its database.
*   **Then:**
    *   Merges deploy only to Azure.
    *   The assistant still answers on Azure.
    *   No document states that Railway hosts the app.

### CUJ 5: Teardown after the demo

*   **Given:** the client demo is over.
*   **When:** the author works through the teardown checklist.
*   **Then:**
    *   No deploy can start.
    *   The resource group is gone, and with it the identity, the registry, the database and the app.
    *   The GitHub variables are gone.
    *   `rb-demo.sonicjoy-solutions.com` no longer resolves.
    *   The two repository edits are made.

## Technical Plan (Architecture)

### Overview of the flow

```text
push to main ──► ci.yml
                  │
                  ├─ job build-and-test   (unchanged)
                  │
                  └─ job deploy   needs: build-and-test
                       if: push && ref == main && vars.AZURE_DEPLOY == 'true'
                       permissions: id-token: write, contents: read
                       concurrency: group azure-deploy, cancel-in-progress: false
                         │
                         1. azure/login (OIDC; client, tenant and subscription IDs from repo variables)
                         2. docker build --pull --build-arg BUILD_SHA=<sha> -t <acr>/rb-demo:<sha>
                         3. az acr login; docker push
                         4. az containerapp update --image <acr>/rb-demo:<sha> --max-replicas 1
                         5. health loop: /healthz every 10 s, for at most 5 min, until build == <sha>
                         6. if failure(): print system log (best effort) and the commands for full logs
```

### The deploy job

The job goes into the existing `.github/workflows/ci.yml`, after `build-and-test`. Because it is in the same workflow, it can depend on that job directly.

Its condition is false on `pull_request` events and when the switch is off, so pull requests never request an Azure token. `id-token: write` is set on the deploy job only, and the workflow's default permissions drop to `contents: read`. The job uses no GitHub `environment:`, because one would change the OIDC subject the federated credential matches.

The concurrency group lets one deploy run at a time. GitHub keeps at most one more run waiting, and replaces it if a newer one arrives. Two merges whose tests finish in the opposite order can leave the older commit live until the next merge or a rerun. `/healthz` shows which commit is live, and Risks accepts this.

The deploy command sets only the image and `--max-replicas 1`. Minimum replicas belong to the operator (see The demo window).

Fixed values go in the job's `env:`: `RG=rg-resource-booking-demo`, `APP=rb-demo`, `ACR=ca0ab08e82c3acr`, and `URL` (the site address above). The client, tenant and subscription IDs live in repository variables, not secrets, because they are identifiers; the federated credential is what grants access. `actions/checkout` and `azure/login` are pinned to the full commit SHAs of their `v4` and `v2` releases, with the tag in a comment, because every step in this job can request an Azure token. The job has `timeout-minutes: 20`, so a hung push or update cannot hold the concurrency group for GitHub's 6-hour default. A job stopped by that limit is cancelled rather than failed, so the log step below does not run; this is accepted, and the commands are in Rollback and One-time setup.

The image is referred to as `$ACR.azurecr.io/rb-demo:${{ github.sha }}`. The steps are:

1.  `actions/checkout@<sha> # v4`.
2.  `azure/login@<sha> # v2`, with `client-id`, `tenant-id` and `subscription-id` from `vars`.
3.  `docker build --pull --build-arg BUILD_SHA=${{ github.sha }} -t <image> .`, then `az acr login -n $ACR` and `docker push <image>`.
4.  `az containerapp update -g $RG -n $APP --image <image> --max-replicas 1`.
5.  The health loop, below.
6.  With `if: failure()`:
    *   `az containerapp logs show -g $RG -n $APP --type system --tail 100 || true`;
    *   then an `echo` of the console-log command and the portal's Log stream location, for the author to use locally.

### How the job knows the new version is the one answering

The commit hash goes into the image:

*   The Dockerfile's final stage gains `ARG BUILD_SHA` and `ENV BUILD_SHA=$BUILD_SHA`.
*   `/healthz` reads `BUILD_SHA` from configuration and adds `"build"` to its body. The value is null when the setting is unset or empty. A build without `--build-arg` sets it to an empty string.

The health loop requests `/healthz` every 10 seconds until a 5-minute deadline. Each request has a 10-second limit; the loop is bounded by the deadline rather than a count of tries, because slow requests would otherwise stretch it. A failed request, a non-200 answer, a body that is not JSON, or a different hash all mean "not yet". The runner's shell stops on the first failing command, so every request is guarded:

```bash
deadline=$((SECONDS + 300)); i=0
while [ "$SECONDS" -lt "$deadline" ]; do
  i=$((i + 1))
  build=$(curl -s --max-time 10 "$URL/healthz" | jq -r '.build // empty' 2>/dev/null || true)
  if [ "$build" = "$GITHUB_SHA" ]; then echo "Live: $build"; exit 0; fi
  echo "Try $i: build='$build'"; sleep 10
done
echo "::error::/healthz did not report $GITHUB_SHA within 5 minutes"; exit 1
```

When the deploy is of a new commit, a match proves three things:

*   **The new revision is the one serving.** The old revision reports another hash, or none. The image running today was built by hand without the field, so the first deploy is a real test.
*   **Its migration finished.** The app migrates and seeds before it listens (`Program.cs:49-57`).
*   **It runs this commit's image.** The hash comes from inside the image.

A rerun of a commit that is already live matches at once, because the old revision already reports that hash. That still meets the goal, since the commit that was built is the one answering, but it proves nothing about the new revision.

With minimum replicas 0, the first request also starts the container. The 5-minute window covers a cold start; one took 17 seconds on 2026-12-10, including creating the schema. Because the hash is part of the image, rolling back to an older image also reports the older hash.

The repository is public, so its Actions logs are public too. The failure step therefore prints only the system log (revision provisioning, image pull, restarts) and never the app's console output, which could contain what users typed.

### One-time setup

The author runs these once, as Owner of the subscription, in PowerShell with the Azure CLI and `gh` signed in:

```powershell
$rg = "rg-resource-booking-demo"
az identity create -g $rg -n rb-demo-deploy
az identity federated-credential create -g $rg --identity-name rb-demo-deploy -n github-main `
  --issuer https://token.actions.githubusercontent.com `
  --subject repo:sonicjoy@5244412/resource-booking@1472258762:ref:refs/heads/main `
  --audiences api://AzureADTokenExchange
# The subject uses numeric IDs because the repository's OIDC setting has use_immutable_subject: true.
# If that setting changes, the subject becomes repo:sonicjoy/resource-booking:ref:refs/heads/main.
$principal = az identity show -g $rg -n rb-demo-deploy --query principalId -o tsv
$acrId = az acr show -n ca0ab08e82c3acr --query id -o tsv
$appId = az containerapp show -g $rg -n rb-demo --query id -o tsv
az role assignment create --assignee-object-id $principal --assignee-principal-type ServicePrincipal --role AcrPush --scope $acrId
az role assignment create --assignee-object-id $principal --assignee-principal-type ServicePrincipal --role Reader --scope $acrId
az role assignment create --assignee-object-id $principal --assignee-principal-type ServicePrincipal --role Contributor --scope $appId
gh variable set AZURE_CLIENT_ID --body (az identity show -g $rg -n rb-demo-deploy --query clientId -o tsv)
gh variable set AZURE_TENANT_ID --body (az account show --query tenantId -o tsv)
gh variable set AZURE_SUBSCRIPTION_ID --body (az account show --query id -o tsv)
```

What each role allows:

*   **AcrPush:** pushing images.
*   **Reader on the registry:** lets `az acr login` look the registry up.
*   **Contributor on `rb-demo`:** updating the app and reading its system log.

Only if a deploy is refused `join/action` (Open Questions), also run:

```powershell
$envId = az containerapp env show -g $rg -n rb-demo-env --query id -o tsv
az role assignment create --assignee-object-id $principal --assignee-principal-type ServicePrincipal --role Contributor --scope $envId
```

### Settings parity before Railway goes

The README's Settings table lists the settings the app reads: `ConnectionStrings__Db`, `OpenAI__ApiKey`, `OpenAI__Model`, the `Assistant__*` limits and `Demo__ReseedWindowSeconds`. The app also reads `Booking__TimeZone` (`Program.cs:13`).

1.  List Railway's variables in the Railway dashboard.
2.  Copy each of those settings that has a value. The author types the OpenAI key:

    ```powershell
    az containerapp secret set -g rg-resource-booking-demo -n rb-demo --secrets "openai=<key>"
    az containerapp update -g rg-resource-booking-demo -n rb-demo --set-env-vars "OpenAI__ApiKey=secretref:openai" "OpenAI__Model=<value>" ...
    ```

3.  Do not copy Railway's own variables (`PG*`, `RAILWAY_*`) or its connection string; `rb-demo` already has its own, in the `db` secret.
4.  Check: sign in on the Azure site, open the assistant and ask for "a room for 4 tomorrow at 10". The check passes when the reply is a booking proposal, not "isn't set up".

### Switch-over order

Steps here are numbered S1–S7, to keep them apart from the implementation plan's steps.

*   **S1. PR 1 (code):** the `/healthz` field, the Dockerfile `ARG`/`ENV` and the deploy job. Opened with `AZURE_DEPLOY` unset.
*   **S2. Settings parity** (above), then the assistant check.
*   **S3. Turn off Railway's auto-deploy** in the Railway dashboard, so that merging PR 1 does not redeploy Railway.
*   **S4. Merge PR 1.** The merge's run shows `deploy` as skipped (CUJ 3).
*   **S5. First deploy.**
    1.  Run the one-time setup.
    2.  Set `AZURE_DEPLOY=true` (`gh variable set AZURE_DEPLOY --body true`).
    3.  Rerun the latest workflow run on `main`. CUJ 1 passes when the deploy log shows `Live: <sha>` for that run's commit.
    4.  If a role is refused, apply the Open Questions fallback and rerun.
*   **S6. Delete Railway:** the service and its database. Nothing is kept.
*   **S7. PR 2 (docs):** the edits under Docs.

As planned: up to S6, the change can be undone by reverting PR 1 and turning Railway's auto-deploy back on; after S6, Railway cannot be restored. As it happened, Railway was gone before S1 (Results).

#### Results (2026-12-10)

*   **S2:** Railway's settings could not be read, because Railway had already been deleted (S3 and S6 below). So settings parity could not be checked against Railway. `rb-demo` has its own connection string (the `db` secret) and the OpenAI key, which the author set; every other setting is unset, so the app uses its defaults (README › Settings). Any value Railway had overridden is lost. The assistant check passed: "a room for 4 tomorrow at 10" returned a proposal.
*   **S3 and S6:** nothing to do. The author had deleted the Railway service and its database before the switch-over, so the fallback this order protects (Alternative C) did not exist during S5.
*   **S4:** #18 merged as `8b42402`; its run showed `deploy` skipped. The pull request's own run also skipped `deploy` (CUJ 3).
*   **S5:** run 48582315409.
    *   Attempt 2 failed at `azure/login` with `AADSTS700213`. This repository's OIDC subject setting uses immutable IDs (`gh api repos/sonicjoy/resource-booking/actions/oidc/customization/sub` returns `use_immutable_subject: true`), so GitHub presents the subject with the owner's and repository's numeric IDs, `repo:sonicjoy@5244412/resource-booking@1472258762:ref:refs/heads/main`, not the name-only form. The credential was updated to that subject; One-time setup now shows it. Nothing reached the app.
    *   Attempt 3 passed: the image was pushed, revision `rb-demo--0000002` was created, and the health loop logged `Live: 8b42402…` about 30 seconds after the update (CUJ 1).
*   **S7:** PR #19.

### The demo window

*   **Before demo day:** set `AZURE_DEPLOY=false`, then check in the Actions tab that no deploy is running or waiting. A run that is already waiting started before the switch changed, so it still deploys.
*   **During the window:** set minimum replicas to 1 (`az containerapp update -g rg-resource-booking-demo -n rb-demo --min-replicas 1`), so the client never waits for a cold start. Open the site a few minutes before the demo.
*   **Afterwards:** set minimum replicas back to 0 with the same command. Deploys do not change it.
*   **Address shown to the client:** <https://rb-demo.sonicjoy-solutions.com>, added on 2026-12-10. Two records at the domain's DNS host (GoDaddy) point it at the app: a CNAME `rb-demo` → `rb-demo.whitedune-f0a37ed0.uksouth.azurecontainerapps.io`, and a TXT `asuid.rb-demo` holding the app's domain verification ID. The app serves it with a free managed certificate bound in `rb-demo-env`. The `azurecontainerapps.io` address keeps working, and CI's health check stays on it.

### Rollback

*   **A bad commit that starts:**
    1.  Redeploy the previous image: `az containerapp update -g rg-resource-booking-demo -n rb-demo --image ca0ab08e82c3acr.azurecr.io/rb-demo:<previous sha> --max-replicas 1`. Every image stays in the registry under its commit tag (a rerun of a commit rebuilds it from a fresh base image and replaces that tag), and `/healthz` then reports the previous hash.
    2.  Revert the commit on `main`.
*   **A failure caused outside the code** (a setting or secret): rerunning the same commit does not restart the app, because the image in its template is unchanged and so no new revision is made. After fixing the cause, run `az containerapp revision restart -g rg-resource-booking-demo -n rb-demo --revision <name>` (the name is in `az containerapp revision list`).
*   **A migration that changes data or schema:** rolling back the image does not roll back the database.
    *   `resource-booking.md` (bullet "Overlapping deploys") requires migrations to stay backward-compatible. This design reads that as "no dropped or renamed columns in the release that stops using them".
    *   For a destructive mistake, PostgreSQL Flexible Server can restore to any point in its 7-day backup window, into a new server.
    *   For demo data, reseeding is usually enough: `POST /api/admin/reseed`, called as an admin.

### Docs

*   **`README.md`:**
    *   The "Live demo" bullet becomes: "**Live demo:** <https://rb-demo.whitedune-f0a37ed0.uksouth.azurecontainerapps.io>, available until the client demo. Sign in as any seeded user: Ana and Ben are employees, Sam is an admin. The assistant runs on OpenAI's gpt-6-luna, within a daily token budget shared by all visitors."
    *   In the Stack paragraph, "It is hosted on Railway from the `Dockerfile`." becomes "It runs from the `Dockerfile` on a container host; deploys from `main` are described in [docs/designs/ci-azure-deploy.md](docs/designs/ci-azure-deploy.md)."
*   **`docs/designs/resource-booking.md`:**
    *   Add a dated note under the header: "2026-12-10: hosting moved from Railway, since deleted, to a temporary Azure demo; see ci-azure-deploy.md. Later mentions of Railway (build plan, platform checks, risks, the deployed check) are history."
    *   The hosting bullet "**Railway:** runs one app service, …" becomes "**Hosting:** one app container, limited to one replica, and one PostgreSQL database. `main` deploys after CI passes while deploys are switched on (see ci-azure-deploy.md)."
    *   In the "Secrets" bullet, "a Railway variable" becomes "a secret on the host".
*   **`docs/designs/concepts_brief.md`:** the same dated note, under the header. (`concept_context.md` was listed here in error: it is kept out of the repository by `.git/info/exclude`.)
*   **Check:** run `git grep -n -i railway README.md docs/designs`. The expected matches are:
    *   the two dated notes;
    *   `resource-booking.md`: the platform checks, the "Overlapping deploys" bullet, build-plan steps 1–2 and the deployed check;
    *   `concepts_brief.md`: the stack line and the day-one checks;
    *   this document.

    Any other match is an edit that was missed.

### Teardown checklist

Run after the client demo, in this order:

1.  Delete the switch: `gh variable delete AZURE_DEPLOY`.
2.  In the Actions tab, check that no deploy is running or waiting.
3.  At the domain's DNS host (GoDaddy), delete the CNAME `rb-demo` and the TXT `asuid.rb-demo` from sonicjoy-solutions.com, and check that `rb-demo.sonicjoy-solutions.com` no longer resolves. Do this before step 4: a CNAME left pointing at a deleted app's address is a dangling record, and someone who later claims that address could serve their own content under the domain.
4.  Delete the resource group: `az group delete -n rg-resource-booking-demo`. Check the name before confirming. This removes the app, registry, database, logs, and the CI identity with its credential and role assignments.
5.  Delete the other variables: `gh variable delete AZURE_CLIENT_ID`, then the same for `AZURE_TENANT_ID` and `AZURE_SUBSCRIPTION_ID`.
6.  In one PR, make the two repository edits:
    *   the README's live-demo bullet says there is no live demo;
    *   the `deploy` job is removed from `ci.yml`.

    The `build` field and the Dockerfile `ARG`/`ENV` may stay. They are harmless and name no host.

## Alternatives Considered

### Alternative A: A deploy started by hand, instead of every merge

*   **Pros:** A `workflow_dispatch` trigger with `needs: build-and-test` still deploys only commits that passed CI, from a fresh base image, under the same OIDC subject. It also removes the switch, the waiting-run gap at the freeze, the out-of-order case, and one teardown step.
*   **Cons:** Every deploy needs a click, so the demo can fall behind `main` without anyone noticing.
*   **Reason for Rejection:** Rejected by author. Every merge should reach the demo without a manual step, and the switch is the accepted cost.

### Alternative B: Keep Railway running beside Azure

*   **Pros:** A second live copy, and a fallback if Azure fails.
*   **Cons:** Two deploy targets, two bills, and a README that must explain which demo is real.
*   **Reason for Rejection:** Rejected by author. Railway is no longer wanted. The plan kept it as a fallback until S5 passed; in the event it was deleted before the switch-over (Results).

### Alternative C: Delete Railway at the same step as switching on Azure

*   **Pros:** One step fewer.
*   **Cons:** Deleting Railway cannot be undone. The first Azure deploy is the first test of the identity, the roles and the registry login together, and the OpenAI key exists only on Railway until S2.
*   **Reason for Rejection:** Rejected by author after the brainstorm review.

### Alternative D: Keep Railway's data

*   **Pros:** The public demo's bookings, traces and token-usage history survive.
*   **Cons:** It needs a dump and restore between hosts. It also needs a check that the restored bookings satisfy the database's exclusion constraint, the PostgreSQL rule that rejects two overlapping bookings of the same resource. A fresh database seeds itself.
*   **Reason for Rejection:** Rejected by author. That data has no value for the client demo.

### Alternative E: Build the image in Azure

*   **Pros:** No Docker on the runner; `az acr build` does it in one command.
*   **Cons:** None that matter here.
*   **Reason for Rejection:** Not possible. ACR Tasks are blocked on this subscription (`TasksOperationsNotAllowed`, 2026-12-10).

### Alternative F: Approve each deploy, or deploy only on tags

*   **Pros:** A person decides when the client-facing demo changes.
*   **Cons:** Every deploy waits on that person. A GitHub `environment:` also changes the OIDC subject the credential must match.
*   **Reason for Rejection:** Rejected by author, for the same reason as A. The freeze uses the switch instead.

### Alternative G: Run migrations before switching versions

*   **Pros:** A failed migration stops the deploy before any new version starts.
*   **Cons:**
    *   **From the runner:** needs the database password in GitHub. The "Azure services" firewall rule probably admits GitHub's runners already.
    *   **As a Container Apps Job:** adds a resource, a migrate-only entry point and a role.
    *   **Either way:** the app already migrates on start, and PostgreSQL rolls back a migration that throws.
*   **Reason for Rejection:** Rejected by author after the brainstorm review. It is not worth the extra parts for a temporary demo.

### Alternative H: Contributor on the resource group, or a custom role

*   **Pros:** One assignment on the group never needs a role added later. A custom role is the narrowest option.
*   **Cons:** Contributor on the group can delete the database server and the registry, and read every secret in the group. A custom role is defined at subscription level, so it outlives the group, and a missing action fails in the middle of a deploy.
*   **Reason for Rejection:** Rejected by author in favour of built-in roles on the registry and the app, plus the environment only if needed.

### Alternative I: A managed identity for image pulls, with the registry's admin user off

*   **Pros:** No registry password anywhere.
*   **Cons:** Several one-time commands, and a short window in which a slow role assignment makes a pull fail.
*   **Reason for Rejection:** Rejected by author for a temporary setup. The goal is limited to "GitHub stores no Azure password".

### Alternative J: Replace Railway with Azure throughout the docs, or edit the README only

*   **Pros:** A more mechanical edit, or a smaller one.
*   **Cons:** Replacing every mention rewrites an approved design's history, and becomes wrong again at teardown. Editing only the README leaves `resource-booking.md` saying Railway hosts the app.
*   **Reason for Rejection:** Rejected by author in favour of dated notes and edits to the lines that state the current host.

### Alternative K: An Entra app registration with a teardown script

*   **Pros:** The usual GitHub OIDC setup. A script runs the teardown in one command.
*   **Cons:** The app registration lives in the tenant, so it survives the group's deletion and still trusts `main`. The script would need Pester tests and a CI step, all for one run, and its "group contains `rb-demo`" guard would block any rerun after a partial failure.
*   **Reason for Rejection:** Rejected by author in favour of a managed identity inside the group and a checklist.

### Alternative L: Drill the failure path live

*   **Pros:** It shows CUJ 2 happening, and what happens to the old revision.
*   **Cons:** A rerun of the live commit matches at once, so a real drill needs:
    *   a forced new revision (`--revision-suffix`);
    *   a revision name in `/healthz`;
    *   a second condition in the health loop;
    *   a broken `db` secret on the only demo.

    With minimum replicas 0, the old revision also cold-starts with the broken secret. Nothing in this design depends on the answer.
*   **Reason for Rejection:** Rejected by author in the second design review. The first deploy is a real test of the success path, and the failure path is checked by reading the workflow.

### Alternative M: Skip a deploy whose commit is no longer the head of `main`

*   **Pros:** The latest commit always ends up live, even when tests finish out of order.
*   **Cons:** A step cannot end a job green; every later step would need an `if:`. A green run could then mean nothing was deployed, which also confuses S5's check.
*   **Reason for Rejection:** Rejected by author in the second design review. With one author, out-of-order finishes are rare, `/healthz` shows them, and the next merge corrects them.

### Alternative N: Print console logs in CI, with a Log Analytics fallback

*   **Pros:** The cause of a failure is visible in the job log.
*   **Cons:**
    *   The repository is public, and console output can contain what users typed.
    *   `az containerapp logs show` needs a live replica.
    *   A fallback needs a Log Analytics role, the workspace ID and queries.
*   **Reason for Rejection:** Rejected by author in the second design review. The author's own sign-in can read the logs.

--------------------------------------------------------------------------------

## Non-Functional Requirements, Risks & Mitigations

*   **One replica.**
    *   **Risk:** migrate-on-start (`Program.cs:49`) is safe only with a single replica, and during a deploy the old and new revisions can run side by side.
    *   **Mitigation:** every deploy sets `--max-replicas 1`, and migrations stay backward-compatible (Rollback).
*   **What CI can reach.**
    *   **Risk:**
        *   The federated credential trusts any job on `main` of `sonicjoy/resource-booking` that can request an OIDC token, whatever started it: a push, an issue comment, a schedule or a manual run. On a public repository, anyone can start some of these. Today `ci.yml` is the only workflow and only `deploy` has `id-token: write`; while the credential exists, no other job or workflow may be given that permission (a comment in `ci.yml` says so).
        *   Contributor on `rb-demo` can read the app's secrets: the connection string with the database password, the OpenAI key and the registry admin password. It can also run any image as the app, and so reach the database.
        *   CI cannot delete the database server or the registry. It cannot delete the environment either: the first deploy needed no role on it (Open Questions).
    *   **Accepted:** for a temporary demo whose workflows on `main` only the author can change. Pull-request runs cannot request a token.
*   **Database firewall.**
    *   **Risk:** the "Azure services" rule admits any Azure-hosted address.
    *   **Accepted:** the database still needs its password, and an image CI runs as the app already has both. Narrowing the rule would remove no reach CI has.
*   **Registry admin password.**
    *   **Risk:** it can push images, and it sits in an app secret that CI can read.
    *   **Accepted:** see Alternative I.
*   **First deploy refused a role.**
    *   **Mitigation:** the Open Questions fallback, then rerun. On 2026-12-10 Railway was already deleted, so a failed first deploy had no fallback host; the hand-deployed image kept serving.
*   **Out-of-order deploys.**
    *   **Risk:** an older commit can stay live until the next merge.
    *   **Accepted:** see Alternative M. `/healthz` shows which commit is live.
*   **A deploy still waiting when the freeze starts.**
    *   **Mitigation:** the demo-window step checks that no run is running or waiting after the switch is turned off.
*   **Rollback.**
    *   **Mitigation:** images roll back by commit tag.
    *   **Risk:** the database does not roll back.
    *   **Accepted:** it relies on backward-compatible migrations and point-in-time restore.
*   **Logs.**
    *   **Mitigation:** only the system log reaches the public Actions log; console output stays in Azure.
*   **Cost.**
    *   **Risk:** a job holding the credential could also raise the app's replicas and size, and so the bill.
    *   **Accepted:**
        *   Compute stays near zero between visits with minimum replicas 0.
        *   The PostgreSQL server and the registry bill until teardown.
        *   Each merge's run takes longer by one Docker build and push.

--------------------------------------------------------------------------------

## Detailed Implementation Plan

Steps 1–3 are code, in PR 1 on branch `ci/azure-deploy`. Steps 4–8 follow the switch-over order (S2–S7). Steps marked *(ops)* change no repository file.

Test tiers (defined in dev-flow's test-rigor skill): basic = examples, error cases and boundaries; standard = + property tests; high = + model-based and mutation tests; critical = + bounded model checking; proven = + formal proof.

1.  **`/healthz` reports the commit.**
    *   **Change:** in `HealthEndpoints.MapHealthEndpoints`, the `/healthz` handler takes `IConfiguration` as a handler parameter. The method's signature and `Program.cs` do not change. The handler returns `{"status":"ok","build":<BUILD_SHA, or null when it is unset or empty>}`.
    *   **Tests:** in `StartupTests.cs`, using `ApiFactory.CreateAsync(db, settings: …)`:
        *   `BUILD_SHA=abc123` gives `build` `"abc123"`;
        *   `BUILD_SHA=""` gives null;
        *   unset gives null, with `status` `ok`;
        *   every case answers without sign-in.
    *   **Tier: basic.** One configuration value, with its empty case.
2.  **Dockerfile.**
    *   **Change:** add `ARG BUILD_SHA` and `ENV BUILD_SHA=$BUILD_SHA` to the final (`aspnet`) stage.
    *   **Checks:**
        *   `docker build --pull --build-arg BUILD_SHA=test -t rb:test .`, then `docker inspect rb:test --format '{{.Config.Env}}'` lists `BUILD_SHA=test`.
        *   Then run it against a local database:

            ```powershell
            docker network create rb
            docker run -d --name rb-pg --network rb -e POSTGRES_PASSWORD=dev postgres:17
            docker run -d --name rb-app --network rb -p 8080:8080 -e "ConnectionStrings__Db=Host=rb-pg;Database=postgres;Username=postgres;Password=dev" rb:test
            curl.exe http://localhost:8080/healthz
            ```

            The answer contains `"build":"test"`. Then remove both containers and the network.
    *   **Tier: basic.** Two lines; CUJ 1 also checks them.
3.  **Deploy job in `ci.yml`.**
    *   **Change:** add workflow-level `permissions: contents: read`, and the `deploy` job with the condition, permissions, concurrency, `env:` and steps given under The deploy job and the health loop.
    *   **Checks:**
        *   CUJ 3 is checked at step 6, and CUJ 1 at step 7.
        *   The timeout and failure steps are checked by reading them, not by a run (Alternative L).
    *   **Tier: basic.** Configuration and a short shell loop.
4.  *(ops)* **Settings parity and the assistant check (S2).**
    *   **Tier: basic.** Checked by the assistant's reply.
5.  *(ops)* **Turn off Railway's auto-deploy (S3).**
    *   **Tier: basic.** Checked at step 6, when Railway shows no new deploy.
6.  *(ops)* **Merge PR 1 with `AZURE_DEPLOY` unset (S4).** The merge's run shows `deploy` as skipped.
    *   **Tier: basic.** This is CUJ 3.
7.  *(ops)* **One-time setup and first deploy (S5).** Record the answer to the Open Question in this document.
    *   **Tier: basic.** The first real run is the test.
8.  *(ops)* **Delete Railway (S6).** Do this only after step 7 has passed.
    *   **Tier: basic.** It cannot be undone, which is why it waits for step 7.
9.  **PR 2: docs (S7).** Make the edits under Docs, then run the `git grep` check there.
    *   **Tier: basic.** Prose.

The demo window and the teardown are runbook sections of this document, not plan steps.

### Target Files to Create/Modify

| File | Change | Why |
|---|---|---|
| `src/ResourceBooking/Endpoints/HealthEndpoints.cs` | Modify | Add `build` from `BUILD_SHA`, so the deploy can tell which commit is answering |
| `tests/ResourceBooking.Tests/Api/StartupTests.cs` | Modify | Cases for `build` when set, empty and unset, and for access without sign-in |
| `Dockerfile` | Modify | Build the commit hash into the image |
| `.github/workflows/ci.yml` | Modify | Default permissions and the `deploy` job |
| `README.md` | Modify (PR 2) | The Azure demo link, and a stack line that names no host |
| `docs/designs/resource-booking.md` | Modify (PR 2) | A dated note, and the "Hosting" and "Secrets" bullets |
| `docs/designs/concepts_brief.md` | Modify (PR 2) | A dated note |
| `docs/designs/ci-azure-deploy.md` | Modify | This design: its status, then (PR 2) the S5 results, the answered Open Question and the corrected credential subject |

### Verification Plan

*   **Build:** `dotnet build -c Release`, with 0 warnings, because warnings are errors here.
*   **All tests except the evals:** `dotnet test -c Release --filter-not-trait "Category=Eval"`. The eval tests call the real OpenAI model and run only on demand. CI's tool restore and Playwright install must have run once on the machine.
*   **Formatting:** `dotnet format --verify-no-changes`.
*   **Image:** the two checks in plan step 2.
*   **Workflow:**
    *   CUJ 3 on the merge's run (step 6).
    *   CUJ 1 on the first deploy (step 7).
    *   The failure steps by reading them.
    *   The E2E suite is not run against the deployed site, because it reseeds the data.
