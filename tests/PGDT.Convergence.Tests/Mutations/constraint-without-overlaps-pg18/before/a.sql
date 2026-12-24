CREATE EXTENSION btree_gist;
CREATE TABLE t (a int, r int4range, CONSTRAINT t_key UNIQUE (a, r), CONSTRAINT t_gone UNIQUE (r, a));
CREATE TABLE u (a int, r int4range);
