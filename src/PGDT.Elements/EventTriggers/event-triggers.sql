-- An event trigger belongs to the database and not to a schema.
SELECT 'pg_catalog.pg_event_trigger'::pg_catalog.regclass::pg_catalog.oid, e.oid, e.evtname, e.evtevent, e.evttags,
       n.nspname, f.proname, e.evtenabled::pg_catalog.text, pg_catalog.obj_description(e.oid, 'pg_event_trigger')
FROM pg_catalog.pg_event_trigger e
JOIN pg_catalog.pg_proc f ON f.oid = e.evtfoid
JOIN pg_catalog.pg_namespace n ON n.oid = f.pronamespace
