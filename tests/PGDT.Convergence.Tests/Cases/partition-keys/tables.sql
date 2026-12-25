CREATE TABLE parent (id int, region text, code text, PRIMARY KEY (region, id), UNIQUE (id, region, code)) PARTITION BY LIST (region);
CREATE TABLE parent_fr PARTITION OF parent FOR VALUES IN ('fr');
CREATE TABLE parent_de PARTITION OF parent (CONSTRAINT own_code UNIQUE (code)) FOR VALUES IN ('de');
CREATE TABLE child (id int PRIMARY KEY, pid int, region text, FOREIGN KEY (region, pid) REFERENCES parent, code text REFERENCES parent_de (code));
CREATE TABLE facts (id int REFERENCES child, k int NOT NULL) PARTITION BY RANGE (k);
CREATE TABLE facts_1 PARTITION OF facts FOR VALUES FROM (1) TO (10);
CREATE TABLE direct (region text, pid int, FOREIGN KEY (region, pid) REFERENCES parent_fr);
