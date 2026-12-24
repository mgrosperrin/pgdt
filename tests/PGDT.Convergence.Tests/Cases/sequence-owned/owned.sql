CREATE SCHEMA app;
CREATE SEQUENCE app.counter AS integer MAXVALUE 1000 CYCLE CACHE 20 OWNED BY app.job.number;
CREATE TABLE app.job (number integer NOT NULL DEFAULT 7, second integer);
CREATE SEQUENCE app.down INCREMENT -5 OWNED BY app.job.second;
CREATE SEQUENCE app.small AS smallint INCREMENT -1; CREATE SEQUENCE app.free OWNED BY NONE;
COMMENT ON SEQUENCE app.counter IS 'Jobs';
