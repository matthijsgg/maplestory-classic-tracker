CREATE TABLE installs (
  id            TEXT PRIMARY KEY,           -- 32 hex
  secret_hash   TEXT NOT NULL,              -- hex SHA-256 of the secret
  first_day     TEXT NOT NULL,
  last_day      TEXT NOT NULL,
  days          INTEGER NOT NULL DEFAULT 1, -- distinct UTC days with an upload
  uploads       INTEGER NOT NULL DEFAULT 0,
  status        TEXT NOT NULL DEFAULT 'ok'  -- ok | held | banned | deleted
);

CREATE TABLE records (
  seq           INTEGER PRIMARY KEY AUTOINCREMENT,
  id            TEXT NOT NULL UNIQUE,       -- the record's own id
  kind          TEXT NOT NULL,              -- stretch | mapStat
  install_id    TEXT NOT NULL,
  received_day  TEXT NOT NULL,
  game_data     TEXT NOT NULL,
  tracker       TEXT NOT NULL,
  job           TEXT,
  day           TEXT NOT NULL,
  map           TEXT NOT NULL,
  level_band    INTEGER,
  party         TEXT NOT NULL,
  body          TEXT NOT NULL               -- the record as received, compact JSON
);

CREATE TABLE limits (
  key           TEXT PRIMARY KEY,           -- 'i:{install}:{day}' or 'ip:{hash}:{day}'
  count         INTEGER NOT NULL
);

CREATE TABLE salts (day TEXT PRIMARY KEY, salt TEXT NOT NULL);
