CREATE SCHEMA ext; CREATE EXTENSION citext SCHEMA ext; CREATE EXTENSION hstore; CREATE EXTENSION pgcrypto SCHEMA ext; CREATE EXTENSION "uuid-ossp";
CREATE TABLE account (id uuid DEFAULT uuid_generate_v4(), email ext.citext NOT NULL DEFAULT '', secret text DEFAULT ext.crypt('x', ext.gen_salt('bf')), properties hstore DEFAULT '"a"=>"1"', more hstore[] DEFAULT '{}');
