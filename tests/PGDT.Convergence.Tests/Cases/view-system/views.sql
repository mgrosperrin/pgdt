CREATE VIEW app.sizes AS SELECT c.oid::regclass AS name, pg_total_relation_size(c.oid) AS size FROM pg_class c WHERE c.relkind IN ('r', 'm');
CREATE VIEW app.sessions AS SELECT pid, usename, state, query FROM pg_stat_activity WHERE state <> 'idle';
CREATE VIEW app.columns AS SELECT table_name, column_name, data_type FROM information_schema.columns WHERE table_schema = 'app' ORDER BY table_name, ordinal_position;
CREATE VIEW app.all_settings AS SELECT * FROM pg_settings;
