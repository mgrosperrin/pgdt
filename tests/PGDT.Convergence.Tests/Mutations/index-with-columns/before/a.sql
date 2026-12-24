CREATE TABLE t (id int, a int, b text, gone int, kept int);
CREATE INDEX t_a ON t (a);
CREATE INDEX t_gone ON t (gone);
CREATE INDEX t_gone_included ON t (kept) INCLUDE (gone);
CREATE INDEX t_changed ON t (gone, kept);
CREATE INDEX t_type ON t ((a + 1)) WHERE a > 5;
CREATE INDEX t_b ON t (b) WHERE b = 'x';
CREATE INDEX t_pattern ON t (b text_pattern_ops);
