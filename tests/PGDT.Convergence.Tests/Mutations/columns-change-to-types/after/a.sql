CREATE TYPE status AS ENUM ('on', 'off');
CREATE TYPE other AS ENUM ('on', 'off', 'x');
CREATE DOMAIN word AS text CHECK (VALUE <> '');
CREATE DOMAIN amount AS int;
CREATE TABLE t (a status DEFAULT 'on', b text DEFAULT 'off', c other, d word, e text, f amount, g bigint, h status[], i text[]);
