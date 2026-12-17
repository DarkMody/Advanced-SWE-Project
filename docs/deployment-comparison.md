# Deployment Comparison (PayLink)

PayLink stack: API + notifications worker (one image, two roles), PostgreSQL 16, Redis 7 Streams, and three mock billers. Target load: **100 payments/sec**.

## Option Comparison

| Dimension | **Local** (Docker Compose on laptop / self-hosted runner) | **Cloud Option 1: Single Linux VM** (Docker Compose on one VM) | **Cloud Option 2: Managed Containers + Managed Data** (Container service + Managed PostgreSQL + Managed Redis) |
|---|---|---|---|
| **How it is deployed** | `scripts/deploy.sh` triggered by `deploy-main` on `main` | Same `scripts/deploy.sh` over SSH or a self-hosted runner on the VM | Pipeline pushes tagged images to a container registry and updates the service; SQL migrations run at startup |
| **Estimated Monthly Cost (USD)** | **\$0 / month** (existing team hardware + electricity) | **DigitalOcean:** ~\$24/mo (`s-2vcpu-4gb` Droplet, 2 vCPU / 4 GB RAM, 80 GB SSD)<br>**AWS:** ~\$30.37/mo (`t3.medium` EC2, 2 vCPU / 4 GB RAM, ~\$30.37/mo on-demand `us-east-1` + ~\$2–4 EBS) | **DigitalOcean:** ~\$81/mo (App Platform/Containers: 2 vCPU/4 GB API ~\$24 + 1 vCPU/1 GB Worker ~\$12 + Managed Postgres 1 GB ~\$15 + Managed Valkey/Redis 1 GB ~\$15 + bandwidth/backups ~\$15)<br>**AWS:** ~\$128–150/mo (ECS Fargate: API 2 vCPU/4 GB ~\$69 + Worker 1 vCPU/2 GB ~\$35 + RDS `db.t4g.micro` ~\$13 + ElastiCache `cache.t4g.micro` ~\$12) |
| **Scaling** | Vertical only (single machine) | Vertical (resize VM); horizontal requires load balancer + externalized DB/Redis | Horizontal: scale API and worker replicas independently; Redis consumer group `notifications` supports multiple workers |
| **Availability** | Stops when laptop sleeps; single point of failure | Always on, but single VM = single point of failure | Multi-AZ / managed failover for PostgreSQL and Redis; rolling zero-downtime container replacement |
| **Rollback** | `scripts/rollback.sh` (restarts previous local image tag) | Same `scripts/rollback.sh` on the VM | Platform revision rollback / redeploy previous immutable image tag from registry |
| **Operations Effort** | Low to start; manual OS/backups | Medium: OS patching, TLS, firewall, and DB backups are manual | Lowest day-to-day maintenance; higher initial IaC/networking/IAM setup |
| **Main Risks** | Data on single local disk; demo-only | Single VM failure; manual security & backup discipline | Higher fixed monthly spend, vendor lock-in, VPC/secrets misconfiguration |
| **Fit for PayLink** | **Best for course & demo:** \$0 cost, fast feedback, matches brief | **Best for pilot / MVP:** lowest cloud bill (~$24–34/mo) with the same Compose setup | **Best for production:** handles peak "busiest day of the month" load with managed backups & failover |

## Cost Breakdown (Same Sizing Across Providers)

Sizing baseline: **API (2 vCPU / 4 GB RAM)**, **Notifications Worker (1 vCPU / 1–2 GB RAM)**, **PostgreSQL (small managed / 1–2 GB RAM)**, **Redis (small managed / 1 GB RAM)**.

| Component | DigitalOcean (Monthly) | AWS `us-east-1` On-Demand (Monthly) |
|---|---|---|
| **VM Option (all-in-one)** | `s-2vcpu-4gb` Droplet: **\$24.00** (or `s-4vcpu-8gb` at **\$48.00** for extra headroom) | `t3.medium` (2 vCPU / 4 GB): **\$30.37** + 30 GB gp3 EBS **\$2.40** = **\$32.77** |
| **Managed API Container** | App Platform / Droplet 2 vCPU / 4 GB: **\$24.00** | ECS Fargate (2 vCPU, 4 GB, 730h): **\$69.20** |
| **Managed Worker Container** | App Platform / Droplet 1 vCPU / 1 GB: **\$12.00** | ECS Fargate (1 vCPU, 2 GB, 730h): **\$35.06** |
| **Managed PostgreSQL** | Managed PostgreSQL Basic (1 vCPU / 1 GB): **\$15.00** | RDS PostgreSQL `db.t4g.micro` (2 vCPU / 1 GB, Single-AZ): **\$12.41** + 20 GB gp3 **\$2.30** = **\$14.71** |
| **Managed Redis** | Managed Caching / Valkey (1 vCPU / 1 GB): **\$15.00** | ElastiCache `cache.t4g.micro` (2 vCPU / 0.5 GB): **\$11.68** |
| **Total (Managed Stack)** | **\$66.00 – \$81.00 / mo** | **~\$130.65 / mo** |

> *Note: Pricing above reflects standard public list rates (`us-east-1` / DigitalOcean USD); reserved/savings plans reduce AWS compute by ~30–40%, and Multi-AZ RDS/ElastiCache roughly doubles the data-tier cost.*

## Recommendation

Keep **Local Docker Compose** (`scripts/deploy.sh`) for the course demo and CI/CD verification (\$0/mo). For a real pilot, start on a **single Linux VM (~\$24–33/mo)** using the exact same `docker-compose.yml`, then migrate to **Managed Containers + Managed PostgreSQL/Redis (~\$66–131/mo)** before production peak traffic so financial ledger data has automated backups and failover.
