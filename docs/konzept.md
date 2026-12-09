# Sunwax Suite – Grundkonzept und Core-Architektur

Version 1.0 · Stand 9. Dezember 2026 · freigegeben durch Christoph

---

## 0. Zusammenfassung in fünf Sätzen

1. Sunwax Suite wird als **modularer Monolith** gebaut: ein Programm, eine Datenbank, aber streng getrennte Module, die nur über definierte Schnittstellen (Service-API und Events) miteinander sprechen. Das ist in drei Wochen machbar und lässt sich später in Services aufteilen.
2. Der **Core** liefert alles, was jedes Modul braucht: Mandanten, Benutzer/Rollen/Rechte, Modul-Registry, Event-Bus, Audit-Log, gemeinsame Stammdaten (Partner, Adressen, Organisation), Konfiguration, Nummernkreise, Dokumente und eine einheitliche API.
3. **Branchen** sind keine Programmvarianten, sondern **Profile** (deklarative Dateien), die beim Einrichten eines Mandanten Module aktivieren, Zusatzfelder anlegen, einen Kontenplan laden, Workflows, Rollen und Begriffe setzen. Neue Branchen entstehen ohne Code.
4. Empfohlener Stack: **C# / .NET 10 im Backend, PostgreSQL, React + TypeScript im Frontend, Docker**. Cloud zuerst (Hosting Schweiz), On-Prem aus derselben Codebasis möglich.
5. MVP bis 31.12.: Core + Branchenprofile (3 Stück) + **Finanzen** (Kontenplan KMU, Journal, Debitoren/Kreditoren-Basis, MWST, QR-Rechnung, Bilanz/ER) + **Personal light** (Mitarbeitende, Verträge, Abwesenheiten). Lohnbuchhaltung nach Swissdec ist bewusst **nicht** im MVP.

---

## 1. Architektur des Core

### 1.1 Gesamtbild

```
┌──────────────────────────────────────────────────────────────┐
│  Web-Frontend (React)  ·  Modul-UIs werden per Registry       │
│  eingehängt (Menü, Routen, Widgets, Formularfelder)           │
└───────────────▲──────────────────────────────────────────────┘
                │ REST/JSON (OpenAPI) · später Webhooks
┌───────────────┴──────────────────────────────────────────────┐
│  API-Gateway-Schicht (Auth, Mandant, Rechte, Rate-Limit)      │
├──────────────────────────────────────────────────────────────┤
│  CORE                                                         │
│  Mandanten · IAM · Modul-Registry · Event-Bus · Audit-Log     │
│  Stammdaten · Konfiguration · Branchenprofile · Nummernkreise │
│  Dokumente/Dateien · Workflows · Benachrichtigungen · i18n    │
├──────────────────────────────────────────────────────────────┤
│  MODULE (je eigenes DB-Schema, eigene Rechte, eigene Events)  │
│  finance · hr · (später) crm · sales · purchasing · inventory │
│  · projects · time · fleet · pharmacy · transport · …         │
├──────────────────────────────────────────────────────────────┤
│  PostgreSQL (ein Cluster, Schema pro Modul, RLS pro Mandant)  │
│  + Objektspeicher (S3-kompatibel) für Belege/Dokumente        │
└──────────────────────────────────────────────────────────────┘
```

Grundregeln, die von Tag 1 gelten:

- **Ein Modul greift nie direkt auf die Tabellen eines anderen Moduls zu.** Es nutzt die öffentliche Service-Schnittstelle des anderen Moduls oder reagiert auf dessen Events. Damit bleiben Module austauschbar.
- **Jede Tabelle mit Geschäftsdaten hat eine Spalte `tenant_id`.** Die Trennung wird zusätzlich durch PostgreSQL Row-Level-Security erzwungen, nicht nur durch Anwendungscode.
- **Alles Schreibende erzeugt einen Audit-Eintrag** und, wo fachlich relevant, ein Event.
- **Geld ist nie Fliesskomma.** Beträge als `numeric(19,4)` plus Währungscode, im Code als Decimal-Typ.

### 1.2 Mandanten (Multi-Tenancy)

Empfehlung: **Shared Database, Shared Schema, `tenant_id` + Row-Level-Security.**

- Ein Mandant = eine rechtliche Einheit (Firma). Darüber eine optionale **Organisation** (Gruppe/Holding), damit später Konsolidierung und mehrere Firmen pro Kunde möglich sind.
- Jede Anfrage setzt nach der Authentifizierung `SET app.tenant_id = '…'` in der DB-Session; RLS-Policies filtern alle Abfragen automatisch.
- Mandanten-Attribute: Name, Rechtsform, UID (CHE-…), MWST-Nummer, Sitz/Kanton, Basiswährung (Default CHF), Sprache (Default de-CH), Geschäftsjahr, **gewähltes Branchenprofil**, aktive Module.
- Warum nicht eine DB pro Mandant: höherer Betriebsaufwand, Migrationen über viele DBs, für ein MVP unnötig. Für Kunden mit Sonderanforderungen (z. B. öV mit eigener Infrastruktur) bleibt die Option, eine **eigene Instanz** zu betreiben, da die Software ohnehin als Docker-Image ausgeliefert wird.

