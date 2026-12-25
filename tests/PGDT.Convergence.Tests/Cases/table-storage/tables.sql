CREATE UNLOGGED TABLE cache (k text PRIMARY KEY, v text);
CREATE TABLE tuned (id int, body text) WITH (fillfactor = 70, autovacuum_enabled = false, toast.autovacuum_enabled = off, autovacuum_vacuum_scale_factor = 0.05);
CREATE TABLE plain_one (a int) USING heap;
CREATE TABLE old_way (a int) WITH (oids = false) TABLESPACE pg_default;
CREATE TABLE compressed (a text COMPRESSION pglz, b text);
ALTER TABLE tuned ALTER COLUMN body SET STATISTICS 500;
