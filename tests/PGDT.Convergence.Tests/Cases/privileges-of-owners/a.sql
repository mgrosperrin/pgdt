CREATE SCHEMA app;
CREATE TABLE app.t (id int PRIMARY KEY, a text, "B" text);
CREATE VIEW app.v AS SELECT id, a FROM app.t;
CREATE MATERIALIZED VIEW app.m AS SELECT id FROM app.t;
CREATE SEQUENCE app.s;
CREATE TYPE app.e AS ENUM ('a', 'b');
CREATE TYPE app.c AS (x int);
CREATE TYPE app.r AS RANGE (subtype = int);
CREATE DOMAIN app.d AS text;
CREATE FUNCTION app.f(x int, y app.e) RETURNS int LANGUAGE sql AS 'SELECT 1';
CREATE PROCEDURE app.p() LANGUAGE sql AS 'SELECT 1';

ALTER TABLE app.t OWNER TO app_owner;
GRANT ALL ON app.t TO app_owner;
GRANT SELECT ON app.t TO app_reader;
GRANT SELECT ON app.v TO app_owner WITH GRANT OPTION;
ALTER FUNCTION app.f(int, app.e) OWNER TO app_owner;
REVOKE EXECUTE ON FUNCTION app.f(int, app.e) FROM PUBLIC;
