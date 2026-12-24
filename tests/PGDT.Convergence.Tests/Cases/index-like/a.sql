CREATE TABLE a_model (a int, b text, r int4range, CONSTRAINT model_r EXCLUDE USING gist (r WITH &&), CONSTRAINT model_key UNIQUE (a) INCLUDE (b) WITH (fillfactor = 60));
CREATE INDEX model_lower ON a_model (lower(b)) WITH (fillfactor = 70);
CREATE UNIQUE INDEX model_partial ON a_model (a DESC) WHERE a > 0;
CREATE INDEX ON a_model (b, a);
CREATE TABLE b_copy (LIKE a_model INCLUDING ALL);
CREATE TABLE only_indexes (LIKE a_model INCLUDING INDEXES, c int);
CREATE TABLE nothing (LIKE a_model);
CREATE INDEX all_of_it_c ON b_copy (b);
CREATE TABLE c_copy (LIKE b_copy INCLUDING ALL);
