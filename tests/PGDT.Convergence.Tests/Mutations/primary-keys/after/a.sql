CREATE TABLE a (id int, x int PRIMARY KEY);
CREATE TABLE b (id int, x int, PRIMARY KEY (x, id));
CREATE TABLE c (id int CONSTRAINT new_name PRIMARY KEY, a int REFERENCES a, b int);
CREATE TABLE d (id int PRIMARY KEY);
CREATE TABLE e (id int, x int);
