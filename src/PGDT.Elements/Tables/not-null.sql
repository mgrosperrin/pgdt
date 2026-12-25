-- Since PostgreSQL 18, a column that refuses NULL has a constraint with a name. The one that comes from
-- another table has the name that it has there.
SELECT 'pg_catalog.pg_class'::pg_catalog.regclass::pg_catalog.oid, c.conrelid, c.conkey[1]::pg_catalog.int4, c.conname,
       pg_catalog.obj_description(c.oid, 'pg_constraint') IS NOT NULL
FROM pg_catalog.pg_constraint c
JOIN pg_catalog.pg_class t ON t.oid = c.conrelid
WHERE c.contype = 'n' AND t.relkind IN ('r', 'p') AND c.conislocal AND t.relnamespace = ANY ($1)
