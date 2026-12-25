CREATE TYPE status AS ENUM ('on', 'off');
CREATE TYPE other AS ENUM ('on', 'off', 'x');
CREATE DOMAIN word AS text CHECK (VALUE <> '');
CREATE DOMAIN amount AS int;
CREATE TABLE t (a text DEFAULT 'on', b status DEFAULT 'off', c status, d text, e word, f int, g amount, h text[], i status[]);
