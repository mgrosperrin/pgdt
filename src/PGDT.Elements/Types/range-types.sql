SELECT 'pg_catalog.pg_type'::pg_catalog.regclass::pg_catalog.oid, t.oid, n.nspname, t.typname, pg_catalog.format_type(r.rngsubtype, -1),
       oc.opcdefault, ocn.nspname, oc.opcname, cn.nspname, co.collname, dn.nspname, d.proname,
       mn.nspname, m.typname, pg_catalog.obj_description(t.oid, 'pg_type'),
       pg_catalog.array_remove(ARRAY[
           CASE WHEN r.rngcanonical <> 0 THEN 'CANONICAL' END,
           CASE WHEN pg_catalog.obj_description(m.oid, 'pg_type') IS NOT NULL THEN 'COMMENT ON TYPE' END], NULL)
FROM pg_catalog.pg_range r
JOIN pg_catalog.pg_type t ON t.oid = r.rngtypid
JOIN pg_catalog.pg_namespace n ON n.oid = t.typnamespace
JOIN pg_catalog.pg_type s ON s.oid = r.rngsubtype
JOIN pg_catalog.pg_type m ON m.oid = r.rngmultitypid
JOIN pg_catalog.pg_namespace mn ON mn.oid = m.typnamespace
JOIN pg_catalog.pg_opclass oc ON oc.oid = r.rngsubopc
JOIN pg_catalog.pg_namespace ocn ON ocn.oid = oc.opcnamespace
LEFT JOIN pg_catalog.pg_collation co ON co.oid = r.rngcollation AND r.rngcollation <> s.typcollation
LEFT JOIN pg_catalog.pg_namespace cn ON cn.oid = co.collnamespace
LEFT JOIN pg_catalog.pg_proc d ON d.oid = r.rngsubdiff
LEFT JOIN pg_catalog.pg_namespace dn ON dn.oid = d.pronamespace
WHERE t.typnamespace = ANY ($1)