### 1.3 Benutzer, Rollen, Rechte (IAM)

Empfehlung: **RBAC mit feingranularen Permissions plus Daten-Scopes.**

- **Benutzer** existieren global, eine **Mitgliedschaft** verbindet Benutzer und Mandant (ein Treuhänder kann mehrere Mandanten betreuen).
- **Permission** = String nach dem Muster `modul.ressource.aktion`, z. B. `finance.journal.post`, `hr.employee.read_salary`. Jedes Modul deklariert seine Permissions im Manifest.
- **Rolle** = Bündel von Permissions, mandantenbezogen. Branchenprofile liefern Standardrollen (z. B. «Buchhaltung», «Geschäftsleitung», «Apotheker/in», «Disposition»).
- **Scopes** schränken Daten ein: z. B. Rolle «Teamleitung» sieht nur Mitarbeitende der eigenen Kostenstelle. Im MVP: Scope auf Organisationseinheit.
- **Vier-Augen-Prinzip** als Core-Funktion (Freigabe-Workflow), weil regulierte Branchen es brauchen (öV, Apotheke).
- Authentifizierung: im MVP eingebaut (E-Mail + Passwort mit Argon2, TOTP-2FA, Sessions). Architektur **OIDC-fähig**, damit später Microsoft Entra ID / Google / Keycloak angeschlossen werden kann (wichtig für öV-Betriebe mit eigener IT).

### 1.4 Modul-Registry und Plugin-Mechanismus

Jedes Modul ist ein eigenes Paket im Monorepo (`modules/finance`, `modules/hr`) mit einem **Manifest**:

```yaml
id: finance
name: Finanzen
version: 0.1.0
requires:
  core: ">=0.1"
  modules: []            # hr würde z. B. finance optional nutzen
permissions:
  - finance.account.read
  - finance.journal.post
  - …
events:
  publishes: [finance.journal.posted, finance.invoice.issued, finance.invoice.paid]
  subscribes: [hr.payroll.approved]
entities:               # für Zusatzfelder, Suche, Audit, Import
  - finance.account
  - finance.invoice
settings:               # mandantenspezifische Einstellungen mit Schema
  - key: vat.method
    type: enum
    values: [effective, net_tax_rate, flat_rate]
    default: effective
ui:
  menu: [{ label: Finanzen, route: /finance, icon: wallet }]
  widgets: [finance.cash_position]
migrations: ./migrations
```

Ablauf:

1. Beim Start lädt der Core alle Module, prüft Abhängigkeiten und Versionen, führt Migrationen aus und registriert Permissions, Events, Einstellungen, Menüs.
2. Pro Mandant wird in `core.tenant_modules` festgehalten, welche Module **aktiv** sind. Inaktive Module sind für den Mandanten unsichtbar (API liefert 404/403, Menü fehlt).
3. Module implementieren ein Interface mit Hooks: `onInstall`, `onEnableForTenant(tenant, profile)`, `onDisableForTenant`, `onUpgrade`.
4. **Erweiterungspunkte** statt Code-Patches: Zusatzfelder, Event-Handler, UI-Slots (z. B. «Tab im Mitarbeiterformular»), Workflow-Schritte, Berichte.

Im MVP sind Module **kompiliert mitgeliefert** (keine Installation zur Laufzeit). Echte Drittanbieter-Plugins (Marketplace) sind Phase 3 und benötigen dann Sandboxing; die Manifest-Struktur ist bereits darauf ausgelegt.

### 1.5 Event-Bus

Empfehlung: **Transactional Outbox in PostgreSQL + In-Process-Dispatcher**, später austauschbar gegen NATS JetStream.

- Ein Modul schreibt seine Daten **und** das Event in derselben DB-Transaktion (`core.outbox`). Dadurch gehen keine Events verloren und es gibt keine Phantom-Events.
- Ein Worker liest die Outbox, verteilt an registrierte Handler, markiert als verarbeitet, wiederholt bei Fehlern mit Backoff, verschiebt nach n Versuchen in eine Dead-Letter-Tabelle.
- Event-Format (versioniert, typisiert):

```json
{
  "id": "evt_01J…",
  "type": "finance.invoice.paid",
  "version": 1,
  "tenantId": "ten_…",
  "occurredAt": "2026-12-20T10:15:00Z",
  "actor": { "type": "user", "id": "usr_…" },
  "data": { "invoiceId": "…", "amount": "1250.00", "currency": "CHF" }
}
```

- Typische Flüsse: `hr.payroll.approved` → Finanzen bucht Lohnaufwand; `sales.invoice.issued` → Finanzen erstellt Debitorenposten; `inventory.stock.low` → Einkauf erstellt Bestellvorschlag.
- Dieselben Events speisen später **Webhooks** nach aussen und Benachrichtigungen.

