CREATE TYPE kind AS ENUM ('a', 'b');
CREATE TABLE p (k kind PRIMARY KEY, a kind[] UNIQUE);
CREATE TABLE c (k kind DEFAULT 'b' REFERENCES p, l kind, EXCLUDE (l WITH =));
