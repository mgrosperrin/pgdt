SELECT 'pg_catalog.pg_proc'::pg_catalog.regclass::pg_catalog.oid, p.oid, n.nspname, p.proname, p.prokind,
       a.types, COALESCE(p.proargmodes::text[], '{}'), COALESCE(p.proargnames, '{}'), a.defaults,
       CASE WHEN p.prokind <> 'p' THEN pg_catalog.format_type(p.prorettype, NULL) END, p.proretset,
       l.lanname, p.prosrc, p.probin, pg_catalog.pg_get_function_sqlbody(p.oid),
       p.provolatile, p.proisstrict, p.prosecdef, p.proleakproof, p.proparallel, p.procost, p.prorows,
       CASE WHEN p.prosupport <> 0::pg_catalog.oid THEN sn.nspname END, s.proname,
       ARRAY(SELECT pg_catalog.format_type(t, NULL) FROM pg_catalog.unnest(p.protrftypes) t),
       COALESCE(p.proconfig, '{}'), pg_catalog.obj_description(p.oid, 'pg_proc')
FROM pg_catalog.pg_proc p
JOIN pg_catalog.pg_namespace n ON n.oid = p.pronamespace
JOIN pg_catalog.pg_language l ON l.oid = p.prolang
LEFT JOIN pg_catalog.pg_proc s ON s.oid = p.prosupport
LEFT JOIN pg_catalog.pg_namespace sn ON sn.oid = s.pronamespace
CROSS JOIN LATERAL (
    SELECT pg_catalog.array_agg(pg_catalog.format_type(t, NULL) ORDER BY i),
           pg_catalog.array_agg(COALESCE(pg_catalog.pg_get_function_arg_default(p.oid, i::integer), '') ORDER BY i)
    FROM pg_catalog.unnest(COALESCE(p.proallargtypes, p.proargtypes::pg_catalog.oid[])) WITH ORDINALITY u (t, i)
) a (types, defaults)
WHERE p.prokind IN ('f', 'p', 'w') AND p.pronamespace = ANY ($1)
  AND NOT EXISTS (
      SELECT FROM pg_catalog.pg_depend d
      WHERE d.classid = 'pg_catalog.pg_proc'::pg_catalog.regclass AND d.objid = p.oid AND d.deptype = 'i')
ORDER BY p.oid
