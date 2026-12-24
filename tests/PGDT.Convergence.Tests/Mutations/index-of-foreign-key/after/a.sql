CREATE TABLE parent (a int, b int, c int, CONSTRAINT parent_b_key UNIQUE (b));
CREATE UNIQUE INDEX parent_a ON parent (a) INCLUDE (c);
CREATE TABLE child (a int CONSTRAINT child_a REFERENCES parent (a), b int CONSTRAINT child_b REFERENCES parent (b));
