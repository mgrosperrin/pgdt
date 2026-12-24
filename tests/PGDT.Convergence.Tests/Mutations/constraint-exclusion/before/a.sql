CREATE TABLE t (a int, r int4range, x int, b text,
    CONSTRAINT c_operator EXCLUDE USING gist (r WITH &&), CONSTRAINT c_predicate EXCLUDE (a WITH =) WHERE (a > 0), CONSTRAINT c_method EXCLUDE (a WITH =),
    CONSTRAINT c_included EXCLUDE USING gist (r WITH &&), CONSTRAINT c_storage EXCLUDE (a WITH =) WITH (fillfactor = 50), CONSTRAINT c_timing EXCLUDE (a WITH =),
    CONSTRAINT c_gone EXCLUDE (x WITH =), CONSTRAINT c_keys EXCLUDE (a WITH =), CONSTRAINT c_becomes_unique EXCLUDE (a WITH =));
