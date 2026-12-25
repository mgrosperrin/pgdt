CREATE SCHEMA app;
CREATE TYPE app.status AS ENUM ('active', 'left');
CREATE TABLE app.people (id integer PRIMARY KEY, name text NOT NULL, status app.status NOT NULL, boss integer REFERENCES app.people, salary numeric(10, 2), hired date);
CREATE TABLE app.absences (id bigint PRIMARY KEY, person integer NOT NULL REFERENCES app.people, days integer);
CREATE VIEW app.v WITH (security_invoker) AS SELECT id FROM app.people WHERE id > 0 WITH LOCAL CHECK OPTION; CREATE VIEW app.w WITH (security_barrier) AS SELECT id FROM app.people;
