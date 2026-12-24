CREATE DOMAIN money_amount AS numeric(10, 2) CHECK (VALUE >= 0);
CREATE DOMAIN short AS varchar(20);
CREATE DOMAIN word AS text;
CREATE TABLE t (a money_amount DEFAULT 1, b money_amount[], s short DEFAULT 'x', w word DEFAULT 'y' COLLATE "C", n int,
    twice numeric GENERATED ALWAYS AS (a * 2) STORED, again money_amount GENERATED ALWAYS AS (a + n) STORED,
    UNIQUE (a), CHECK (a > 1), CHECK (s <> 'z'), CHECK (s IN ('x', 'y')), CHECK (w LIKE 'a%'), CHECK (lower(w) = w), CHECK (a BETWEEN 1 AND 5), CHECK (length(s) > n));
CREATE INDEX i ON t (a, s, w text_pattern_ops);
CREATE INDEX j ON t (lower(s), (a + 1)) WHERE a > 10 AND w <> '';
