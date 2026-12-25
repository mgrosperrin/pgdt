CREATE SCHEMA app;
CREATE TYPE app.status AS ENUM ('active', 'left');
CREATE TABLE app.people (id integer PRIMARY KEY, name text NOT NULL, status app.status NOT NULL, boss integer REFERENCES app.people, salary numeric(10, 2), hired date);
CREATE TABLE app.absences (id bigint PRIMARY KEY, person integer NOT NULL REFERENCES app.people, days integer);
CREATE VIEW app.v AS SELECT id, name, salary FROM app.people WHERE id > 1;
CREATE VIEW app.new AS SELECT 1 AS a;
CREATE VIEW app.same AS SELECT id, name FROM app.v;
