-- What the queries of queries.sql read.
CREATE SCHEMA hr;
CREATE TYPE hr.status AS ENUM ('active', 'left', 'on leave');
CREATE TYPE hr.address AS (street text, town text, zip varchar(10));
CREATE DOMAIN hr.email AS text CHECK (VALUE LIKE '%@%');
CREATE TABLE hr.departments (id integer PRIMARY KEY, name text NOT NULL, parent integer REFERENCES hr.departments, budget numeric(12, 2));
CREATE TABLE hr.people (
    id integer PRIMARY KEY,
    name text NOT NULL,
    code varchar(12) UNIQUE,
    mail hr.email,
    status hr.status NOT NULL DEFAULT 'active',
    department integer REFERENCES hr.departments,
    manager integer REFERENCES hr.people,
    salary numeric(10, 2),
    rate real,
    hired date NOT NULL,
    seen timestamptz,
    home hr.address,
    tags text[],
    scores integer[],
    data jsonb,
    period daterange,
    is_admin boolean NOT NULL DEFAULT false);
CREATE TABLE hr.absences (id bigint PRIMARY KEY, person integer NOT NULL REFERENCES hr.people, "from" date NOT NULL, "to" date, "Reason" text, days smallint);
CREATE TABLE hr.votes (person integer REFERENCES hr.people, round smallint, id bigint, at timestamp, PRIMARY KEY (person, round));
CREATE VIEW hr.active_people AS SELECT id, name, department, salary FROM hr.people WHERE status = 'active';
CREATE MATERIALIZED VIEW hr.totals AS SELECT department, count(*) AS people, sum(salary) AS total FROM hr.people GROUP BY department;
CREATE SEQUENCE hr.numbers;