### 1.6 Audit-Log

Rechtlicher Hintergrund Schweiz: Geschäftsbücherverordnung (GeBüV) verlangt Integrität, Nachvollziehbarkeit und 10 Jahre Aufbewahrung; revDSG verlangt Nachvollziehbarkeit beim Zugriff auf Personendaten.

Empfehlung:

- Tabelle `core.audit_log`, **nur Einfügen** (DB-Rechte entziehen UPDATE/DELETE).
- Eintrag: Zeitpunkt, Mandant, Akteur, Aktion, Entität + ID, **Diff (vorher/nachher)**, Request-ID, IP, Grund (optional, Pflicht bei Stornos).
- **Hash-Kette** pro Mandant (jeder Eintrag enthält den Hash des vorherigen), damit nachträgliche Manipulation erkennbar ist. Prüffunktion im Admin-Bereich.
- Buchhaltung zusätzlich: gebuchte Belege sind **unveränderbar**; Korrektur nur per Storno-/Gegenbuchung. Das ist eine Regel im Modul Finanzen, nicht nur im Audit-Log.
- Lesezugriffe auf besonders schützenswerte Daten (Lohn, Gesundheit, Betäubungsmittel) werden ebenfalls protokolliert.

### 1.7 Gemeinsame Stammdaten

Der Core besitzt nur Stammdaten, die **mehrere Module** brauchen:

| Objekt | Zweck | Beispiel-Nutzer |
|---|---|---|
| **Partner** (Person oder Organisation) | Ein Kontakt kann gleichzeitig Kunde, Lieferant, Mitarbeitende/r sein | Finanzen, Verkauf, Personal |
| Adresse, Kontaktweg, Bankverbindung (IBAN/QR-IBAN) | mehrfach pro Partner, gültig von/bis | alle |
| **Organisationseinheit** | Firma → Standort → Abteilung → Team | Rechte-Scopes, Kostenstellen, Personal |
| **Standort** | Filiale, Werkstatt, Depot, Apotheke | Lager, Personal, öV |
| Währungen, Wechselkurse | CHF Default, EUR häufig | Finanzen, Verkauf |
| Länder, Kantone, Sprachen | Stammlisten | alle |
| Einheiten (Stk, h, m², kg …) | Mengen | Lager, Verkauf, Schreinerei |
| Steuercodes (MWST) | als Referenz, gepflegt durch Finanzen | Finanzen, Verkauf, Einkauf |
| **Nummernkreise** | Rechnungs-, Beleg-, Personalnummern, lückenlos wo nötig | alle |
| Dokumente/Dateien | Belege, Verträge, Scans mit Metadaten | alle |

Module erweitern Partner mit **Rollen** (`finance.customer`, `finance.vendor`, `hr.employee`), statt eigene Personentabellen zu führen. So gibt es keine doppelten Adressen.

### 1.8 Zusatzfelder (Custom Fields)

Kern für die Branchenfreiheit.

- Jede im Manifest deklarierte Entität hat eine Spalte `custom jsonb`.
- Definitionen liegen in `core.field_definitions` (Entität, Schlüssel, Typ, Label de/fr/it/en, Pflicht, Validierung, Sichtbarkeit nach Rolle, Quelle: Profil oder Mandant).
- Validierung per JSON-Schema im Backend; das Frontend rendert Formulare automatisch aus den Definitionen.
- Indexe (GIN bzw. Ausdrucksindex) für Felder, die gefiltert werden sollen.
- Typen im MVP: Text, Zahl, Betrag, Datum, Ja/Nein, Auswahl, Mehrfachauswahl, Verweis auf Partner/Entität.

### 1.9 Konfiguration

Drei Ebenen, die sich überschreiben: **System-Default → Branchenprofil → Mandant** (später zusätzlich Organisationseinheit und Benutzer).

- Jede Einstellung ist im Manifest mit Typ, Default und Validierung deklariert, daher gibt es automatisch eine Einstellungsoberfläche.
- Feature-Flags laufen über denselben Mechanismus.
- Änderungen an Einstellungen werden auditiert.

### 1.10 Workflows

Empfehlung: **einfache Zustandsautomaten**, deklarativ definiert, keine vollwertige BPMN-Engine im MVP.

```yaml
id: finance.vendor_invoice.approval
entity: finance.vendor_invoice
states: [draft, submitted, approved, rejected, posted]
transitions:
  - from: draft      to: submitted  permission: finance.vendor_invoice.submit
  - from: submitted  to: approved   permission: finance.vendor_invoice.approve
    guard: "amount <= user.approval_limit"
    four_eyes: true
  - from: approved   to: posted     action: finance.post_vendor_invoice
```

Branchenprofile können Workflows **ersetzen oder erweitern** (z. B. öV: zweite Freigabe ab CHF 10 000). BPMN (z. B. Camunda/Zeebe) erst prüfen, wenn echte Langläufer-Prozesse gebraucht werden.

