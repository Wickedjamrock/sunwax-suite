# Sunwax Suite

Modulare ERP-Plattform für Schweizer Unternehmen: Finanzen, Personal und weitere Betriebs-Apps,
Branche frei wählbar (KMU, Handwerk, Apotheke, regulierter öffentlicher Verkehr …).
Das Gesamtkonzept steht in [docs/konzept.md](docs/konzept.md).

## Aufbau

| Ordner | Inhalt |
|---|---|
| `src/Sunwax.SharedKernel` | Geld (`Money`, Rappenrundung, CH-Format), Fachfehler |
| `src/Sunwax.Sdk` | Vertrag für Module: `IModule`, Manifest, Event-Bus, Audit, DB-Sitzung |
| `src/Sunwax.Core` | Mandanten, Rechtsformen, Modul-Registry, Branchenprofile, Audit-Log (Hash-Kette), Outbox, Lizenzen, Migrationen |
| `src/Sunwax.Api` | ASP.NET-Core-Host, lädt Core und Module |
| `modules/*` | Fachmodule (Finanzen, Personal). Referenzieren nur das SDK, nie den Core |
| `profiles/*` | Branchenprofile (YAML), mit Vererbung |
| `tests/*` | Unit- und Integrationstests gegen echtes PostgreSQL |

## Lokal starten

Voraussetzungen: .NET 10 SDK, PostgreSQL 16+ (oder Docker).

```bash
# .env mit POSTGRES_ADMIN_PASSWORD und SUNWAX_DB_PASSWORD=sunwax anlegen
docker compose up -d db          # oder eigenes PostgreSQL, eingerichtet mit infra/postgres/init.sh
dotnet run --project src/Sunwax.Api   # Entwicklungsumgebung, Verbindung aus appsettings.Development.json
# OpenAPI: http://localhost:5000/openapi/v1.json
```

Komplett in Docker (wie On-Prem): `docker compose up --build`.

## Tests

```bash
dotnet test   # braucht PostgreSQL; Verbindung über SUNWAX_TEST_DB
```

Jede Testklasse legt eine eigene Datenbank an und löscht sie danach.

## Wichtige Regeln

- Mandantentrennung über PostgreSQL Row-Level-Security (`FORCE`), Mandant pro Transaktion via `app.tenant_id`. Die Anwendung startet nicht mit einem Superuser (der RLS umgehen würde).
- Audit-Log ist nur anfügbar (Trigger) und per Hash-Kette prüfbar: `GET /api/v1/core/audit/verify`.
- Events werden in derselben Transaktion in `core.outbox` geschrieben.
- Ein Modul greift nie auf Tabellen eines anderen Moduls zu (Architekturtest).
- Geld ist immer `decimal` / `numeric`, nie Fliesskomma.

## Übergangslösung

Bis zur Anmeldung (Login, 2FA) werden Mandant und Benutzer per Header `X-Tenant-Id` und `X-Actor` übergeben.
Das ist nur mit `Sunwax:AllowHeaderIdentity=true` in der Entwicklungsumgebung möglich; in jeder anderen
Umgebung verweigert die Anwendung den Start bzw. beantwortet API-Aufrufe mit 401.
