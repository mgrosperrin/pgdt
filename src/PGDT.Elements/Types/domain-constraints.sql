-- Since PostgreSQL 17, NOT NULL is one too: it is a property of the domain.
SELECT 'pg_catalog.pg_constraint'::pg_catalog.regclass::pg_catalog.oid, c.oid,
       'pg_catalog.pg_type'::pg_catalog.regclass::pg_catalog.oid, c.contypid, c.conname, pg_catalog.pg_get_expr(c.conbin, 0),
       c.convalidated, pg_catalog.obj_description(c.oid, 'pg_constraint')
FROM pg_catalog.pg_constraint c
JOIN pg_catalog.pg_type t ON t.oid = c.contypid
WHERE c.contype = 'c' AND t.typnamespace = ANY ($1)
