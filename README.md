# BookingService

* **OpenAPI contract:** `fitlife-docs/contracts/openapi/booking-service.yaml`
* **Event contract:** `fitlife-docs/contracts/events/member-deleted.v1.schema.json`
* **Architecture decisions:** `fitlife-docs/docs/adr/` (see ADR 003 for `MemberDeleted` handling)


Core-domain microservice for FitLife Digital responsible for the **Booking** bounded context: creating and cancelling class bookings, tracking seat availability, preventing overbooking and duplicate active bookings, and reacting asynchronously to deleted members via RabbitMQ.

Built with **.NET 10**, **MongoDB**, **RabbitMQ**, **HashiCorp Vault**, **JWT Bearer auth**, and **NLog + Loki**.

## Responsibilities & Business Rules

* **BR01 (Authentication & Identity):** All `/api/bookings` endpoints require a valid JWT. Member-scoped operations always read `memberId` from the JWT `memberId` claim rather than the request body.
* **BR02 (Active Membership):** Calls `MemberService` (`GET api/members/{memberId}/membership`) before creating a booking; missing or inactive memberships are rejected with `403 MEMBERSHIP_INACTIVE`.
* **BR03 (Class Existence):** Calls `ClassService` (`GET api/classes/{classId}`); missing classes are rejected with `404 CLASS_NOT_FOUND`.
* **BR04 & BR10 (Capacity & Concurrency):** Reserves seats atomically in MongoDB (`classSeats` collection with `bookedCount < capacity` filter and `$inc`). `availableSpots` is clamped to `>= 0`.
* **BR05 (No Duplicate Active Bookings):** Checked prior to reservation and enforced at database level by a unique partial MongoDB index on `{ memberId, classId }` where `status == "Active"` (allowing re-booking after cancellation). If a concurrent insert hits the index, the reserved seat is compensated/released.
* **BR06 (Cancellation Window):** Enforced in the `Booking` domain entity — members and admins can only cancel before `ClassStart` (`ClassStart > now`).
* **BR07 (Booking Window):** Members cannot book a class that has already started (`ClassStart <= now`).
* **BR11 (Seat Release & Member Deletion):** Cancelling a booking releases its seat. On `MemberDeleted` events from RabbitMQ, `MemberDeletedHandler` idempotently cancels all **future** active bookings (`ClassStart > now`) with reason `MemberDeleted` and releases their seats, preserving past/started bookings as history.

## Architecture & Dependencies

### Synchronous Calls to Other Services

Before creating a booking, `BookingService` queries the owning services over HTTP (no shared database):

| Call | Purpose | On `404 Not Found` |
| :--- | :--- | :--- |
| `GET api/classes/{id}` (`ClassService`) | BR03, BR04, BR07: existence, capacity, start time | `CLASS_NOT_FOUND` |
| `GET api/members/{id}/membership` (`MemberService`) | BR02: active membership | `MEMBERSHIP_INACTIVE` |

* `BearerTokenHandler` forwards the caller's JWT because `MemberService` only allows a member to read their own membership.
* Non-`404` responses (e.g., `500`) throw and fail the booking request.
* Missing `ClassService:BaseUrl` or `MemberService:BaseUrl` fails fast at startup.


| Component | Details |
| :--- | :--- |
| **Runtime** | ASP.NET Core Web API (`net10.0`) |
| **Database** | MongoDB (database via `MONGODB_DATABASE`, default `BookingDb`; collections: `bookings`, `classSeats`) |
| **Sync HTTP Clients** | Typed `HttpClient`s to `ClassService` and `MemberService` with `BearerTokenHandler` forwarding the caller's `Authorization` header |
| **Async Messaging** | RabbitMQ consumer (`RabbitMQ.Client 7.3.0`) listening for `MemberDeleted` on exchange `fitlife.members` |
| **Secrets & Auth** | HashiCorp Vault KV v2 (`secret/jwt` for `Issuer`/`Secret`; optional `secret/mongodb` for `ConnectionString`), JWT Bearer (`fitlife-api` audience) |
| **Logging** | NLog to console, JSON file (`${basedir}/logs/BookingService-log.json`), and Loki (`http://loki:3100`, label `app=BookingService`) |
| **API Docs** | Built-in OpenAPI (`MapOpenApi()`), enabled in `Development` |

