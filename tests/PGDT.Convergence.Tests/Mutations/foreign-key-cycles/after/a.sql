CREATE TABLE a (id int PRIMARY KEY, b int REFERENCES b);
CREATE TABLE b (id int PRIMARY KEY, a int REFERENCES a, n int REFERENCES new_a);
CREATE TABLE new_a (id int PRIMARY KEY, b int REFERENCES new_b);
CREATE TABLE new_b (id int PRIMARY KEY, a int REFERENCES new_a);
