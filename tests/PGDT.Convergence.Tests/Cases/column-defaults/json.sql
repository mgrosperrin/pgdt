CREATE TABLE json_defaults (
    a jsonb DEFAULT '{"b":1,"a":[1,2,{"x":null}]}',
    b jsonb NOT NULL DEFAULT '{}',
    c json DEFAULT '{"b":1,  "a":2}',
    d jsonb DEFAULT '[]'::jsonb,
    e oid DEFAULT 'pg_class'::regclass);