### 1.11 API

- **REST/JSON mit OpenAPI 3.1**, automatisch aus dem Code generiert; daraus wird der typisierte Frontend-Client erzeugt.
- Pfade: `/api/v1/{modul}/{ressource}`, z. B. `/api/v1/finance/invoices`.
- Einheitliche Konventionen: Paginierung (Cursor), Filter, Sortierung, Fehlerformat nach RFC 9457 (Problem Details), Idempotency-Key bei POST, optimistisches Locking über `version`.
- Authentifizierung: Session-Cookie fürs Web, **API-Tokens** pro Mandant für Integrationen.
- Später: Webhooks (aus dem Event-Bus), Import/Export (CSV, Excel), Schnittstellen Banken (ISO 20022 camt.053/054, pain.001), Swissdec, E-Rechnung.

### 1.12 Querschnitt

- **Sprache:** UI und Stammtexte mehrsprachig vorbereitet (de-CH zuerst, fr/it/en später). Formatierung Schweiz: `1'234.50`, Datum `31.12.2026`.
- **Suche:** PostgreSQL-Volltext im MVP, später Meilisearch/OpenSearch.
- **Dateien:** S3-kompatibler Speicher (lokal MinIO, produktiv Schweizer Anbieter wie Exoscale oder Infomaniak).
- **Hosting:** Daten in der Schweiz (wichtig für öV, Apotheke, revDSG-Vertrauen).
- **Backups:** tägliche Point-in-Time-Recovery der DB, verschlüsselt, getestet.

---

## 2. Technologie-Stack (überarbeitet in v0.2)

### 2.1 Produktvision als Massstab

Sunwax Suite soll die Breite von SAP Business One / Business Central / Odoo mit der Konsolidierung und Planung von Lucanet verbinden, aber deutlich einfacher zu bedienen sein. Daraus folgt: Es ist ein **eigenes, verkaufbares Produkt mit langer Lebensdauer** (10+ Jahre), das sehr viele Buchungen verarbeitet, mehrere Firmen konsolidiert und von Kunden auch selbst betrieben werden kann. Die Sprache muss deshalb vor allem drei Dinge gut können: exakt rechnen, sauber modularisieren, über Jahre wartbar bleiben.

### 2.2 Empfehlung: C# / .NET 10 im Backend, TypeScript/React im Frontend

| Kriterium | C# / .NET 10 | TypeScript / Node.js | Java / Spring | Go |
|---|---|---|---|---|
| Geldbeträge exakt | **nativer `decimal`-Typ** | nur über Zusatzbibliothek, fehleranfällig | `BigDecimal`, umständlich | nur über Zusatzbibliothek |
| Leistung / Ressourcen | **sehr hoch**, wenig RAM, Multithreading | gut für I/O, schwach bei Rechenlast (Abschlüsse, Konsolidierung) | hoch, aber mehr RAM | sehr hoch |
| Modularität | **Assemblies/Projekte pro Modul, Compiler erzwingt Grenzen** | Pakete, Grenzen nur per Konvention | gut (Module/Maven) | Pakete, wenig ERP-Werkzeuge |
| ERP-Ökosystem | **sehr gut** (Business Central selbst ist .NET; Reporting, PDF, Excel, Swissdec-Anbieter) | mittel | sehr gut (SAP-Welt) | schwach |
| Datenbank-Werkzeuge | EF Core + Dapper, sehr ausgereift | gut | sehr gut | mittel |
| Entwickler in der Schweiz | **sehr viele** | sehr viele | viele | wenige |
| On-Prem und Cloud | Linux, Windows, Docker | Linux, Docker | Linux, Docker | Linux, Docker |

Damit wechselt meine Empfehlung gegenüber v0.1 von TypeScript zu **.NET**: Für ein Produkt in der Liga von Business Central und Lucanet sind exakte Beträge, Rechenleistung bei Abschlüssen/Konsolidierung und vom Compiler erzwungene Modulgrenzen wichtiger als «eine Sprache für alles». Im Frontend bleibt TypeScript/React, weil dort die besten Werkzeuge für datenlastige Oberflächen liegen. Der typisierte Frontend-Client wird aus der OpenAPI-Beschreibung des Backends generiert, die Typen bleiben also trotzdem durchgängig.

Rust und C++ wären noch schneller, aber die Entwicklung dauert deutlich länger und es gibt kaum ERP-Bibliotheken. Bei einem ERP entscheidet ohnehin die Datenbank über die Geschwindigkeit, nicht die Sprache.

### 2.3 Stack im Detail

