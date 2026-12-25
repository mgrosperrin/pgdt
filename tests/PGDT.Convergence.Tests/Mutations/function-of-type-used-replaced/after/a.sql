CREATE TYPE m AS ENUM ('c', 'a');
CREATE FUNCTION f(p m) RETURNS int LANGUAGE sql IMMUTABLE AS 'SELECT 1';
CREATE TABLE t (a int DEFAULT f('a'), b int CHECK (f('a') > b), c m DEFAULT 'a', d int);
CREATE INDEX i ON t (f(c));
