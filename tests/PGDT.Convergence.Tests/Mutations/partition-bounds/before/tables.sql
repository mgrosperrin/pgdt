CREATE TABLE p (a int NOT NULL, b text, c int) PARTITION BY RANGE (a);
CREATE TABLE p1 PARTITION OF p FOR VALUES FROM (0) TO (10);
CREATE TABLE p2 PARTITION OF p FOR VALUES FROM (10) TO (20);
CREATE TYPE state AS ENUM ('new', 'paid', 'sent', 'lost');
CREATE TABLE bills (id int, state state) PARTITION BY LIST (state);
CREATE TABLE bills_open PARTITION OF bills FOR VALUES IN ('new', 'sent');
CREATE TABLE bills_paid PARTITION OF bills FOR VALUES IN ('paid');
