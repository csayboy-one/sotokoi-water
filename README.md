# Sotokoi Water Collection App

## START HERE (Windows, easiest way)

1. Install PostgreSQL, .NET 10 SDK and Node.js (already done on your computer).
2. Unzip this package into `C:\sotokoi-water` so that `SETUP.ps1` sits directly inside it.
3. Open PowerShell in that folder and run, one line at a time:
   ```powershell
   Set-ExecutionPolicy -Scope CurrentUser -ExecutionPolicy RemoteSigned
   .\SETUP.ps1
   .\START.ps1
   ```
   `SETUP.ps1` asks for your PostgreSQL password once, creates the database, applies every
   update and saves the API settings. `START.ps1` opens the API and the website.
4. In the browser (http://localhost:5173) the first time choose **First-time setup** to make
   the administrator.
5. Before real use run `.\RESET-FOR-GO-LIVE.ps1` once to remove all test records.

The sections below explain each tier in more detail.

Monthly water collection and tap management for the **Water Resources and Environment
Committee, Sotokoi Village** (Kombo East, West Coast Region, The Gambia). It replaces the
paper receipt book: members read meters on their phones, bills are calculated
automatically, payments clear the oldest debt first, and households that miss three
months in a row appear on a disconnection list.

## Three tiers

| Folder | Tier | Technology | Hosted on |
|---|---|---|---|
| `database/` | Data | PostgreSQL 16 (tables, rules, views) | Neon (Frankfurt) |
| `api/` | Logic | ASP.NET Core (.NET 10), Dapper, JWT, QuestPDF | Google Cloud Run (Frankfurt) |
| `web/` | Presentation | React + TypeScript (Vite), installable PWA | Firebase Hosting |

## Run it on your computer

1. **Database**: create a database and run `database/001_schema.sql`
   (`psql -d sotokoi -f database/001_schema.sql`).
2. **API**:
   ```bash
   cd api
   dotnet user-secrets set "ConnectionStrings:Sotokoi" "Host=localhost;Database=sotokoi;Username=postgres;Password=..."
   dotnet user-secrets set "Jwt:Key" "$(openssl rand -base64 48)"
   dotnet run
   ```
3. **Web**: `cd web && npm install && npm run dev`, then open http://localhost:5173,
   choose **First-time setup** and create the first administrator.

Step-by-step guides for each tier and for deployment are in `docs/`.

## Main rules (all enforced in code and in the database)

- IDs are made automatically and never change: compound `BD-014`, household `BD-014-02`,
  tap `BD-014-02-T1`. Kabilos: Baduma (BD), Central (CT), Forest (FR).
- Bill = (current reading − previous reading) × price per unit (D10, a setting).
- A reading lower than the previous one is refused.
- Payments clear any paper-book balance first, then bills oldest first.
- Three consecutive overdue months → *Due for disconnection*. Disconnection is
  recorded by a person, never automatic. D200 reconnection fee before reconnecting;
  old debt stays owed; the unpaid-month count restarts after reconnection.
- Nothing is deleted: mistakes are reversed with opposite entries; every change is
  in `audit_log`.

## Forgotten administrator password

- **With email set up** (`.\SETUP-EMAIL.ps1`): on the login page choose *Forgot password?*; the link arrives by email.
- **Emergency (no email needed):** on the computer that holds the database run `.\RESET-ADMIN-PASSWORD.ps1`.
  It asks for the PostgreSQL password, so only the person looking after that computer can use it.