| Bereich | Empfehlung | Warum |
|---|---|---|
| Backend | **C# / .NET 10 (LTS), ASP.NET Core Minimal APIs** | schnell, LTS bis Ende 2028, plattformunabhängig |
| Modulstruktur | ein .NET-Projekt pro Modul (`Sunwax.Finance`, `Sunwax.Hr`), Architekturtests (NetArchTest) verhindern verbotene Zugriffe | Modulgrenzen technisch erzwungen |
| Datenbank | **PostgreSQL 17** | Row-Level-Security, JSONB, `numeric`, Schemas pro Modul, lizenzfrei (wichtig für On-Prem) |
| DB-Zugriff | **EF Core** für Schreiben, **Dapper** für schwere Berichte | Komfort plus volle SQL-Leistung |
| Validierung | FluentValidation | klar, testbar |
| Events/Jobs | Outbox in Postgres + Hintergrunddienst; **Wolverine** oder eigene Umsetzung | ohne zusätzliche Infrastruktur, später RabbitMQ/NATS |
| Auth | ASP.NET Core Identity (Passwort, TOTP), OIDC-fähig | SSO mit Entra ID/Keycloak später ohne Umbau |
| Frontend | **React + Vite + TypeScript**, TanStack Router/Query/Table, shadcn/ui | moderne Business-UI, kein Lizenzaufwand |
| API | REST + OpenAPI 3.1, Frontend-Client generiert | ein Vertrag zwischen Backend und Frontend |
| PDF / QR-Rechnung | **QuestPDF** + **Codecrete.SwissQRBill** | normkonforme Swiss QR-Rechnung |
| Excel-Export | ClosedXML | Standard |
| Tests | xUnit, Testcontainers (echte Postgres), Playwright | Buchungslogik gegen echte DB |
| Auslieferung | Docker-Images (API, Worker, Web) | identisch für Cloud und On-Prem |
| CI/CD | GitHub Actions | Standard |

Bewusst **nicht** gewählt: Microservices (zu viel Aufwand, schlechter für On-Prem), NoSQL als Hauptspeicher, Low-Code-Plattformen, Odoo/ERPNext als Basis (dann wäre es kein eigenes Produkt), Microsoft SQL Server (Lizenzkosten bei On-Prem-Kunden).

### 2.4 Cloud oder On-Prem

Empfehlung: **Cloud zuerst, On-Prem als gleichwertige Option aus derselben Codebasis.**

- **Cloud (SaaS), Standard für KMU, Startups, Handwerk, Apotheken:** Hosting in der Schweiz (z. B. Infomaniak, Exoscale, Swisscom), mehrere Mandanten auf einer Installation, Updates zentral, tiefe Kosten pro Kunde. Das ist auch das Modell von Business Central Online und Odoo Online.
- **On-Prem bzw. eigene Instanz, für regulierte Kunden wie öV:** gleiche Docker-Images, ausgeliefert für den eigenen Server oder eine Private Cloud, nur ein Mandant oder eine Gruppe. Updates per Versionspaket.
- Damit beides geht, gilt von Anfang an: keine Abhängigkeit von Diensten eines bestimmten Cloud-Anbieters, nur PostgreSQL + S3-kompatibler Speicher, Konfiguration über Umgebungsvariablen, Datenbank-Migrationen laufen automatisch beim Start.
- Fürs MVP bauen und betreiben wir nur die Cloud-Variante; die On-Prem-Auslieferung ist eine Paketierungsaufgabe, kein Umbau.

### 2.5 Folgen für den Funktionsumfang (Lucanet-Teil)

Konsolidierung, Planung und Budget sind als eigenes Modul `consolidation` nach dem MVP vorgesehen. Der Core ist darauf vorbereitet: Über den Mandanten steht die **Organisation (Gruppe)**, Mandanten haben eigene Kontenpläne mit Zuordnung auf einen Konzernkontenplan, und Fremdwährungskurse sind Core-Stammdaten.

---

## 3. Branchenwahl technisch

### 3.1 Prinzip

Ein **Branchenprofil** ist ein versioniertes Paket aus Konfigurationsdateien (YAML), kein Code. Es wird beim Anlegen eines Mandanten gewählt und kann später geändert oder **kombiniert** werden (Profile können von anderen erben, z. B. `schreinerei` erbt von `kmu_basis`).

```
profiles/
  kmu_basis/
    profile.yaml          # Metadaten, Vererbung, aktive Module
    chart_of_accounts.csv # Kontenplan
    vat_codes.yaml        # MWST-Codes
    fields.yaml           # Zusatzfelder pro Entität
    roles.yaml            # Standardrollen
    workflows/*.yaml      # Workflow-Varianten
    terminology.yaml      # Begriffe ersetzen (z. B. «Kunde» → «Patient/in»)
    settings.yaml         # Defaults für Modul-Einstellungen
    reports/*.yaml        # Standardberichte, KPIs, Dashboard
    seed/*.csv            # Beispieldaten (optional)
  schreinerei/
  apotheke/
  oev_reguliert/
```

### 3.2 Was ein Profil steuert

