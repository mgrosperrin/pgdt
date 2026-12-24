CREATE TABLE p (id int PRIMARY KEY, code text, other int, CONSTRAINT p_code UNIQUE (code));
CREATE TABLE t (
    a int, b int, c int, d int, e int, f int CONSTRAINT t_f CHECK (f > 0),
    CONSTRAINT removed CHECK (a > 0), CONSTRAINT replaced CHECK (a > 1), CONSTRAINT keyed UNIQUE (a, b), CONSTRAINT kind UNIQUE (c), CONSTRAINT commented CHECK (b > 0),
    CONSTRAINT timing FOREIGN KEY (a) REFERENCES p, CONSTRAINT action FOREIGN KEY (b) REFERENCES p, CONSTRAINT gone FOREIGN KEY (c) REFERENCES p);
