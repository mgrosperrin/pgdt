CREATE TABLE t (a int, b int GENERATED ALWAYS AS (a * 2) STORED, c text, d tsvector GENERATED ALWAYS AS (to_tsvector('simple', coalesce(c, ''))) STORED);
CREATE INDEX t_b ON t (b) WHERE b > 10;
CREATE INDEX t_d ON t USING gin (d);
