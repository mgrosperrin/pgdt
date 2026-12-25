CREATE SCHEMA app;
CREATE TABLE app.t (a int);
CREATE TABLE t (a int);
CREATE FUNCTION f() RETURNS bigint LANGUAGE sql AS 'SELECT count(*) FROM t';
CREATE FUNCTION g() RETURNS bigint LANGUAGE sql SET search_path = app, public AS 'SELECT count(*) FROM t';
