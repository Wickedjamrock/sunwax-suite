-- Sunwax Core: Grundtabellen
-- Mandantentrennung: jede mandantenbezogene Tabelle hat tenant_id und Row-Level-Security (FORCE).
-- Der Mandant wird pro Transaktion mit set_config('app.tenant_id', ..., true) gesetzt.

create schema if not exists core;

create or replace function core.current_tenant() returns uuid
language sql stable as $$
  select nullif(current_setting('app.tenant_id', true), '')::uuid
$$;

-- Rechtsformen Schweiz (Stammliste, global)
create table core.legal_forms (
  code         text primary key,
  name         text not null,
  -- Art des Eigenkapitals, steuert Defaults im Kontenplan
  equity_kind  text not null check (equity_kind in ('share_capital','capital_contributions','owner_equity','partner_capital','cooperative_capital','association_assets','foundation_capital','endowment','none')),
  commercial_register boolean not null,
  sort_order   int not null
);

insert into core.legal_forms (code, name, equity_kind, commercial_register, sort_order) values
  ('einzelunternehmen',        'Einzelunternehmen',                      'owner_equity',          false, 10),
  ('kollektivgesellschaft',    'Kollektivgesellschaft',                  'partner_capital',       true,  20),
  ('kommanditgesellschaft',    'Kommanditgesellschaft',                  'partner_capital',       true,  30),
  ('ag',                       'Aktiengesellschaft (AG)',                'share_capital',         true,  40),
  ('kommanditaktiengesellschaft','Kommanditaktiengesellschaft',          'share_capital',         true,  50),
  ('gmbh',                     'Gesellschaft mit beschränkter Haftung (GmbH)', 'capital_contributions', true, 60),
  ('genossenschaft',           'Genossenschaft',                         'cooperative_capital',   true,  70),
  ('verein',                   'Verein',                                 'association_assets',    false, 80),
  ('stiftung',                 'Stiftung',                               'foundation_capital',    true,  90),
  ('zweigniederlassung',       'Zweigniederlassung',                     'none',                  true, 100),
  ('oeffentlich_rechtlich',    'Öffentlich-rechtliche Körperschaft/Anstalt', 'endowment',         false, 110);

-- Mandanten (eine rechtliche Einheit)
create table core.tenants (
  id                uuid primary key,
  name              text not null check (length(trim(name)) > 0),
  legal_form        text not null references core.legal_forms(code),
  uid               text null check (uid is null or uid ~ '^CHE-\d{3}\.\d{3}\.\d{3}$'),
  vat_number        text null,
  canton            text null check (canton is null or canton ~ '^[A-Z]{2}$'),
  base_currency     char(3) not null default 'CHF',
  locale            text not null default 'de-CH',
  fiscal_year_start_month int not null default 1 check (fiscal_year_start_month between 1 and 12),
  profile_id        text not null,
  settings          jsonb not null default '{}'::jsonb,
  created_at        timestamptz not null default now(),
  version           int not null default 1
);

-- Installierte Module (global) und Aktivierung pro Mandant
create table core.modules (
  id            text primary key,
  name          text not null,
  version       text not null,
  manifest      jsonb not null,
  registered_at timestamptz not null default now()
);

create table core.tenant_modules (
  tenant_id   uuid not null references core.tenants(id),
  module_id   text not null references core.modules(id),
  enabled     boolean not null default true,
  enabled_at  timestamptz not null default now(),
  primary key (tenant_id, module_id)
);

-- Lizenzen: Abo pro Benutzer und Modul (aktueller Stand; Änderungshistorie im Audit-Log)
create table core.module_licenses (
  tenant_id   uuid not null references core.tenants(id),
  module_id   text not null references core.modules(id),
  seats       int not null check (seats >= 0),
  updated_at  timestamptz not null default now(),
  primary key (tenant_id, module_id)
);

