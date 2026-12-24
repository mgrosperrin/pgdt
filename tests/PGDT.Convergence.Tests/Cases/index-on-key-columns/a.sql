CREATE TABLE parent (a int NOT NULL, b int NOT NULL, c int);
CREATE UNIQUE INDEX parent_a ON parent (a);
CREATE UNIQUE INDEX parent_a_b ON parent (b, a) INCLUDE (c);
CREATE TABLE child (a int CONSTRAINT child_a REFERENCES parent (a), b int, CONSTRAINT child_a_b FOREIGN KEY (a, b) REFERENCES parent (a, b));
CREATE INDEX child_a_idx ON child (a);
