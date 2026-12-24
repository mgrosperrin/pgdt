CREATE TABLE t (a text, b text GENERATED ALWAYS AS (upper(a)) STORED, c text GENERATED ALWAYS AS (a) STORED, d int, e int[], f text[]);
