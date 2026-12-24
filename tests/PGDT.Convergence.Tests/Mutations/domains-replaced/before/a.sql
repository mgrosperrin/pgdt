CREATE DOMAIN amount AS int DEFAULT 1 NOT NULL CONSTRAINT ok CHECK (VALUE > 0);
CREATE DOMAIN word AS varchar(5);
CREATE DOMAIN sorted AS text;
CREATE DOMAIN over AS amount CHECK (VALUE < 100);
CREATE DOMAIN unused AS int;
CREATE TABLE t (a amount, l amount[], w word DEFAULT 'x', s sorted, o over, twice int GENERATED ALWAYS AS (a * 2) STORED, UNIQUE (a, w), CHECK (a < 9), CHECK (w <> 'y'));
CREATE INDEX i ON t (lower(w), s);
