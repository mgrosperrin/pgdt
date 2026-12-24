CREATE EXTENSION btree_gist;
CREATE EXTENSION btree_gin;
CREATE EXTENSION pg_trgm;
CREATE TABLE t (a int, b text);
CREATE INDEX gist_index ON t USING gist (b gist_trgm_ops);
CREATE INDEX gin_index ON t USING gin (b gin_trgm_ops);
CREATE INDEX expression_index ON t USING gist (lower(b) gist_trgm_ops);
CREATE TABLE u (b text, CONSTRAINT same EXCLUDE USING gist (b gist_trgm_ops WITH =));
