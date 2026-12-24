CREATE TABLE t (a int, b text, c date, r int4range, "D d" int);
CREATE INDEX t_btree ON t (a) INCLUDE (b, "D d");
CREATE UNIQUE INDEX t_unique ON t (a, c) INCLUDE (b) WHERE a > 0;
CREATE INDEX t_gist ON t USING gist (r) INCLUDE (a, b);
CREATE INDEX t_spgist ON t USING spgist (b) INCLUDE (a);
CREATE INDEX t_same ON t (a) INCLUDE (a);
