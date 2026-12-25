CREATE DOMAIN a AS text CHECK (VALUE = 'x');
CREATE TABLE b (n int);
CREATE TYPE c AS ENUM ('x');
CREATE TYPE d AS (n int);
CREATE TYPE e AS ENUM ('n');
CREATE TABLE t (a a, c c);
