CREATE TYPE mood AS ENUM ('sad', 'ok', 'happy');
CREATE TYPE empty AS ENUM ();
CREATE TYPE odd AS ENUM ('it''s', 'A', 'a', '', ' ', 'é', '"x"', 'back\slash', 'a,b', '{c}');
COMMENT ON TYPE mood IS 'How one feels';
