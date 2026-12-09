-- Einrichtung PostgreSQL für Sunwax (einmalig als Superuser ausführen).
-- Die Anwendung darf NICHT als Superuser laufen: Superuser umgehen Row-Level-Security
-- und damit die Mandantentrennung. Die Anwendung prüft das beim Start.
-- Produktiv das Passwort ändern.
create role sunwax login password 'sunwax' createdb nosuperuser nobypassrls;
create database sunwax owner sunwax;
