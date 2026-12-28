# Rezerv Checkout (2C2P Payment Integration)

Checkout app for Singapore (SGD) built with .NET 8 Web API, EF Core + MySQL 8, Redis, and Next.js + Tailwind.

- New payment methods use 2C2P's Redirect (hosted payment page) API v4.3.
- Saved cards use 2C2P's Direct API (`Do Payment` + `Payment Inquiry`).

## Prerequisites

- Docker Desktop (for `docker compose up`)
- A public tunnel (`cloudflared` or `ngrok`) so 2C2P can reach `backendReturnUrl`
- .NET 8 SDK (optional, to run `dotnet test` locally)

## How to Run (Step by Step)

1. **Create `.env` from the example file:**
   ```bash
   cp .env.example .env
   ```

2. **Add your 2C2P Singapore sandbox credentials** (from https://developer.2c2p.com/docs/sandbox) into `.env`:
   ```env
   TWOC2P_MERCHANT_ID=<your_merchant_id>
   TWOC2P_SECRET_KEY=<your_secret_key>
   ```
   Never commit `.env` or `appsettings.Development.json` (both are in `.gitignore`).

3. **Expose port `8080` with a tunnel** so 2C2P can send backend notifications:
   ```bash
   cloudflared tunnel --url http://localhost:8080
   # or: ngrok http 8080
   ```
   Copy the HTTPS tunnel URL into `.env`:
   ```env
   BACKEND_BASE_URL=https://<your-tunnel-url>
   ```

4. **Start all services (MySQL, Redis, API, Frontend):**
   ```bash
   docker compose up --build
   ```
   On startup, the API runs EF Core Migrations automatically and seeds 3 customers and 4 products (2 OneTime, 2 Recurring).

   - Checkout UI: http://localhost:3000
   - Swagger UI: http://localhost:8080/swagger
   - Health check: http://localhost:8080/health

## Testing All 4 Scenarios

Use the Singapore test cards from the 2C2P docs:

1. **OneTime (new method):** Select a customer + a `OneTime` product + *Pay with a new payment method* -> `Checkout`. No `paymentChannel` restriction is sent, so all enabled methods show on 2C2P's hosted page. Complete payment -> webhook updates status to `Succeeded`.
2. **Recurring (save card):** Select a `Recurring` product + *Pay with a new payment method* -> `Checkout`. Sends `paymentChannel: ["CC"]` and `tokenize: true`. Tick **Save card** on 2C2P's page and pay -> webhook saves `customerToken` and masked card to `customer_card`.
3. **Saved card (Direct API):** Select the same customer -> pick the saved masked card -> `Checkout`. Skips the hosted page, calls `POST /paymentToken` (`customerTokenOnly: true`, `request3DS: "N"`), `POST /payment` (plain JSON), and `POST /paymentInquiry` (or redirects to 3DS if Do Payment returns `respCode 1001`).
4. **Declined + retry:** Pay with a declined Singapore test card -> `/result` shows `Payment failed`, `respDesc`, and a **Go back and try again** button with the same customer and product preselected -> retry with a valid card -> `Succeeded`.

## Running Tests

```bash
# Unit tests (in-memory SQLite + in-memory lock)
cd backend && dotnet test

# Integration tests against real MySQL + Redis (10 parallel checkouts + Redis lock)
docker compose up -d mysql redis
cd backend && RUN_INTEGRATION_TESTS=true dotnet test
```

## Idempotency, Locking, and Caching

- **Idempotency key:** The frontend generates a UUID (`Idempotency-Key` header) per checkout attempt, reuses it on retry of the same attempt, and resets it when the customer, product, or card changes.
- **Distributed lock (Redis):** `SET lock:checkout:{key} <token> NX PX 30000` ensures only one request creates the transaction and calls 2C2P across multiple API instances. Release uses a Lua compare-and-delete script so only the lock owner can delete it. Concurrent duplicates wait and replay the winner's result (or receive `409 Conflict` if still in progress).
- **Database guard (MySQL):** `UNIQUE (idempotency_key)` protects against duplicates if a lock ever expires. `request_hash` (SHA-256 of `{customerId, productId, customerCardId}`) returns `409 Conflict` if the same key is reused with a different body.
- **Webhook & inquiry safety:** Backend notifications verify the HS256 JWT signature (constant-time compare), check `amount` and `currency` against MySQL, ignore non-final pending codes (`0001`, `1001`, `2001`), and update using a conditional `WHERE status = 'Pending'`. Saved cards are deduplicated with `UNIQUE (customer_id, customer_token)`.
- **Caching (Redis):** Customer and product lists use cache-aside with a 5-minute TTL. Checkout always re-reads the product price directly from MySQL. Saved cards and transaction status are never cached.

## Project Structure

```
backend/
  src/Rezerv.Domain/          Entities and enums (no external dependencies)
  src/Rezerv.Application/     CheckoutService, CatalogService, interfaces, DTOs
  src/Rezerv.Infrastructure/  EF Core AppDbContext + Migrations, Redis lock/cache,
                              TwoC2PProvider (typed HttpClient), JwtHs256
  src/Rezerv.Api/             Controllers, Swagger, RFC 7807 error middleware
  tests/Rezerv.Tests/         Concurrency, idempotency, 409, webhook, JWT tests
frontend/                     Next.js + React + Tailwind checkout & result pages
db/schema.sql                 MySQL 8 schema reference
docker-compose.yml            MySQL 8, Redis 7, API, Frontend
```

## API Endpoints

| Method | Path | Description |
|---|---|---|
| `GET` | `/api/customers` | List seeded customers (cached 5m) |
| `GET` | `/api/products` | List seeded products (cached 5m) |
| `GET` | `/api/customers/{id}/cards` | List customer's saved masked cards |
| `POST` | `/api/checkout` | Start checkout (`Idempotency-Key` header required) |
| `POST` | `/api/payments/2c2p/notification` | 2C2P `backendReturnUrl` webhook |
| `GET/POST` | `/api/payments/return` | `frontendReturnUrl` handler (ignores params, 302s to `/result`) |
| `GET` | `/api/transactions/{invoiceNo}` | Fresh transaction status for `/result` |
| `POST` | `/api/transactions/{invoiceNo}/refresh-inquiry` | Payment Inquiry fallback for `Pending` transactions |

## Data Model

Four tables as specified (`customer`, `product`, `transaction`, `customer_card`), with money stored as `DECIMAL(12,2)` and no full card numbers or CVV ever stored. Extra columns added on `transaction`:

- `request_hash` (`CHAR(64)`) — detects same `Idempotency-Key` reused with a different request body (`409`).
- `payment_token` and `redirect_url` — lets idempotent replays return the exact original response across restarts.

## Assumptions and Trade-offs

- No login/authentication (out of scope); any customer can be selected from the dropdown.
- `Recurring` only tokenizes and saves the card; scheduled billing is out of scope.
- `frontendReturnUrl` routes through `/api/payments/return` because 2C2P returns via browser POST, which the API converts into a clean 302 GET to `/result?invoiceNo=...` while ignoring all return parameters.
- `TwoC2PProvider` reads `accountNo`/`cardNo`/`pan` and `customerToken`/`cardToken` defensively to handle minor naming differences across 2C2P docs.

## With More Time

- Run Testcontainers for MySQL + Redis in CI so integration tests need no manual setup.
- Map provider response codes (`0000`, `1001`, `2000`) to a provider-agnostic domain status enum inside `TwoC2PProvider` to make adding a second provider even cleaner.
- Add structured logging with `invoiceNo` correlation (redacting tokens/secrets), a background job to reconcile stale `Pending` transactions, and checkout rate limiting.
