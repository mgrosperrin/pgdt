CREATE TABLE t (
    a int, b int, c text, d int,
    CONSTRAINT t_key PRIMARY KEY (a) INCLUDE (c) WITH (fillfactor = 70),
    CONSTRAINT t_b UNIQUE (b) INCLUDE (c, d) USING INDEX TABLESPACE pg_default,
    CONSTRAINT t_b_only UNIQUE (b),
    CONSTRAINT t_c UNIQUE NULLS NOT DISTINCT (c) WITH (fillfactor = 50, deduplicate_items = off) DEFERRABLE,
    UNIQUE (d, a) INCLUDE (b));
CREATE TABLE u (a int REFERENCES t, b int REFERENCES t (b));
