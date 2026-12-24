CREATE TABLE p (id bigint PRIMARY KEY, code text UNIQUE);
CREATE TABLE c (id bigint REFERENCES p, code text REFERENCES p (code), b int, gen int GENERATED ALWAYS AS (b + 1) STORED, CONSTRAINT on_gen CHECK (gen > 0), CONSTRAINT with_gen UNIQUE (gen, b));
