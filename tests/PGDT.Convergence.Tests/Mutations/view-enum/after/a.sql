CREATE SCHEMA app;
CREATE TYPE app.status AS ENUM ('left', 'active', 'new');
CREATE TABLE app.people (id integer PRIMARY KEY, name text NOT NULL, status app.status NOT NULL, boss integer REFERENCES app.people, salary numeric(10, 2), hired date);
CREATE TABLE app.absences (id bigint PRIMARY KEY, person integer NOT NULL REFERENCES app.people, days integer);
CREATE VIEW app.v AS SELECT id FROM app.people WHERE status = 'active'; CREATE VIEW app.w AS SELECT id, status FROM app.people;
