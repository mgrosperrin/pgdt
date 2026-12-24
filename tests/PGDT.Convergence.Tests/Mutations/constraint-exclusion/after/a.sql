CREATE TABLE t (a int, r int4range, x int, b text,
    CONSTRAINT c_operator EXCLUDE USING gist (r WITH -|-), CONSTRAINT c_predicate EXCLUDE (a WITH =) WHERE (a > 5), CONSTRAINT c_method EXCLUDE USING hash (a WITH =),
    CONSTRAINT c_included EXCLUDE USING gist (r WITH &&) INCLUDE (a), CONSTRAINT c_storage EXCLUDE (a WITH =) WITH (fillfactor = 70), CONSTRAINT c_timing EXCLUDE (a WITH =) DEFERRABLE,
    CONSTRAINT c_new EXCLUDE (x WITH =), CONSTRAINT c_keys EXCLUDE (a WITH =, lower(b) WITH =), CONSTRAINT c_becomes_unique UNIQUE (a));
COMMENT ON CONSTRAINT c_new ON t IS 'x';
