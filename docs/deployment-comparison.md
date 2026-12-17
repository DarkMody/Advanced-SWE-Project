# Deployment comparison (one page)

PayLink stack: API + notifications worker (one image, two roles), PostgreSQL, Redis, three mock billers. Target: 100 payments/s.

| | **Local** (compose on a team laptop, self-hosted runner) | **Cloud option 1: virtual machine** (e.g. one Linux VM running the same compose file) | **Cloud option 2: managed containers** (e.g. a container service + managed PostgreSQL + managed Redis) |
|---|---|---|---|
| **How it is deployed** | `scripts/deploy.sh` from the pipeline on `main` | Same script over SSH, or the runner installed on the VM | Pipeline pushes images to a registry and updates the service; migrations run at app start |
| **Cost** | Free (own hardware, electricity) | Lowest cloud cost: one small/medium VM billed per hour, plus disk | Highest: per-container CPU/RAM plus a managed database and managed Redis, each billed separately |
| **Scaling** | Only vertical (the laptop); more load = more CPU on the same machine | Vertical (bigger VM); horizontal needs a load balancer and manual work | Horizontal: add API replicas and workers by a setting; the worker group `notifications` already supports several consumers |
| **Availability** | Off when the laptop sleeps; single point of failure | Single VM = single point of failure, but always on | Multiple replicas and managed failover for database and Redis |
| **Rollback** | `scripts/rollback.sh` (previous image tag kept locally) | Same script | Redeploy previous image tag; the platform keeps revisions |
| **Operations effort** | Low to start, manual patching and backups | Medium: patching, backups, firewall are ours | Lowest day-to-day; more setup and platform concepts to learn |
| **Main risks** | Data on one disk; no real security isolation; demo-only | Manual security and backups; one machine | Cost growth, vendor lock-in, misconfigured network or secrets |
| **Fit for this project** | Best for the course: free, fast feedback, matches the brief | Good next step for a pilot | Best for production at the "busiest day of the month" scale |

**Recommendation.** Keep local deployment for the project and demo. For a real launch, start with a VM for the pilot, and move to managed containers with managed PostgreSQL and Redis before the peak load, because money data needs managed backups and failover.

> Cost cells are relative (free / lowest / highest) on purpose. Before submitting, get real monthly figures for two named providers from their price calculators for the same sizing (for example 2 vCPU / 4 GB for the API, 1 vCPU for the worker, small PostgreSQL and Redis) and add them here.
