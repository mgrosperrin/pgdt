CREATE TYPE mood AS ENUM ('sad', 'ok');
CREATE DOMAIN amount AS numeric CHECK (VALUE > 0);
CREATE TABLE a (m mood DEFAULT 'ok' CHECK (m <> 'sad'), n amount DEFAULT 2, UNIQUE (m));
CREATE TABLE b (LIKE a INCLUDING ALL);
