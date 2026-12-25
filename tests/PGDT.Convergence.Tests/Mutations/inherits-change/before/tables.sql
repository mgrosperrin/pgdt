CREATE TABLE a (x int, y text, CONSTRAINT a_x CHECK (x > 0));
CREATE TABLE b (x int, z int, CONSTRAINT b_x CHECK (x < 9));
CREATE TABLE c (own int) INHERITS (a);
CREATE TABLE d () INHERITS (a, b);
CREATE TABLE e (x int, y text);
