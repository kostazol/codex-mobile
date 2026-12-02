CREATE TABLE bindings (
  id TEXT PRIMARY KEY, host TEXT NOT NULL, token TEXT NOT NULL, updated INTEGER NOT NULL
);
CREATE INDEX bindings_host ON bindings(host);
CREATE INDEX bindings_updated ON bindings(updated);
CREATE TABLE challenges (
  id TEXT PRIMARY KEY, host TEXT NOT NULL, token TEXT NOT NULL, proof TEXT NOT NULL, expires INTEGER NOT NULL
);
CREATE INDEX challenges_expires ON challenges(expires);
CREATE TABLE requests (id TEXT PRIMARY KEY, expires INTEGER NOT NULL);
CREATE INDEX requests_expires ON requests(expires);
CREATE TABLE deliveries (
  id TEXT PRIMARY KEY, digest TEXT NOT NULL, state TEXT NOT NULL, expires INTEGER NOT NULL
);
CREATE INDEX deliveries_expires ON deliveries(expires);
CREATE TABLE limits (id TEXT PRIMARY KEY, count INTEGER NOT NULL, expires INTEGER NOT NULL);
CREATE INDEX limits_expires ON limits(expires);
