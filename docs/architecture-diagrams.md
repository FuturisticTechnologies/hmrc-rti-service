# Deployment topology and sequence diagrams

Diagrams are Mermaid, so they render on GitHub. They show how the services are
wired at runtime and the order in which they talk. Every edge is labelled with
what it carries; every sequence step is numbered and names the service that
performs it.

Scope note: the payroll calculation engine lives in the Python payroll API
(`national-insurance`), which is not in this repository. Its internals are shown
only as far as its boundary with the .NET services is visible in this code.

## 1. Deployment topology

```mermaid
flowchart LR
    Client["Client / Angular frontend<br/>(port 4200)"]

    subgraph Platform["Platform (Azure Container Apps; local Docker)"]
        Payroll["Payroll API (Python)<br/>:8000<br/>calculation + ledger"]
        RTI["hmrc-rti-service (.NET 10)<br/>:8081"]
        Hub["integration-hub (.NET 10)<br/>:8082<br/>API + outbox dispatcher"]
        PG[("PostgreSQL 16<br/>one database, schemas:<br/>payroll / rti / integration<br/>RLS by app.tenant_id")]
    end

    HMRC["HMRC RTI API<br/>(test or live host)"]
    Vendor["Accounting / HRMS vendor<br/>(Xero, ledger, etc.)"]
    Secrets["Secret store<br/>(Configuration today, vault later)"]

    Client -->|"login credentials; returns HS256 JWT"| Payroll
    Client -->|"JWT + X-Tenant-ID + Idempotency-Key:<br/>FPS/EPS create, transmit, retry, read"| RTI
    Client -->|"JWT + Idempotency-Key:<br/>connections, events, replay"| Hub
    RTI -->|"GET /api/v1/pay-runs/{id}<br/>caller's bearer token; committed pay run"| Payroll
    Payroll -->|"POST /api/v1/integrations/events<br/>ledger.journal payload + dedupe key"| Hub
    Payroll -->|"SQL: pay runs, ledger (payroll schema)"| PG
    RTI -->|"SQL: submissions, audit events (rti schema)"| PG
    Hub -->|"SQL: connections, outbox events,<br/>append-only delivery_attempts (integration schema)"| PG
    RTI -->|"POST /oauth/token (client credentials);<br/>POST FPS/EPS JSON + Gov-* fraud headers + X-Correlation-Id"| HMRC
    Hub -->|"credential_reference lookup;<br/>secret resolved per tenant at delivery"| Secrets
    Hub -->|"HTTPS POST: Bearer secret, X-Payroll-Signature (HMAC),<br/>X-Payroll-Timestamp, Idempotency-Key, event payload"| Vendor
```

Notes:

- The shared HS256 token is issued once by the Payroll API; the .NET services
  only validate it (`PlatformAuth:SecretKey` equals `APP_SECRET_KEY`).
- The hub never calls the Payroll API. It receives events from it.
- The hub dispatcher is the only component that uses a superuser Postgres session
  (cross-tenant); everything else runs under the tenant's RLS session.

## 2. Sequence: running payroll for a period

```mermaid
sequenceDiagram
    autonumber
    actor Op as Payroll operator
    participant PAPI as Payroll API (Python)
    participant CALC as Calculation services (Payroll API)
    participant PG as PostgreSQL (payroll schema)
    participant HUB as integration-hub

    Op->>PAPI: 1. POST pay run for period (JWT, Idempotency-Key)
    PAPI->>PAPI: 2. Authorise payroll:run, resolve tenant (X-Tenant-ID / claim)
    PAPI->>CALC: 3. Calculate each employee line (gross, PAYE, employee NI, employer NI)
    CALC-->>PAPI: 4. Line results + CalculationVersion
    PAPI->>PG: 5. Persist pay run, lines and totals; commit
    PAPI->>HUB: 6. POST /api/v1/integrations/events (ledger.journal, dedupe key = pay run)
    HUB-->>PAPI: 7. 202 Accepted (event recorded, not delivered)
    PAPI-->>Op: 8. Committed pay run (does not wait on the vendor)
```

The calculation internals (steps 2 to 5) are owned by the Python repository; this
diagram shows them at service level only. RTI never recalculates: it reads the
committed figures at step 5 of the FPS sequence below.

## 3. Sequence: filing a Full Payment Submission with HMRC

```mermaid
sequenceDiagram
    autonumber
    actor Op as Operator / client
    participant RTI as hmrc-rti-service
    participant PAPI as Payroll API
    participant PG as PostgreSQL (rti schema)
    participant HMRC as HMRC RTI API

    Op->>RTI: 1. POST /api/v1/rti/fps (payRunId, PAYE ref, AO ref; rti:submit)
    RTI->>PAPI: 2. GET /api/v1/pay-runs/{id} with the caller's bearer token
    PAPI-->>RTI: 3. Committed pay run (totals, lines, CalculationVersion)
    RTI->>RTI: 4. Check tenant, refuse if an Accepted FPS exists, assess SMP, build envelope, hash payload
    RTI->>PG: 5. Insert submission + "created" event; Draft to Validated
    RTI-->>Op: 6. 200 submission (Status Validated)
    Op->>RTI: 7. POST /api/v1/rti/submissions/{id}/transmit
    RTI->>PG: 8. Validated to Queued to Transmitting; Attempts + 1 (max 5)
    RTI->>HMRC: 9. POST /oauth/token (client credentials; token cached until 1 min before expiry)
    HMRC-->>RTI: 10. access_token
    RTI->>HMRC: 11. POST /organisations/paye/rti/full-payment-submission (payload, Gov-* headers, X-Correlation-Id)
    HMRC-->>RTI: 12. Accepted (id) / 4xx business rejection / 5xx, 408, 429 transient
    RTI->>PG: 13. Transition to Accepted, Rejected (no auto retry) or Failed (backoff 1,2,4,8,16 min); append audit event
    RTI-->>Op: 14. Submission with final status
```

With no HMRC credentials configured, steps 9 to 12 are simulated and logged as such.
A live host is refused unless `Hmrc:AllowLiveSubmission` is true and the
environment is `Production`.
