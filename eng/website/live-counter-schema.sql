-- Run once with a database administrator, then grant the PHP user only SELECT, INSERT,
-- UPDATE on filecat_downloads. The PHP user needs no rights on filecat_counter_imports.
CREATE TABLE filecat_downloads (
    id CHAR(24) CHARACTER SET ascii COLLATE ascii_bin NOT NULL PRIMARY KEY,
    starts BIGINT UNSIGNED NOT NULL DEFAULT 0
) ENGINE=InnoDB;

CREATE TABLE filecat_counter_imports (
    batch_key CHAR(64) CHARACTER SET ascii COLLATE ascii_bin NOT NULL PRIMARY KEY,
    cutover_utc DATETIME NOT NULL,
    aggregate_sha256 CHAR(64) CHARACTER SET ascii COLLATE ascii_bin NOT NULL,
    imported_at TIMESTAMP NOT NULL DEFAULT CURRENT_TIMESTAMP
) ENGINE=InnoDB;
