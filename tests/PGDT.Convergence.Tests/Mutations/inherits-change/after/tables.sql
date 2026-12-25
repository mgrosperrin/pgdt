CREATE TABLE a (x int, y text, n date DEFAULT '2024-01-01', CONSTRAINT a_x CHECK (x > 0));
CREATE TABLE b (x int, z int, CONSTRAINT b_x CHECK (x < 9));
CREATE TABLE c (x int, y text, own int);
CREATE TABLE d () INHERITS (a);
CREATE TABLE e (x int, y text) INHERITS (a);
