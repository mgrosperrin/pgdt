-- PostgreSQL makes the triggers of partitions from those of their table. One of them can still be disabled alone, or have a comment.
SELECT 'pg_catalog.pg_trigger'::pg_catalog.regclass::pg_catalog.oid, t.oid,
       'pg_catalog.pg_class'::pg_catalog.regclass::pg_catalog.oid, t.tgrelid, t.tgname,
       pg_catalog.pg_get_triggerdef(t.oid), n.nspname, f.proname, t.tgenabled::pg_catalog.text,
       pg_catalog.obj_description(t.oid, 'pg_trigger'),
       CASE WHEN p.oid IS NOT NULL AND t.tgenabled <> p.tgenabled THEN 'ENABLE TRIGGER, DISABLE TRIGGER'
            WHEN p.oid IS NOT NULL THEN 'COMMENT ON TRIGGER' END, t.tgconstrrelid
FROM pg_catalog.pg_trigger t
JOIN pg_catalog.pg_class c ON c.oid = t.tgrelid
JOIN pg_catalog.pg_proc f ON f.oid = t.tgfoid
JOIN pg_catalog.pg_namespace n ON n.oid = f.pronamespace
LEFT JOIN pg_catalog.pg_trigger p ON p.oid = t.tgparentid
WHERE NOT t.tgisinternal AND c.relkind IN ('r', 'p', 'v') AND c.relnamespace = ANY ($1)
    AND (p.oid IS NULL OR t.tgenabled <> p.tgenabled OR pg_catalog.obj_description(t.oid, 'pg_trigger') IS NOT NULL)