-- Audit-Log: nur Einfügen, Hash-Kette pro Mandant
create table core.audit_log (
  id          bigint generated always as identity primary key,
  tenant_id   uuid not null references core.tenants(id),
  seq         bigint not null,
  occurred_at timestamptz not null,
  actor       text not null,
  action      text not null,
  entity      text not null,
  entity_id   text not null,
  before      jsonb null,
  after       jsonb null,
  reason      text null,
  request_id  text null,
  prev_hash   text not null,
  hash        text not null,
  unique (tenant_id, seq)
);

-- Letzter bestätigter Eintrag pro Mandant. Damit fällt auch auf, wenn am Ende der Kette Einträge fehlen.
create table core.audit_heads (
  tenant_id uuid primary key references core.tenants(id),
  seq       bigint not null,
  hash      text not null
);

create or replace function core.audit_log_immutable() returns trigger
language plpgsql as $$
begin
  raise exception 'core.audit_log ist unveränderbar (% nicht erlaubt)', tg_op;
end $$;

create trigger audit_log_no_update before update or delete on core.audit_log
  for each row execute function core.audit_log_immutable();
create trigger audit_log_no_truncate before truncate on core.audit_log
  for each statement execute function core.audit_log_immutable();

-- Outbox: Systemtabelle für den Event-Worker, bewusst ohne RLS, nicht über die API erreichbar
create table core.outbox (
  id            uuid primary key,
  tenant_id     uuid not null,
  type          text not null,
  version       int not null,
  payload       jsonb not null,
  actor         text not null,
  occurred_at   timestamptz not null,
  processed_at  timestamptz null,
  attempts      int not null default 0,
  last_error    text null
);
create index outbox_pending on core.outbox (occurred_at) where processed_at is null;

-- Row-Level-Security
alter table core.tenants         enable row level security;
alter table core.tenants         force  row level security;
alter table core.tenant_modules  enable row level security;
alter table core.tenant_modules  force  row level security;
alter table core.module_licenses enable row level security;
alter table core.module_licenses force  row level security;
alter table core.audit_log       enable row level security;
alter table core.audit_log       force  row level security;
alter table core.audit_heads     enable row level security;
alter table core.audit_heads     force  row level security;

create policy tenant_isolation on core.tenants
  using (id = core.current_tenant()) with check (id = core.current_tenant());
create policy tenant_isolation on core.tenant_modules
  using (tenant_id = core.current_tenant()) with check (tenant_id = core.current_tenant());
create policy tenant_isolation on core.module_licenses
  using (tenant_id = core.current_tenant()) with check (tenant_id = core.current_tenant());
create policy tenant_isolation on core.audit_log
  using (tenant_id = core.current_tenant()) with check (tenant_id = core.current_tenant());
create policy tenant_isolation on core.audit_heads
  using (tenant_id = core.current_tenant()) with check (tenant_id = core.current_tenant());

-- Hash eines Audit-Eintrags. Wird beim Einfügen und beim Prüfen identisch in SQL berechnet,
-- damit die JSON-Normalisierung von jsonb keine Abweichungen erzeugt.
-- Eingabe ist ein JSON-Array: eindeutig getrennt, NULL und leerer Text bleiben unterscheidbar.
create or replace function core.audit_hash(
  p_tenant uuid, p_seq bigint, p_ts timestamptz, p_actor text, p_action text, p_entity text,
  p_entity_id text, p_before jsonb, p_after jsonb, p_reason text, p_request_id text, p_prev_hash text)
returns text language sql immutable as $$
  select encode(sha256(convert_to(jsonb_build_array(
    p_tenant, p_seq,
    to_char(p_ts at time zone 'UTC', 'YYYY-MM-DD"T"HH24:MI:SS.US"Z"'),
    p_actor, p_action, p_entity, p_entity_id,
    p_before, p_after, p_reason, p_request_id, p_prev_hash)::text, 'UTF8')), 'hex')
$$;
