CREATE SCHEMA app;
CREATE TYPE app.status AS ENUM ('active', 'left');
CREATE TABLE app.people (id integer PRIMARY KEY, name text NOT NULL, status app.status NOT NULL, boss integer REFERENCES app.people, salary double precision, hired date);
CREATE TABLE app.absences (id bigint PRIMARY KEY, person integer NOT NULL REFERENCES app.people, days integer);
CREATE VIEW app.v AS SELECT id, name, salary FROM app.people;
CREATE MATERIALIZED VIEW app.m AS SELECT name, sum(salary) AS total FROM app.v GROUP BY name;
CREATE UNIQUE INDEX m_key ON app.m (name);
CREATE VIEW app.w AS SELECT * FROM app.m;
