CREATE TABLE p (id int PRIMARY KEY, code varchar(10) UNIQUE);
CREATE TABLE c (id int REFERENCES p, code varchar(10) REFERENCES p (code), a int, b int, UNIQUE (a, b), CHECK (a > b), CHECK (a > 0), gen int GENERATED ALWAYS AS (b) STORED, CONSTRAINT on_gen CHECK (gen > 0), CONSTRAINT with_gen UNIQUE (gen, b));
