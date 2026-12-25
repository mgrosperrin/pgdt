CREATE SCHEMA app;
CREATE TYPE app.status AS ENUM ('active', 'left');
CREATE TABLE app.people (id integer PRIMARY KEY, name text NOT NULL, status app.status NOT NULL, boss integer REFERENCES app.people, salary numeric(10, 2), hired date);
CREATE TABLE app.absences (id bigint PRIMARY KEY, person integer NOT NULL REFERENCES app.people, days integer);
CREATE MATERIALIZED VIEW app.m WITH (fillfactor = 80, toast.autovacuum_enabled = off) AS SELECT id, name FROM app.people; COMMENT ON MATERIALIZED VIEW app.m IS 'y';
