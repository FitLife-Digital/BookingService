# BookingService

Booking-konteksten i FitLife Digital (kernedomæne): medlemmers reservationer på hold og antallet af optagne pladser. Kontrakt: `fitlife-docs/contracts/openapi/booking-service.yaml`. Designbeslutninger: `fitlife-docs/docs/adr/`.

## Konfiguration

| Nøgle | Hvor | Bemærkning |
|---|---|---|
| `VAULT_ADDR`, `VAULT_TOKEN` | Miljøvariabel | Adgang til Vault (fx `https://localhost:8200`) |
| `secret/jwt` → `Issuer`, `Secret` | Vault | JWT-validering |
| `secret/mongodb` → `ConnectionString` | Vault | MongoDB-adgang. Fx `mongodb://admin:<MONGO_PASSWORD>@mongodb:27017/?authSource=admin` (i Docker-netværket) eller `...@localhost:27017/...` (lokalt) |
| `MONGODB_CONNECTION_STRING` | Miljøvariabel | Reserve, hvis `secret/mongodb` ikke findes i Vault (lokal udvikling) |
| `MONGODB_DATABASE` | Miljøvariabel | Valgfri, standard er `BookingDb` |
| `RabbitMQ__ConnectionString` | Miljøvariabel | Fx `amqp://guest:guest@rabbitmq:5672`. Samme navn som i MemberService. Mangler den, starter MemberDeleted-lytteren ikke |
| `RabbitMQ:Exchange`, `RoutingKey`, `Queue` | appsettings.json | `fitlife.members` / `member.deleted` / `booking.member-deleted` |
| `ClassService__BaseUrl` | Miljøvariabel / appsettings.json | Standard `http://classservice:8080/` (compose). `http://localhost:5062/` i Development |
| `MemberService__BaseUrl` | Miljøvariabel / appsettings.json | Standard `http://memberservice:8080/` (compose). `http://localhost:5298/` i Development |

## Kald til ClassService og MemberService

Før en booking oprettes, spørger BookingService de andre services (ingen delt database):

| Kald | Bruges til | 404 betyder |
|---|---|---|
| `GET api/classes/{id}` (ClassService) | BR03, BR04, BR07: holdet findes, kapacitet, starttid | `CLASS_NOT_FOUND` |
| `GET api/members/{id}/membership` (MemberService) | BR02: aktivt medlemskab | `MEMBERSHIP_INACTIVE` |

- Brugerens JWT sendes videre i kaldene (`BearerTokenHandler`). MemberService lader kun et medlem se sit eget medlemskab
- Andre fejl fra de to services (fx 500) giver en fejl i BookingService
- Mangler en BaseUrl, stopper servicen ved opstart med en tydelig fejl

## MemberDeleted (BR11)

BookingService lytter på `MemberDeleted` fra MemberService via sin egen holdbare kø `booking.member-deleted` og annullerer medlemmets fremtidige bookinger (ADR 003).

- Gyldig besked: behandles og fjernes fra køen (ack)
- Ugyldig besked (forkert format, ukendt version, ugyldigt id): afvises og fjernes, så den ikke blokerer køen
- Midlertidig fejl (fx database nede): lægges tilbage i køen og prøves igen efter 5 sekunder
- MemberService sender med `mandatory: true`. Køen skal derfor findes, før der slettes medlemmer. Den oprettes, første gang BookingService starter

### Læg MongoDB-hemmeligheden i Vault

1. Åbn Vault UI på https://localhost:8200, og log ind med `VAULT_TOKEN`
2. **Secrets Engines → secret/ → Create secret**
3. Path: `mongodb`, key: `ConnectionString`, value: connection string fra tabellen ovenfor
4. **Save**

## Test

```bash
dotnet test
```

- **Unit tests** (`Domain/`, `Application/`, `Controllers/`, `Messaging/`, `Infrastructure/`) bruger Moq eller en falsk HTTP-handler og kræver intet andet
- **Integrationstests** (`Integration/`) starter en rigtig MongoDB med Testcontainers og kræver, at Docker Desktop kører. Kør kun unit tests med `dotnet test --filter "TestCategory!=Integration"`
