CREATE TABLE base (id int NOT NULL, name text DEFAULT 'n', CONSTRAINT base_id CHECK (id > 0));
CREATE TABLE other (id int, extra date);
CREATE TABLE child (more int) INHERITS (base, other);
CREATE TABLE same (name text DEFAULT 'own', id int) INHERITS (base);
CREATE TABLE grandchild () INHERITS (child);
CREATE INDEX child_more ON child (more, id);