### Data Model & Concurrency Design

* `Booking` stores snapshots of `className` and `classStart` so `GET /api/bookings/me` and cancellation checks (BR06) work without calling `ClassService`.
* `MongoMappings` maps `Booking` in code without polluting the `Domain/` folder: camelCase fields, `Id` as `ObjectId` string, enums (`BookingStatus`, `CancellationReason`) as strings, and `DateTimeOffset` values as BSON UTC `DateTime`.
* `MongoIndexInitializer` (`IHostedService`) creates indexes at startup:
  * `ux_member_class_active`: unique partial index on `{ memberId: 1, classId: 1 }` (`status == "Active"`).
  * `{ memberId: 1, classStart: 1 }` and `{ classId: 1 }`.
* `TryReserveSeatAsync` uses `UpdateOneAsync` with `IsUpsert = true` and filter `{ _id == classId, bookedCount < capacity }`, retrying once on a duplicate-key race during the first booking on a class. `ReleaseSeatAsync` decrements only when `bookedCount > 0`.

## API Endpoints

All `/api/bookings` endpoints require a valid JWT bearer token (`[Authorize]` at controller level).

| Method | Route | Allowed Roles | Description | Responses |
| :--- | :--- | :--- | :--- | :--- |
| `POST` | `/api/bookings` | `Member` | Book a spot on a class (`memberId` from JWT claim) | `201`, `401`, `403`, `404`, `409` |
| `GET` | `/api/bookings/me` | `Member` | List the current member's bookings sorted by `classStart`. Optional `status` query (`Active`\|`Cancelled`; defaults to `Active`) | `200`, `401`, `403` |
| `GET` | `/api/bookings` | `Trainer`, `Admin` | Participant roster for a class sorted by `createdAt`. Required query `classId`; optional `status` | `200`, `400`, `401`, `403` |
| `GET` | `/api/bookings/{bookingId}` | Any authenticated | Get a single booking (owner, `Trainer`, or `Admin`) | `200`, `401`, `403`, `404` |
| `POST` | `/api/bookings/{bookingId}/cancel` | Any authenticated | Cancel a booking (owner or `Admin`) before class start | `200`, `401`, `403`, `404`, `409` |
| `GET` | `/api/bookings/classes/{classId}/availability` | Any authenticated | Get capacity, `bookedCount`, and `availableSpots` for a class | `200`, `401`, `404` |
| `GET` | `/health` | Anonymous | Health check (`{ "status": "Healthy" }`) | `200` |

### Request & Response Payloads

**Create Booking** (`POST /api/bookings`):
```json
{
  "classId": "6750c0f1a2b3c4d5e6f70833"
}
```

**Booking Response** (`BookingResponse`):
```json
{
  "id": "6750c0f1a2b3c4d5e6f70844",
  "memberId": "6750c0f1a2b3c4d5e6f70822",
  "classId": "6750c0f1a2b3c4d5e6f70833",
  "className": "Spinning",
  "classStart": "2026-12-20T16:00:00+00:00",
  "status": "Active",
  "cancellationReason": null,
  "createdAt": "2026-12-17T10:00:00+00:00",
  "cancelledAt": null
}
```

**Availability Response** (`AvailabilityResponse`):
```json
{
  "classId": "6750c0f1a2b3c4d5e6f70833",
  "capacity": 20,
  "bookedCount": 12,
  "availableSpots": 8
}
```

### Error Format & Codes

Business rule violations return `ProblemDetails` JSON with `type` (`https://fitlife.dk/errors/<kebab-case-code>`), Danish `title`/`detail`, HTTP `status`, and a machine-readable `code`:

| Code | HTTP Status | Reason |
| :--- | :--- | :--- |
| `MEMBER_ID_MISSING` | `403` | JWT is missing the `memberId` claim |
| `MEMBERSHIP_INACTIVE` | `403` | Member not found or membership is inactive (BR02) |
| `NOT_YOUR_BOOKING` | `403` | Caller is not allowed to view or cancel this booking |
| `CLASS_NOT_FOUND` | `404` | Class does not exist in `ClassService` (BR03) |
| `BOOKING_NOT_FOUND` | `404` | Booking ID not found (or invalid ObjectId format) |
| `CLASS_FULL` | `409` | Class capacity reached (BR04, BR10) |
| `ALREADY_BOOKED` | `409` | Member already has an active booking on the class (BR05) |
| `CLASS_STARTED` | `409` | Class has already started (BR06, BR07) |
| `ALREADY_CANCELLED` | `409` | Booking is already cancelled |

