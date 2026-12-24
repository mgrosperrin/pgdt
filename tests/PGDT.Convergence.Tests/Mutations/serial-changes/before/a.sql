CREATE TABLE a (id serial, x int);
CREATE TABLE b (x serial, y serial, z serial);
CREATE TABLE c (id serial, x int DEFAULT nextval('c_id_seq'), k int);
CREATE TABLE z (x int DEFAULT nextval('a_id_seq'));
