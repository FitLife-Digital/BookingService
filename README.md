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

### Læg MongoDB-hemmeligheden i Vault

1. Åbn Vault UI på https://localhost:8200, og log ind med `VAULT_TOKEN`
2. **Secrets Engines → secret/ → Create secret**
3. Path: `mongodb`, key: `ConnectionString`, value: connection string fra tabellen ovenfor
4. **Save**

## Test

```bash
dotnet test
```

- **Unit tests** (`Domain/`, `Application/`) bruger Moq og kræver intet andet
- **Integrationstests** (`Integration/`) starter en rigtig MongoDB med Testcontainers og kræver, at Docker Desktop kører. Kør kun unit tests med `dotnet test --filter "Category!=Integration"`