| Bereich | Wirkung | Beispiel |
|---|---|---|
| **Module** | aktiviert Pflicht- und empfohlene Module | Apotheke: `pharmacy`, `inventory`, `pos`; Schreinerei: `projects`, `time`, `bom` |
| **Kontenplan** | lädt Kontenrahmen + branchenspezifische Konten | KMU-Kontenrahmen (Sterchi/veb.ch) als Basis; öV: Struktur nach RKV mit Spartenrechnung |
| **MWST** | Methode und Codes | Startup: effektive Methode; kleine Schreinerei: Saldosteuersatz |
| **Zusatzfelder** | erweitert Entitäten | Mitarbeitende öV: Fahrberechtigung, Führerausweis-Kategorie, Ablauf medizinische Untersuchung; Apotheke: GLN, Berufsausübungsbewilligung |
| **Workflows** | ersetzt/erweitert Freigaben | öV: Vier-Augen bei Beschaffung ab Schwellenwert, Abgeltungs-Reporting |
| **Rollen** | Standardrollen mit Rechten | Apotheke: «Apotheker/in», «Pharma-Assistent/in» |
| **Begriffe** | UI-Texte | Schreinerei: «Auftrag» statt «Projekt» |
| **Kostenrechnung** | Dimensionen | öV: Linie/Sparte (abgeltungsrelevant vs. nicht); Schreinerei: Auftrag/Werkstatt |
| **Compliance-Flags** | schaltet Regeln ein | `regulated: true` → strengere Audits, Pflicht-Begründungen, Aufbewahrungsregeln |
| **Dashboard/Berichte** | Start-KPIs | Startup: Burn Rate, Runway; Schreinerei: Auftragsmarge |

### 3.3 Ablauf beim Anlegen eines Mandanten

1. Assistent: Firmendaten, Rechtsform, MWST-Status → **Branche wählen** (Karten mit Beschreibung, Suche, «Andere / frei konfigurieren»).
2. Core löst die Profilkette auf (`schreinerei` → `kmu_basis` → `system`), mischt die Dateien (spätere überschreiben frühere).
3. Für jedes Modul in der Liste: `onEnableForTenant(tenant, profile)` → Modul legt seine Daten an (Finanzen: Kontenplan, MWST-Codes, Geschäftsjahr; Personal: Abwesenheitsarten).
4. Core legt Zusatzfelder, Rollen, Workflows, Einstellungen, Begriffe an und protokolliert alles im Audit-Log mit der Profilversion.
5. Der Mandant kann danach **alles individuell anpassen**; Anpassungen werden als Mandanten-Ebene gespeichert, damit ein Profil-Update später gezielt nachgezogen werden kann (Vergleich «Profil vs. Mandant»).

### 3.4 Freiheit

- «**Andere / eigene Branche**»: Start mit `kmu_basis`, dann Module, Felder, Konten frei wählen. Das Ergebnis kann **als eigenes Profil exportiert** und wiederverwendet werden (z. B. für Treuhänder, die viele Coiffeursalons betreuen).
- Mehrere Profile kombinierbar (z. B. `apotheke` + `onlineshop`).

### 3.5 Profile im MVP

Empfehlung: **drei** sauber ausgearbeitete Profile, an denen das Konzept bewiesen wird. Weitere folgen als reine Konfigurationsarbeit.

1. `kmu_basis` (KMU/Startup) – Basis für alle anderen
2. `oev_reguliert` – erster echter Kundenfall (BLT AG): Spartenrechnung, Vier-Augen, strengeres Audit
3. `schreinerei` – Handwerk mit Aufträgen und Zeiterfassung (Felder und Rollen; die Module Projekte/Zeit folgen nach dem MVP)

`apotheke` folgt direkt nach dem MVP (braucht Warenwirtschaft/Kasse, die im MVP fehlen).

Hinweis zu öV: Die konkreten Vorgaben (RKV, Abgeltung nach ARPV, BAV-Reporting) sollten mit einer Fachperson aus einem Transportunternehmen validiert werden, bevor das Profil produktiv genutzt wird.

---

## 4. MVP-Scope und Wochenplan

### 4.1 Ehrliche Einordnung

Drei Wochen (9.–31.12., inkl. Feiertage) sind für ein ERP sehr knapp. Machbar ist ein **funktionsfähiges, vorführbares MVP**, mit dem ein KMU seine Buchhaltung führen und Mitarbeitende verwalten kann. **Nicht** machbar ist produktionsreife Lohnbuchhaltung oder ein vollständiges öV-Reporting. Der Plan setzt voraus, dass mit starker KI-Unterstützung gearbeitet wird und Christoph Entscheide schnell trifft.

### 4.2 Im MVP

**Core**
- Mandanten anlegen mit Branchenassistent (3 Profile)
- Login, 2FA, Benutzer einladen, Rollen und Rechte
- Modul-Registry mit Aktivierung pro Mandant
- Event-Bus (Outbox), Audit-Log mit Hash-Kette und Ansicht
- Partner (Kunden/Lieferanten/Personen), Adressen, Bankverbindungen
- Organisationseinheiten, Nummernkreise, Zusatzfelder, Einstellungen
- Dateiablage für Belege
- REST-API mit OpenAPI-Doku, API-Tokens

