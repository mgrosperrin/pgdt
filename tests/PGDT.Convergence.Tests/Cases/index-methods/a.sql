CREATE TABLE t (a int, b text, c timestamptz, j jsonb, r int4range, i inet, n int[], p point, x box, q tsvector, u uuid);
CREATE INDEX t_btree ON t USING btree (a, b, c, u);
CREATE INDEX t_hash ON t USING hash (b);
CREATE INDEX t_gin ON t USING gin (j, n, q);
CREATE INDEX t_gist ON t USING gist (r, p, x, q);
CREATE INDEX t_spgist ON t USING spgist (b);
CREATE INDEX t_spgist_range ON t USING spgist (r);
CREATE INDEX t_brin ON t USING brin (a, c, r, i);
CREATE INDEX t_rtree ON t USING rtree (x);
