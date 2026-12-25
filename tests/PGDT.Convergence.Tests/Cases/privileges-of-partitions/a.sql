CREATE TABLE p (id int, a text) PARTITION BY RANGE (id);
CREATE TABLE p1 PARTITION OF p FOR VALUES FROM (0) TO (10);
CREATE TABLE child () INHERITS (parent);
CREATE TABLE parent (id int);
GRANT SELECT ON p TO app_reader;
GRANT SELECT (id) ON p1 TO app_reader;
GRANT INSERT (id) ON child TO app_writer;
ALTER TABLE p1 OWNER TO app_owner;
