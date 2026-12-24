CREATE TABLE t (a text, b text GENERATED ALWAYS AS (a) STORED, c int GENERATED ALWAYS AS (length(a)) STORED, d int[], e int, f text);
