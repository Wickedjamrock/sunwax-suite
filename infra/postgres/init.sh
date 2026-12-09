#!/usr/bin/env bash
# Einrichtung PostgreSQL für Sunwax (einmalig als Superuser ausführen).
# Die Anwendung darf NICHT als Superuser laufen: Superuser umgehen Row-Level-Security
# und damit die Mandantentrennung. Die Anwendung prüft das beim Start.
#
# Benötigt: SUNWAX_DB_PASSWORD (Passwort des Anwendungsbenutzers)
# Verbindung über die üblichen libpq-Variablen (PGHOST, PGUSER, PGPASSWORD) bzw. im
# Docker-Init automatisch als POSTGRES_USER.
set -euo pipefail
: "${SUNWAX_DB_PASSWORD:?SUNWAX_DB_PASSWORD muss gesetzt sein}"

psql -v ON_ERROR_STOP=1 -v pw="$SUNWAX_DB_PASSWORD" --dbname postgres <<'EOSQL'
create role sunwax login password :'pw' createdb nosuperuser nobypassrls;
create database sunwax owner sunwax;
EOSQL
