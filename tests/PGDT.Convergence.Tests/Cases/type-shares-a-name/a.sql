CREATE TYPE other AS ENUM ('a');
CREATE TABLE u (other int, x other, CHECK (x = 'a' AND other > 0));
CREATE INDEX other ON u (x);
