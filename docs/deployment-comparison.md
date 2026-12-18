# Deployment Comparison (PayLink)

**Pricing snapshot: 18 December 2026.** Prices are public list prices in USD, before taxes, overages, backups or optional add-ons. These are sizing estimates, not quotes. The 100 payments/sec target must be load-tested on the chosen plan; plan capacity is not inferred from price or CPU/RAM alone.

PayLink stack: API + notifications worker + reconciliation worker, PostgreSQL 16, Redis-compatible Valkey/Redis Streams, and three mock billers. The course deployment is the Docker Compose stack in this repository.

## Option Comparison

| Dimension | **Local** (Docker Compose on laptop / self-hosted runner) | **Cloud Option 1: Single Linux VM** (DigitalOcean Droplet + Docker Compose) | **Cloud Option 2: Managed Containers + Managed Data** (DigitalOcean App Platform + Managed PostgreSQL + Managed Valkey) |
|---|---|---|---|
| **How it is deployed** | `scripts/deploy.sh` on the self-hosted runner; images and state stay on the team machine | Same Compose file on a Linux Droplet; deployment through a protected runner/SSH | API and workers are separate App Platform components from the container registry; DB and broker are managed services |
| **Estimated monthly cost (USD)** | **$0 incremental** (existing team hardware/electricity excluded) | **$24/mo** for a Basic Droplet with 2 vCPU, 4 GiB RAM, 80 GiB SSD and 4,000 GiB transfer | **$92/mo baseline:** API 2 shared vCPU/4 GiB $50 + worker 1 shared vCPU/1 GiB $12 + Managed PostgreSQL 1 GiB single node $15 + Managed Valkey 1 GiB single node $15. Reconciliation can run as an additional worker component; this baseline does not allocate its own separately sized component. |
| **Scaling** | Vertical only; one machine | Vertical resize; horizontal app replicas require a load balancer and externalized data services | Components can be scaled independently; listed shared App Platform sizes support manual scaling, not CPU autoscaling |
| **Availability** | Stops when laptop sleeps; machine and local disk are single points of failure | One VM is a single point of failure; DB/broker are also local in Compose | Managed single-node DB plans are not HA. A minimum HA PostgreSQL plan is $30/mo primary + $30/mo standby, and Valkey similarly starts at $30/mo primary + $30/mo standby; with the same $62 app components, this raises the indicative baseline to **$182/mo** |
| **Rollback** | `scripts/rollback.sh` restores the previous local image tag | Same script on the VM, with image tags retained | App Platform revision rollback or redeploy the previous immutable image tag; database migrations still need backward-compatible rollout planning |
| **Operations effort** | Low setup effort; team owns machine, backup and recovery | Medium: OS patching, firewall, TLS, backups and monitoring are team responsibilities | Less infrastructure maintenance; team still owns secrets, IAM, network configuration, DB schema and application-level recovery |
| **Main risks** | Local disk loss, laptop downtime, demo identity headers | VM failure, manual backup/security burden, limited redundancy | Higher fixed cost, vendor lock-in, shared CPU contention, managed-service plan limits and configuration mistakes |
| **Fit for PayLink** | **Best for course/demo:** lowest incremental cost and matches the brief | **Best for a small pilot:** simple Compose deployment with more predictable uptime than a laptop | **Best path toward production:** independent app scaling and managed data services; choose HA PostgreSQL plans before handling real ledger funds |

## Cost Breakdown

| Component | VM option | Managed option |
|---|---:|---:|
| Compute | Basic Droplet (2 vCPU / 4 GiB): **$24/mo** | API (2 shared vCPU / 4 GiB): **$50/mo** |
| Worker compute | Included on the VM (shares the 4 GiB) | Notifications worker (1 shared vCPU / 1 GiB): **$12/mo** |
| PostgreSQL | Included on the VM (disk/backup responsibility is yours) | Single-node 1 GiB: **$15/mo**; HA starts at $30/mo primary + $30/mo standby |
| Redis-compatible broker | Included on the VM | Single-node Valkey 1 GiB: **$15/mo**; HA starts at $30/mo primary + $30/mo standby |
| **Indicative subtotal** | **$24/mo** | **$92/mo single-node data tier** or **$182/mo with minimum HA data tier** |

**Sizing caveats:** The VM option co-locates API, workers, PostgreSQL and Redis on one 4 GiB host; it is suitable for a course demonstration or constrained pilot, not a claim that it sustains 100 payments/sec. The managed baseline uses shared CPU and single-node data plans; the HA subtotal substitutes HA database plans. It does not include a dedicated reconciliation-worker component, reserved capacity, taxes, backup/storage extras, transfer overages or a production-grade observability stack. Obtain a region-specific quote before deployment.

## Sources (official pricing pages; checked 18 December 2026)

- [DigitalOcean Droplet pricing](https://www.digitalocean.com/pricing/droplets): Basic 2 vCPU / 4 GiB / 80 GiB plan listed at $24/month.
- [DigitalOcean App Platform pricing](https://docs.digitalocean.com/products/app-platform/details/pricing/): shared 2 vCPU / 4 GiB component at $50/month and shared 1 vCPU / 1 GiB component at $12/month; shared components have manual rather than CPU autoscaling.
- [DigitalOcean Managed PostgreSQL pricing](https://docs.digitalocean.com/products/databases/postgresql/details/pricing/): single-node 1 GiB starts at $15/month; HA starts with a $30/month primary and a matching $30/month standby.
- [DigitalOcean Managed Valkey pricing](https://docs.digitalocean.com/products/databases/valkey/details/pricing/): single-node 1 GiB starts at $15/month; HA starts with a $30/month primary and a matching $30/month standby.

## Recommendation

Keep **Local Docker Compose** (`scripts/deploy.sh`) for the course demo and CI verification. For a pilot that must stay simple, start with one VM and add monitored off-host backups. Before holding real customer funds, move PostgreSQL and the broker to appropriately sized managed services, choose HA data plans, configure authenticated identity and secrets, and repeat the required 100 payments/sec load test in the target region. The figures above compare infrastructure choices; they are not a performance certification.
