-- Since PostgreSQL 18, a column that refuses NULL has a constraint with a name.
SELECT 'pg_catalog.pg_class'::pg_catalog.regclass::pg_catalog.oid, c.conrelid, c.conkey[1]::pg_catalog.int4, c.conname,
       pg_catalog.obj_description(c.oid, 'pg_constraint') IS NOT NULL
FROM pg_catalog.pg_constraint c
JOIN pg_catalog.pg_class t ON t.oid = c.conrelid
WHERE c.contype = 'n' AND t.relkind = 'r' AND NOT t.relispartition AND t.relnamespace = ANY ($1)
