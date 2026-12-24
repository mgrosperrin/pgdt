CREATE TABLE t (id int, name varchar(10), gone text, flag boolean DEFAULT false, note text NOT NULL, price numeric(5,2) DEFAULT 1, label text COLLATE "C");
COMMENT ON COLUMN t.name IS 'old'; COMMENT ON TABLE t IS 'old'; CREATE TABLE dropped (id serial);
