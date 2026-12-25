CREATE SCHEMA app;
CREATE TYPE app.status AS ENUM ('active', 'left');
CREATE TABLE app.people (id integer PRIMARY KEY, name text NOT NULL, status app.status NOT NULL, boss integer REFERENCES app.people, salary numeric(10, 2), hired date);
CREATE TABLE app.absences (id bigint PRIMARY KEY, person integer NOT NULL REFERENCES app.people, days integer);
CREATE VIEW app.a AS SELECT id, name, salary AS pay, count(*) OVER () AS n FROM app.people;
CREATE TABLE app.copy (LIKE app.a, extra integer);
CREATE MATERIALIZED VIEW app.m AS SELECT * FROM app.a;
CREATE TABLE app.copy_of_stored (LIKE app.m INCLUDING ALL);
