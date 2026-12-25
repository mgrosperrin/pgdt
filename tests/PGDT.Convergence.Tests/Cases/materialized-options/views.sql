CREATE MATERIALIZED VIEW app.a WITH (fillfactor = 70, autovacuum_enabled = off, toast.autovacuum_enabled = false) AS SELECT * FROM app.people;
CREATE MATERIALIZED VIEW app.b (number, label) TABLESPACE pg_default AS SELECT id, name FROM app.people WITH DATA;
CREATE MATERIALIZED VIEW app.c USING heap AS SELECT 1 AS one WITH NO DATA;
CREATE MATERIALIZED VIEW app.d (first) AS SELECT id, name FROM app.a;
