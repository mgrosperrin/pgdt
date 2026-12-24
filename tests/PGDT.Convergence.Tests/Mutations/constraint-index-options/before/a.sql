CREATE TABLE t (a int, b int, c int, d int, CONSTRAINT t_key PRIMARY KEY (a) INCLUDE (b), CONSTRAINT t_b UNIQUE (b), CONSTRAINT t_storage UNIQUE (c) WITH (fillfactor = 50), CONSTRAINT t_d UNIQUE (d) INCLUDE (a));
CREATE TABLE u (a int CONSTRAINT u_a REFERENCES t);