## Messaging (RabbitMQ)

`MemberDeletedConsumer` runs as a `BackgroundService` with manual acknowledgement (`autoAck: false`), `prefetchCount: 1`, and a 5-second connection retry loop at startup.

* **Exchange:** `fitlife.members` (`topic`, `durable`)
* **Routing key:** `member.deleted`
* **Queue:** `booking.member-deleted` (`durable`, non-exclusive, non-autoDelete)
* **Message validation (`MemberDeletedMessageProcessor`):** Case-insensitive JSON; requires `eventType == "MemberDeleted"`, `eventVersion` starting with `"1."`, non-null `data`, and `data.memberId` matching lowercase 24-hex ObjectId (`^[a-f0-9]{24}$`).
* **Handling outcomes:**
  * `Ack` — successfully processed (`BasicAck`).
  * `Reject` — invalid JSON or schema mismatch (`BasicNack` with `requeue: false`).
  * `Retry` — transient failure such as a database error (5-second delay, then `BasicNack` with `requeue: true`).

If `RabbitMQ:ConnectionString` is not configured, the consumer logs a warning and does not start, allowing the REST API to run without RabbitMQ.

## Configuration

| Environment Variable / Setting | Default | Required | Purpose |
| :--- | :--- | :--- | :--- |
| `VAULT_ADDR` | — | Yes | HashiCorp Vault address |
| `VAULT_TOKEN` | — | Yes | Vault token for reading `secret/jwt` (and `secret/mongodb`) |
| `MONGODB_CONNECTION_STRING` | — | Fallback | Used if Vault `secret/mongodb` (`ConnectionString`) returns `404` |
| `MONGODB_DATABASE` | `BookingDb` | No | MongoDB database name |
| `ClassService__BaseUrl` | `http://classservice:8080/` (`http://localhost:5062/` in `Development`) | Yes | Base URL for `ClassService` |
| `MemberService__BaseUrl` | `http://memberservice:8080/` (`http://localhost:5298/` in `Development`) | Yes | Base URL for `MemberService` |
| `RabbitMQ__ConnectionString` | `""` | Optional | AMQP URI (e.g., `amqp://guest:guest@rabbitmq:5672`) |
| `RabbitMQ__Exchange` | `fitlife.members` | No | Topic exchange name |
| `RabbitMQ__RoutingKey` | `member.deleted` | No | Binding routing key |
| `RabbitMQ__Queue` | `booking.member-deleted` | No | Durable consumer queue name |

## Local Development

**Prerequisites:** .NET 10 SDK, MongoDB, HashiCorp Vault (with `secret/jwt`), `ClassService`, `MemberService`, and optionally RabbitMQ.

```bash
# Restore and build
dotnet restore
dotnet build --no-restore

# Run unit tests only (no Docker required)
dotnet test --no-build --filter "TestCategory!=Integration"

# Run full test suite (requires Docker for Testcontainers)
dotnet test --no-build --verbosity normal

# Run locally (HTTP: http://localhost:5179, HTTPS: https://localhost:7099)
dotnet run --project src/BookingService
```

`src/BookingService/BookingService.http` contains ready-to-run requests for all endpoints.

### Docker

The `Dockerfile` uses a multi-stage `.NET 10` build and exposes port `8080`.

```bash
docker build -t booking-service .
docker run -p 5179:8080 \
  -e VAULT_ADDR="https://vault:8200" \
  -e VAULT_TOKEN="<token>" \
  -e MONGODB_CONNECTION_STRING="mongodb://mongodb:27017" \
  -e MONGODB_DATABASE="BookingDb" \
  -e ClassService__BaseUrl="http://classservice:8080/" \
  -e MemberService__BaseUrl="http://memberservice:8080/" \
  -e RabbitMQ__ConnectionString="amqp://guest:guest@rabbitmq:5672" \
  booking-service
```

When orchestrated via `FitlifeInfrastruktur`, the API is exposed through the Nginx gateway at `http://localhost:8080/api/bookings`.

## Tests

