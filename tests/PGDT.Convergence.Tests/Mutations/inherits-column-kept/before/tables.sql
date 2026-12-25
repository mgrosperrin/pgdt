CREATE TABLE a (x int, y text);
CREATE TABLE b () INHERITS (a);
CREATE TABLE c (y text) INHERITS (a);
