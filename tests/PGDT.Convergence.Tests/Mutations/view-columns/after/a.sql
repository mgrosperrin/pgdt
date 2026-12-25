CREATE SCHEMA app;
CREATE TYPE app.status AS ENUM ('active', 'left');
CREATE TABLE app.people (id integer PRIMARY KEY, name text NOT NULL, status app.status NOT NULL, boss integer REFERENCES app.people, salary numeric(10, 2), hired date);
CREATE TABLE app.absences (id bigint PRIMARY KEY, person integer NOT NULL REFERENCES app.people, days integer);
CREATE VIEW app.v AS SELECT id AS number, name FROM app.people;
CREATE VIEW app.w AS SELECT name FROM app.v;
CREATE MATERIALIZED VIEW app.m AS SELECT * FROM app.w; CREATE INDEX m_name ON app.m (name); COMMENT ON VIEW app.w IS 'x'; COMMENT ON COLUMN app.w.name IS 'y';
