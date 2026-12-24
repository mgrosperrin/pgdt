CREATE TABLE t (a int, b text, c varchar(9), d char(3), e text COLLATE "C", f name, g text COLLATE "POSIX");
CREATE INDEX t_order ON t (a DESC, b NULLS FIRST, c DESC NULLS LAST, d ASC NULLS LAST, e ASC, f DESC NULLS FIRST);
CREATE INDEX t_collations ON t (b COLLATE "C", b COLLATE "default", b COLLATE pg_catalog."POSIX", e COLLATE "C", e COLLATE "default", f COLLATE "C", f COLLATE "default", g);
CREATE INDEX t_usual_classes ON t (a int4_ops, b text_ops, c text_ops, d bpchar_ops, f name_ops, e pg_catalog.text_ops);
CREATE INDEX t_other_classes ON t (b text_pattern_ops, c varchar_pattern_ops, d bpchar_pattern_ops, c varchar_ops, b COLLATE "C" text_pattern_ops DESC NULLS LAST);
CREATE UNIQUE INDEX t_unique ON t (a, b);
