CREATE EXTENSION citext;
CREATE EXTENSION hstore;
CREATE DOMAIN email AS citext CHECK (VALUE LIKE '%@%') CHECK (VALUE <> 'a@b');
CREATE TYPE settings AS (name citext, options hstore);
CREATE TABLE t (a email UNIQUE, b settings, c email[], CHECK (a <> 'x@y'));
