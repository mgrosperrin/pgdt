CREATE TYPE e AS ENUM ('a', 'b');
CREATE TABLE t (id int);
CREATE TABLE u (id int, g e GENERATED ALWAYS AS ('a'::e) STORED);