**Finanzen**
- Kontenplan KMU (aus Profil), Konten verwalten
- Geschäftsjahre und Perioden, Periodenabschluss (sperren)
- Journal: manuelle Buchungen, Sammelbuchungen, Storno, Belege anhängen
- MWST-Codes 2026 (8.1 % / 2.6 % / 3.8 %), effektive Methode und Saldosteuersatz, MWST-Auswertung pro Quartal/Semester
- Debitoren: Ausgangsrechnung mit **Swiss QR-Rechnung** (PDF), offene Posten, manuelle Zahlungserfassung
- Kreditoren: Eingangsrechnung erfassen mit Freigabe-Workflow, offene Posten
- Berichte: Hauptbuch, Saldenliste, Bilanz, Erfolgsrechnung (PDF/Excel-Export)
- Kostenstellen als Dimension

**Personal (light)**
- Mitarbeitende (als Partner-Rolle) mit Personalien, AHV-Nummer, Eintritt/Austritt, Organisationseinheit
- Verträge: Pensum, Lohn (nur Stammdaten), Funktion
- Abwesenheiten: Ferien, Krankheit, Unfall, Militär; Ferienguthaben
- Dokumente pro Mitarbeitende/r
- Profil-Zusatzfelder (z. B. öV-Fahrberechtigungen)

### 4.3 Bewusst nach dem MVP

Lohnbuchhaltung mit Swissdec/ELM, Bankanbindung (camt/pain), E-Rechnung, Mahnwesen, Anlagenbuchhaltung, Budget, Konsolidierung, Verkauf/Einkauf/Lager, Projekte/Zeit, Kasse, Apotheke-Modul, öV-Fachmodule, Mehrsprachigkeit fr/it/en, Mobile App, Marketplace.

### 4.4 Wochenplan

| Zeitraum | Ziel | Ergebnis |
|---|---|---|
| **Mi 9. – Fr 11.12.** | Konzept freigeben | Offene Fragen 1–6 beantwortet, Konzept v1.0, Repository angelegt |
| **Woche 1: Sa 12. – Fr 18.12.** | **Core** | Monorepo, CI, Docker; DB mit RLS; Auth + 2FA; Mandanten, Benutzer, Rollen; Modul-Registry; Outbox; Audit-Log; Partner, Org-Einheiten, Nummernkreise, Zusatzfelder; App-Shell im Frontend (Menü aus Registry, Formulare aus Feldern) |
| **Woche 2: Sa 19. – Mi 23.12.** | **Finanzen Kern** | Profile `kmu_basis`, `schreinerei`, `oev_reguliert` mit Kontenplan; Konten, Perioden, Journal, Storno, MWST-Codes; Saldenliste, Bilanz, ER |
| **Do 24. – So 27.12.** | Puffer Feiertage | nur wenn Zeit: Fehlerbehebung |
| **Woche 3a: Mo 28. – Di 29.12.** | **Finanzen Ergänzung** | Debitoren mit QR-Rechnung, Kreditoren mit Freigabe, MWST-Auswertung |
| **Woche 3b: Mi 30.12.** | **Personal light** | Mitarbeitende, Verträge, Abwesenheiten |
| **Do 31.12.** | Abschluss | End-to-End-Test pro Profil, Demo-Mandanten, Deployment auf Testserver, kurze Anleitung |

Kritischer Pfad: Core muss bis 18.12. stehen. Wenn das rutscht, wird **Personal light** auf Januar verschoben, nicht die Qualität von Core oder Finanzen.

### 4.5 Definition of Done fürs MVP

- Ein neuer Mandant «Schreinerei Muster AG» kann in unter 10 Minuten angelegt werden und hat danach Kontenplan, MWST-Codes, Rollen.
- Eine Ausgangsrechnung mit QR-Teil wird erstellt, bezahlt erfasst und erscheint korrekt in Bilanz, ER und MWST-Auswertung.
- Gebuchte Belege sind nicht änderbar; jede Änderung ist im Audit-Log nachvollziehbar und die Hash-Kette ist gültig.
- Zwei Mandanten sehen gegenseitig keine Daten (automatisierter Test gegen RLS).
- Ein zweites Modul (Personal) wurde ohne Änderung am Core angeschlossen.

---

## 5. Entscheide und offene Fragen

### 5.1 Entschieden (9.12.2026)

- **Produkt:** Sunwax Suite wird ein eigenes, verkaufbares Produkt, angelehnt an SAP/Business Central/Odoo (ERP) und Lucanet (Konsolidierung, Budget, Planung), aber einfacher.
- **Team:** Christoph und Claude. Claude schreibt den Grossteil des Codes, Christoph entscheidet fachlich und prüft. Darum: klare Konventionen, viele automatische Tests, kleine Schritte.
- **Stack:** C# / .NET 10, PostgreSQL, React/TypeScript (Abschnitt 2).
- **Betrieb:** Cloud zuerst (Schweiz), On-Prem aus derselben Codebasis.
- **Erster Nutzer:** Christoph selbst (Profil `kmu_basis`), danach absehbar **BLT AG** (regulierter öV). Folge: Das Profil `oev_reguliert` ist nicht nur Konzeptbeweis, sondern der erste echte Kundenfall. Im MVP wird es mit Kontenstruktur, Spartenrechnung als Kostendimension, Vier-Augen-Freigaben und strengem Audit angelegt; die fachliche Prüfung mit BLT folgt im Januar. Für BLT ist eine eigene Instanz (Private Cloud oder On-Prem) wahrscheinlich.

