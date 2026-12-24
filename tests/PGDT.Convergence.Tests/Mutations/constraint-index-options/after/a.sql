CREATE TABLE t (a int, b int, c int, d int, CONSTRAINT t_key PRIMARY KEY (a) INCLUDE (b, c), CONSTRAINT t_b UNIQUE (b) INCLUDE (c) WITH (fillfactor = 90), CONSTRAINT t_storage UNIQUE (c), CONSTRAINT t_d UNIQUE (d));
CREATE TABLE u (a int CONSTRAINT u_a REFERENCES t);
