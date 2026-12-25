CREATE TABLE entry (a int, b text);
CREATE TYPE pair AS (l entry, m entry[]);
CREATE TABLE history (old entry, new public.entry, all_of entry[], b pair, CHECK ((old).a > 0));