The test suite (`tests/BookingService.Tests`) uses **MSTest 4.5**, **Moq 4.20**, **coverlet.collector**, and **Testcontainers** (`MongoDb 4.17` / `RabbitMq 4.17`) with `[assembly: DoNotParallelize]`.

* **71 unit test methods (87 cases)** — runnable without Docker:
  * `BookingTests` (7 / 8), `BookingManagerTests` (21), `MemberDeletedHandlerTests` (3), `BookingsControllerTests` (18 / 28), `BearerTokenHandlerTests` (2), `ClassServiceClientTests` (4), `HttpClientDependencyInjectionTests` (2), `MemberServiceClientTests` (5), `MemberDeletedMessageProcessorTests` (9 / 14).
* **17 integration test methods/cases** (`[TestCategory("Integration")]`) — spin up real `mongo:8.0` and `rabbitmq:4-management` containers:
  * `MongoBookingRepositoryTests` (11): CRUD, filters, unique active booking index (BR05), atomic seat limits & 50-request concurrency (BR04/BR10), non-negative release (BR11).
  * `ConcurrentBookingTests` (3): 30 members competing for 10 seats, 5 simultaneous bookings by one member (compensation), cancel & rebook.
  * `MemberDeletedConsumerTests` (3): full RabbitMQ -> MongoDB cancellation flow, poison message rejection without blocking, and durable queue delivery across restart.

## CI/CD

GitHub Actions (`.github/workflows/ci.yml`) runs on pushes and pull requests to `develop` and `main`:

1. **`build-and-test`:** Installs .NET `10.0.x`, restores, builds, and runs `dotnet test --no-build --verbosity normal` (including Testcontainers integration tests on `ubuntu-latest`).
2. **`docker` (on `push` only):** Builds and pushes `ghcr.io/<repo-lowercase>:<branch-name>` to GitHub Container Registry.

## Project Structure

```text
BookingService/
├── .github/workflows/ci.yml
├── src/BookingService/
│   ├── Application/             # BookingManager, MemberDeletedHandler, Contracts
│   ├── Controllers/             # BookingsController
│   ├── Domain/                  # Booking, BookingStatus, CancellationReason, BookingRuleException
│   ├── Dtos/                    # CreateBookingRequest, BookingResponse, AvailabilityResponse
│   ├── Infrastructure/
│   │   ├── Http/                # BearerTokenHandler, ClassServiceClient, MemberServiceClient, DI
│   │   ├── Messaging/           # MemberDeletedConsumer, Event, Processor, RabbitMqSettings
│   │   ├── DependencyInjection.cs
│   │   ├── MongoBookingRepository.cs
│   │   └── MongoMappings.cs
│   ├── NLog.config
│   └── Program.cs
├── tests/BookingService.Tests/
│   ├── Application/
│   ├── Controllers/
│   ├── Domain/
│   ├── Infrastructure/
│   ├── Integration/
│   └── Messaging/
├── Dockerfile
└── BookingService.slnx
```

## Known Limitations / Notes

* **Vault TLS validation:** `Program.cs` unconditionally sets `ServerCertificateCustomValidationCallback = ... => true` for Vault's self-signed dev certificate. Replace with a trusted CA certificate in production.
* **No dead-letter queue (DLQ):** Poison messages on `booking.member-deleted` are rejected with `requeue: false` after logging a warning rather than routed to a dead-letter exchange.
* **Snapshot fields:** `className` and `classStart` are copied at booking time; subsequent renames or schedule updates in `ClassService` do not propagate to existing bookings.
* **No outbound `BookingService` events / class-deletion sync:** Seat counts and bookings are not automatically updated if a class is deleted or its capacity is reduced in `ClassService` (availability is clamped to `0`).
* **Concurrent cancellation race & insert exception compensation:** `CancelBookingAsync` uses `ReplaceOneAsync` without an `Active` status filter (two simultaneous cancels could both call `ReleaseSeatAsync`). In `CreateBookingAsync`, `ReleaseSeatAsync` runs when `TryInsertAsync` returns `false` (duplicate key), not if MongoDB throws a non-duplicate exception.
* **Unvalidated empty `classId` on create:** `POST /api/bookings` does not reject empty/whitespace `classId` with `400 Bad Request` before calling `ClassServiceClient`.
