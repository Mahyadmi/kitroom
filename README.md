# Kitroom

An IT asset and onboarding portal. Staff ask for equipment or access, their manager approves it, and IT hands it over and tracks it until it comes back.

**[Try the live demo](https://kitroom-50n3.onrender.com)** as IT, a manager or a member of staff. It sleeps when nobody is using it, so it can take a minute to open.

![IT overview](docs/overview.png)

## What it does

- **Requests:** staff to manager to IT, with messages and a full history on each one
- **Asset register:** search, loans with due dates, repairs, warranties, CSV import and export
- **Labels:** printable labels with Code 39 barcodes that ordinary scanners read
- **Starters and leavers:** checklists that assign kit, remove access and close the account
- **Reports:** cost by team, age of kit and how long requests take
- **Activity log:** who did what, and when

## Built with

ASP.NET Core (.NET 10), PostgreSQL, Npgsql with hand-written SQL, and plain JavaScript modules. There is no front-end build step.

## Run it

You need Docker. This starts the app with sample data at http://localhost:8080:

```
docker compose up --build
```

Without Docker, install the .NET 10 SDK and PostgreSQL, then:

```
cd src/Kitroom
DEMO=true DATABASE_URL=postgres://user:password@localhost/kitroom PORT=8080 dotnet run
```

| Setting | Purpose |
| --- | --- |
| `DATABASE_URL` | PostgreSQL address, `postgres://` or `Host=...` style |
| `DEMO` | `true` loads sample data and one-click sign-in. The data resets on each start and every six hours |
| `ADMIN_EMAIL`, `ADMIN_PASSWORD` | First IT account, needed once when `DEMO` is off |
| `HELPDESK_URL` | Optional link for "Report a problem" |

## Decisions worth knowing

- **The database protects the rules.** Check constraints mean an asset has an owner exactly when it is assigned. Handing one over is a single conditional `UPDATE`, so two people cannot give out the same laptop.
- **Permissions live in the queries.** Someone who opens another person's asset gets "not found", so the reply does not reveal that it exists.
- **Only your manager can approve your request.** IT cannot approve on their behalf.
- **Accounts are checked on every request.** Closing a leaver's account signs them out at once.
- **Sign-in:** hashed passwords, lockout after five wrong tries, rate limits, HttpOnly cookies, a strict content security policy and a required header on every change.
- **SQL instead of an ORM.** The queries are the interesting part, so they are kept in plain sight. Every value is a parameter.

## Tests

End-to-end tests in `tests/Kitroom.Tests` run against a live copy and a real database. They cover permissions, the request workflow, races, imports and sign-in. GitHub Actions runs them on every push.

## Not built yet

Email notifications, single sign-on with Microsoft Entra ID and photo attachments.

## Put the demo online

In [Render](https://render.com), choose New, then Blueprint, and pick this repository. The blueprint creates the app and a free PostgreSQL database, and connects them.

Render's free databases stop after 30 days. For a longer life, use any other PostgreSQL host and set `DATABASE_URL` to its address.
