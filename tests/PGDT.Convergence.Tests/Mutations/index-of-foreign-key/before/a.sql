CREATE TABLE parent (a int, b int, c int);
CREATE UNIQUE INDEX parent_a ON parent (a);
CREATE UNIQUE INDEX parent_b ON parent (b);
CREATE TABLE child (a int CONSTRAINT child_a REFERENCES parent (a), b int CONSTRAINT child_b REFERENCES parent (b));
