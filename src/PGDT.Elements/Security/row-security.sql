SELECT 'pg_catalog.pg_class'::pg_catalog.regclass::pg_catalog.oid, c.oid, c.relrowsecurity, c.relforcerowsecurity
FROM pg_catalog.pg_class c
WHERE c.relkind IN ('r', 'p') AND c.relnamespace = ANY ($1) AND (c.relrowsecurity OR c.relforcerowsecurity)
