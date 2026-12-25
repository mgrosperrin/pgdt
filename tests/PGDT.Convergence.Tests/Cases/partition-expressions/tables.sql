CREATE TABLE e (a int, b text, c timestamp) PARTITION BY RANGE ((a + 1), lower(b) COLLATE "C" text_pattern_ops, date_trunc('month', c));
CREATE TABLE e1 PARTITION OF e FOR VALUES FROM (1, 'a', '2024-01-01 00:00:00') TO (5, MAXVALUE, MAXVALUE);
CREATE TABLE f (a int) PARTITION BY LIST (abs(a));
CREATE TABLE f1 PARTITION OF f FOR VALUES IN (1);
