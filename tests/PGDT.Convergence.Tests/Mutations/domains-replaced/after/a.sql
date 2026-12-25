CREATE DOMAIN amount AS numeric(9, 2) DEFAULT 1 NOT NULL CONSTRAINT ok CHECK (VALUE > 0);
CREATE DOMAIN word AS varchar(9);
CREATE DOMAIN sorted AS text COLLATE "C";
CREATE DOMAIN over AS amount CHECK (VALUE < 100);
CREATE DOMAIN unused AS text;
CREATE TABLE t (a amount, l amount[], w word DEFAULT 'x', s sorted, o over, twice int GENERATED ALWAYS AS (a * 2) STORED, UNIQUE (a, w), CHECK (a < 9), CHECK (w <> 'y'));
CREATE INDEX i ON t (lower(w), s);
