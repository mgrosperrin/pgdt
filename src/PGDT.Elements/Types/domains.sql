SELECT 'pg_catalog.pg_type'::pg_catalog.regclass::pg_catalog.oid, t.oid, n.nspname, t.typname, pg_catalog.format_type(t.typbasetype, t.typtypmod),
       cn.nspname, co.collname, t.typnotnull, pg_catalog.pg_get_expr(t.typdefaultbin, 0), b.typtype = 'd', pg_catalog.obj_description(t.oid, 'pg_type')
FROM pg_catalog.pg_type t
JOIN pg_catalog.pg_namespace n ON n.oid = t.typnamespace
JOIN pg_catalog.pg_type b ON b.oid = t.typbasetype
LEFT JOIN pg_catalog.pg_collation co ON co.oid = t.typcollation AND t.typcollation <> b.typcollation
LEFT JOIN pg_catalog.pg_namespace cn ON cn.oid = co.collnamespace
WHERE t.typtype = 'd' AND t.typnamespace = ANY ($1)
