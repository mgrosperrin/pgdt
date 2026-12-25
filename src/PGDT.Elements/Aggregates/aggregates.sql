SELECT 'pg_catalog.pg_proc'::pg_catalog.regclass::pg_catalog.oid, p.oid, n.nspname, p.proname,
       t.types, COALESCE(p.proargmodes::text[], '{}'), COALESCE(p.proargnames, '{}'), a.aggkind, a.aggnumdirectargs::integer,
       f.schemas, f.names, pg_catalog.format_type(a.aggtranstype, NULL), a.aggtransspace, a.agginitval,
       a.aggfinalextra, a.aggfinalmodify, CASE WHEN a.aggmtranstype <> 0::pg_catalog.oid THEN pg_catalog.format_type(a.aggmtranstype, NULL) END, a.aggmtransspace, a.aggminitval,
       a.aggmfinalextra, a.aggmfinalmodify, sn.nspname, s.oprname, p.proparallel, pg_catalog.obj_description(p.oid, 'pg_proc')
FROM pg_catalog.pg_aggregate a
JOIN pg_catalog.pg_proc p ON p.oid = a.aggfnoid
JOIN pg_catalog.pg_namespace n ON n.oid = p.pronamespace
LEFT JOIN pg_catalog.pg_operator s ON s.oid = a.aggsortop
LEFT JOIN pg_catalog.pg_namespace sn ON sn.oid = s.oprnamespace
CROSS JOIN LATERAL (
    SELECT COALESCE(pg_catalog.array_agg(pg_catalog.format_type(u.t, NULL) ORDER BY u.i), '{}')
    FROM pg_catalog.unnest(p.proargtypes::pg_catalog.oid[]) WITH ORDINALITY u (t, i)) t (types)
-- In the order of the properties of the kind.
CROSS JOIN LATERAL (
    SELECT pg_catalog.array_agg(COALESCE(fn.nspname, '')::text ORDER BY u.i), pg_catalog.array_agg(COALESCE(fp.proname, '')::text ORDER BY u.i)
    FROM pg_catalog.unnest(ARRAY[a.aggtransfn, a.aggfinalfn, a.aggcombinefn, a.aggserialfn, a.aggdeserialfn, a.aggmtransfn, a.aggminvtransfn, a.aggmfinalfn]::pg_catalog.oid[])
        WITH ORDINALITY u (f, i)
    LEFT JOIN pg_catalog.pg_proc fp ON fp.oid = u.f
    LEFT JOIN pg_catalog.pg_namespace fn ON fn.oid = fp.pronamespace) f (schemas, names)
WHERE p.pronamespace = ANY ($1)
ORDER BY p.oid