### 5.2 Entschieden (9.12.2026, zweite Runde)

- **Betrieb:** Cloud zuerst; der Wechsel auf On-Prem muss schnell möglich sein. Darum: nur PostgreSQL + S3-Speicher, keine Cloud-spezifischen Dienste, ein Installationspaket (Docker Compose) wird ab dem MVP mitgepflegt.
- **Lohnabrechnung:** nicht im MVP. Personal kommt ohne Lohnabrechnung.
- **Anforderungen BLT/öV:** bestätigt Christoph selbst.
- **Rechtsformen:** werden im Core als Stammliste geführt und sind pro Mandant änderbar (mit Audit-Eintrag): Einzelunternehmen, Kollektivgesellschaft, Kommanditgesellschaft, Aktiengesellschaft, Kommanditaktiengesellschaft, GmbH, Genossenschaft, Verein, Stiftung, Zweigniederlassung, öffentlich-rechtliche Körperschaft/Anstalt. Die Rechtsform steuert Defaults (z. B. Eigenkapitalkonten im Kontenplan: Aktienkapital bei AG, Stammkapital bei GmbH, Eigenkapital/Privat bei Einzelunternehmen).
- **Hoster:** noch offen, keine Vorgabe. Entscheid vor dem ersten produktiven Betrieb.
- **Sprache:** nur Deutsch. Texte werden trotzdem zentral abgelegt, damit eine Übersetzung später ohne Umbau möglich ist.
- **Branding:** später.
- **Geschäftsmodell:** Abo pro Benutzer und Modul. Der Core erhält dafür eine **Lizenzverwaltung**: pro Mandant und Modul eine Anzahl lizenzierter Benutzer; ein Benutzer belegt eine Lizenz, sobald er eine Rolle mit Rechten in diesem Modul hat. Im MVP wird nur gezählt und angezeigt, nicht gesperrt.
- **GitHub:** Christoph hat einen Account; privates Repository «sunwax-suite» wird angelegt, sobald GitHub mit Claude verbunden ist.

## Anhang A – Datenmodell Core (vereinfacht)

```
core.organizations      (id, name)
core.tenants            (id, organization_id, name, legal_form, uid, vat_no, canton,
                         base_currency, locale, fiscal_year_start, profile_ids[], created_at)
core.users              (id, email, password_hash, totp_secret, status)
core.memberships        (user_id, tenant_id, status)
core.roles              (id, tenant_id, key, name, source[profile|tenant])
core.role_permissions   (role_id, permission)
core.member_roles       (user_id, tenant_id, role_id, scope_org_unit_id?)
core.modules            (id, version, installed_at)
core.tenant_modules     (tenant_id, module_id, enabled, enabled_at)
core.settings           (tenant_id, key, value jsonb, source)
core.field_definitions  (tenant_id, entity, key, type, config jsonb, source)
core.partners           (id, tenant_id, kind[person|org], name, …, custom jsonb)
core.partner_roles      (partner_id, role)   -- finance.customer, hr.employee …
core.addresses / contacts / bank_accounts
core.org_units          (id, tenant_id, parent_id, kind, name)
core.number_ranges      (tenant_id, key, pattern, next_value, gapless)
core.files              (id, tenant_id, storage_key, mime, size, sha256, entity_ref)
core.workflow_defs / workflow_instances
core.outbox             (id, tenant_id, type, version, payload, created_at, processed_at, attempts)
core.audit_log          (id, tenant_id, ts, actor, action, entity, entity_id,
                         diff jsonb, reason, request_id, prev_hash, hash)
```

## Anhang B – Ordnerstruktur Monorepo (Vorschlag)

```
sunwax-suite/
  apps/
    api/            # ASP.NET-Core-Host, lädt Core + Module
    web/            # React-App-Shell
    worker/         # Outbox, Jobs
  packages/
    core/           # Core-Domäne (Backend)
    core-ui/        # App-Shell, Formular-Renderer, Tabellen
    sdk/            # Modul-SDK: Manifest-Typen, Hooks, Event-Typen
    shared/         # Geld, Datum, Fehler, gemeinsame Typen
  modules/
    finance/        # backend/, ui/, manifest.yaml, migrations/
    hr/
  profiles/
    kmu_basis/  schreinerei/  oev_reguliert/
  infra/            # docker-compose, CI
  docs/             # dieses Konzept, ADRs
```
