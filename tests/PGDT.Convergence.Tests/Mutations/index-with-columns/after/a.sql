CREATE TABLE t (id int, a bigint, b varchar(50), kept int, new int);
CREATE INDEX t_a ON t (a);
CREATE INDEX t_changed ON t (new, kept);
CREATE INDEX t_type ON t ((a + 1)) WHERE a > 5;
CREATE INDEX t_b ON t (b) WHERE b = 'x';
CREATE INDEX t_new ON t (new);
CREATE INDEX t_pattern ON t (b text_pattern_ops);
