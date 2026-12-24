CREATE TABLE p (id int PRIMARY KEY, code text, other int, CONSTRAINT p_code UNIQUE (code, id), CONSTRAINT p_other UNIQUE (other));
CREATE TABLE t (
    a int, b int, c int, d int, e int, f int, g int,
    CONSTRAINT added CHECK (d > 0), CONSTRAINT replaced CHECK (a > 2), CONSTRAINT keyed UNIQUE (b, a), CONSTRAINT kind CHECK (c > 0), CONSTRAINT commented CHECK (b > 0),
    CONSTRAINT timing FOREIGN KEY (a) REFERENCES p DEFERRABLE INITIALLY DEFERRED, CONSTRAINT action FOREIGN KEY (b) REFERENCES p ON DELETE CASCADE,
    CONSTRAINT moved FOREIGN KEY (e) REFERENCES p (other), PRIMARY KEY (d), CONSTRAINT with_new CHECK (g > a));
COMMENT ON CONSTRAINT commented ON t IS 'x';
