CREATE TABLE a (id int PRIMARY KEY, b int REFERENCES b);
CREATE TABLE b (id int PRIMARY KEY, a int REFERENCES a, n int REFERENCES old_a);
CREATE TABLE old_a (id int PRIMARY KEY, b int REFERENCES old_b);
CREATE TABLE old_b (id int PRIMARY KEY, a int REFERENCES old_a);
