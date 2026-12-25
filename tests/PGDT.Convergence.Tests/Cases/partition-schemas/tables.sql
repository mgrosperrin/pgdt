CREATE SCHEMA app;
CREATE SCHEMA archive;
CREATE TYPE app.kind AS ENUM ('a', 'b', 'c');
CREATE TABLE app.t (k app.kind, v int) PARTITION BY LIST (k);
CREATE TABLE archive.t_a PARTITION OF app.t FOR VALUES IN ('a');
CREATE TABLE archive."T b" PARTITION OF app.t FOR VALUES IN ('b', 'c');
CREATE INDEX ON app.t (v);
